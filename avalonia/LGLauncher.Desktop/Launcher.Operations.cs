using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly TimeSpan OperationResultLifetime = TimeSpan.FromSeconds(6);

    private sealed class FooterOperation(string title, string target, Action cancel)
    {
        internal Guid Id { get; } = Guid.NewGuid();
        internal string Title { get; } = title;
        internal string Target { get; } = target;
        internal string? TargetLabel { get; init; }
        internal Action Cancel { get; } = cancel;
        internal Stopwatch Elapsed { get; } = Stopwatch.StartNew();
        internal string Stage { get; set; } = "";
        internal double? Progress { get; set; }
        internal bool CanCancel { get; set; } = true;
        internal bool PausedForGameplay { get; set; }
        internal long? CompletedAt { get; set; }
        internal bool Finished => CompletedAt.HasValue;
        internal bool ShowEstimate { get; init; } = true;
    }

    private sealed record FooterOperationRow(TextBlock Stage, TextBlock Estimate, ProgressBar Progress, Button Cancel);

    private readonly List<FooterOperation> _footerOperations = [];
    private readonly Dictionary<FooterOperation, FooterOperationRow> _footerOperationRows = [];
    private readonly DispatcherTimer _operationsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private FooterOperation? _libraryScanOperation;

    private void InitializeOperations()
    {
        Click(OpenOperations, () => ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations));
        _operationsTimer.Tick += (_, _) =>
        {
            PruneExpiredFooterOperations(Stopwatch.GetTimestamp());
            if (!IsFooterFlyoutOpen(OpenOperations)) return;
            foreach (var operation in _footerOperations.Where(operation => !operation.Finished))
                UpdateOperationRow(operation);
        };
        Closed += (_, _) => _operationsTimer.Stop();
    }

    private FooterOperation BeginFooterOperation(string title, string target, string stage, Action cancel,
        bool pausedForGameplay = false, bool openFlyout = true, bool showEstimate = true, string? targetLabel = null)
    {
        var operation = new FooterOperation(title, target, cancel)
        {
            Stage = stage, PausedForGameplay = pausedForGameplay, ShowEstimate = showEstimate, TargetLabel = targetLabel
        };
        if (pausedForGameplay) operation.Elapsed.Stop();
        _footerOperations.Insert(0, operation);
        while (_footerOperations.Count > 12)
        {
            var lastFinished = _footerOperations.FindLastIndex(item => item.Finished);
            if (lastFinished < 0) break;
            _footerOperations.RemoveAt(lastFinished);
        }
        RefreshOperationCount();
        if (openFlyout) OpenFooterFlyout(OpenOperations, "Operations", BuildOperations);
        else RefreshFooterFlyout(OpenOperations);
        return operation;
    }

    private FooterOperation TrackLibraryScan(string folder, bool paused)
    {
        if (_libraryScanOperation is { Finished: false, CanCancel: true } active &&
            String.Equals(active.Target, folder, StringComparison.OrdinalIgnoreCase))
        {
            if (active.PausedForGameplay != paused)
            {
                active.PausedForGameplay = paused;
                if (paused) active.Elapsed.Stop();
                else active.Elapsed.Start();
                UpdateOperationRow(active);
            }
            return active;
        }

        // Automatic watcher scans share one history slot.
        if (_libraryScanOperation is { } previous) _footerOperations.Remove(previous);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        return _libraryScanOperation = BeginFooterOperation("Library scan", folder, "Looking for game executables…",
            CancelLibraryScan, pausedForGameplay: paused, openFlyout: false, showEstimate: false,
            targetLabel: String.IsNullOrEmpty(name) ? folder : name);
    }

    private void FinishFooterOperation(FooterOperation operation, string status, bool succeeded = false)
    {
        operation.CompletedAt = Stopwatch.GetTimestamp();
        operation.CanCancel = false;
        operation.Stage = status;
        operation.Progress = succeeded ? 100 : null;
        operation.Elapsed.Stop();
        RefreshOperationCount();
        UpdateOperationRow(operation);
    }

    private void RefreshOperationCount()
    {
        var active = _footerOperations.Count(operation => !operation.Finished);
        ActiveOperationCount.IsVisible = active != 0;
        ActiveOperationCount.Text = active.ToString(System.Globalization.CultureInfo.CurrentCulture);
        var label = active == 0 ? "Operations" : $"Operations, {active} active";
        AutomationProperties.SetName(OpenOperations, label);
        ToolTip.SetTip(OpenOperations, label);
        if (_footerOperations.Count == 0) _operationsTimer.Stop();
        else _operationsTimer.Start();
    }

    private void PruneExpiredFooterOperations(long now)
    {
        if (_footerOperations.RemoveAll(operation => operation.CompletedAt is { } completedAt &&
            Stopwatch.GetElapsedTime(completedAt, now) >= OperationResultLifetime) == 0) return;
        RefreshOperationCount();
        RefreshFooterFlyout(OpenOperations);
    }

    private Control BuildOperations()
    {
        _footerOperationRows.Clear();
        var list = new StackPanel { Spacing = 8 };
        if (_footerOperations.Count == 0)
        {
            list.Children.Add(Label("No current operations.", muted: true));
            return list;
        }
        foreach (var operation in _footerOperations)
        {
            var cancel = ActionButton("Cancel", () =>
            {
                if (!operation.CanCancel) return;
                operation.CanCancel = false;
                operation.Stage = "Canceling…";
                UpdateOperationRow(operation);
                operation.Cancel();
            }, "quiet");
            var target = operation.TargetLabel ?? operation.Target;
            AutomationProperties.SetName(cancel, $"Cancel {operation.Title.ToLowerInvariant()} for {target}");
            AutomationProperties.SetAutomationId(cancel, $"operation-cancel-{operation.Id:N}");
            var title = Label(operation.Title + " · " + target);
            if (operation.TargetLabel != null)
            {
                title.TextWrapping = TextWrapping.NoWrap;
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(title, operation.Target);
            }
            title.FontWeight = FontWeight.SemiBold;
            title.VerticalAlignment = VerticalAlignment.Center;
            var stage = Label("", muted: true);
            var estimate = Label("", muted: true);
            var progress = new ProgressBar { Minimum = 0, Maximum = 100, Classes = { "lg-progress" } };
            progress.Bind(ProgressBar.BackgroundProperty, this.GetResourceObservable("LG.Line"));
            AutomationProperties.SetName(progress, operation.Title + " progress");
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6, Children = { title, cancel } };
            Grid.SetColumn(cancel, 1);
            var row = new StackPanel { Spacing = 5, Children = { top, stage, progress, estimate } };
            var box = new Border { Padding = new Thickness(10, 6), Child = row, BorderThickness = new Thickness(1) };
            box.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Line"));
            box.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ControlRadius"));
            list.Children.Add(box);
            _footerOperationRows.Add(operation, new(stage, estimate, progress, cancel));
            UpdateOperationRow(operation);
        }
        return list;
    }

    private void UpdateOperationRow(FooterOperation operation)
    {
        if (!_footerOperationRows.TryGetValue(operation, out var row)) return;
        var paused = operation.PausedForGameplay && operation.CanCancel;
        row.Stage.Text = paused ? "Paused during gameplay" : operation.Stage;
        row.Cancel.IsVisible = !operation.Finished;
        row.Cancel.IsEnabled = operation.CanCancel;
        row.Progress.IsVisible = !operation.Finished || operation.Progress.HasValue;
        row.Progress.IsIndeterminate = !paused && !operation.Finished && !operation.Progress.HasValue;
        row.Progress.Value = operation.Progress ?? 0;
        row.Estimate.IsVisible = operation.ShowEstimate && !operation.Finished && !paused;
        row.Estimate.Text = FormatOperationEstimate(operation.Progress, operation.Elapsed.Elapsed);
    }

    private static string FormatOperationEstimate(double? percent, TimeSpan elapsed)
    {
        var prefix = percent.HasValue ? $"{Math.Floor(percent.Value)}% · " : "";
        if (percent is not (> 0 and < 100) || elapsed.TotalSeconds < 2)
            return prefix + "Estimating time remaining…";
        var seconds = elapsed.TotalSeconds * (100 - percent.Value) / percent.Value;
        if (seconds < 60) return prefix + $"About {Math.Max(1, Math.Ceiling(seconds))} s left";
        if (seconds < 3600) return prefix + $"About {Math.Ceiling(seconds / 60)} min left";
        return prefix + $"About {Math.Ceiling(seconds / 3600)} hr left";
    }
}
