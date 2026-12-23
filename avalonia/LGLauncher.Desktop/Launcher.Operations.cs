using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly TimeSpan OperationResultLifetime = TimeSpan.FromSeconds(6);

    private sealed class FooterOperation(string title, string target, Action cancel)
    {
        internal Guid Id { get; } = Guid.NewGuid();
        internal object? RowKey { get; init; }
        internal string Title { get; } = title;
        internal string Target { get; } = target;
        internal string? TargetLabel { get; init; }
        internal Action Cancel { get; set; } = cancel;
        internal Stopwatch Elapsed { get; } = Stopwatch.StartNew();
        internal string Stage { get; set; } = "";
        internal double? Progress { get; set; }
        internal bool CanCancel { get; set; } = true;
        internal bool IsPaused { get; set; }
        internal bool ManuallyPaused { get; set; }
        internal Action<bool>? RequestPause { get; set; }
        internal bool QueuedForArchive { get; set; }
        internal long? CompletedAt { get; set; }
        internal bool Finished => CompletedAt.HasValue;
        internal bool ShowEstimate { get; init; } = true;
        internal bool CompressionOnlyEstimate { get; set; }
        internal CompressionRate? Compression { get; set; }
    }

    private sealed class CompressionRate(long totalBytes)
    {
        private static readonly TimeSpan Window = TimeSpan.FromSeconds(10);
        private readonly Queue<(TimeSpan Elapsed, long Bytes)> _samples = new();
        private long _written;
        private TimeSpan _lastUpdate;

        internal void Record(TimeSpan elapsed, long written)
        {
            _written = written;
            _lastUpdate = elapsed;
            _samples.Enqueue((elapsed, written));
            Trim(elapsed);
        }

        internal void Restart(TimeSpan elapsed)
        {
            _samples.Clear();
            Record(elapsed, _written);
        }

        internal double? SecondsRemaining(TimeSpan elapsed)
        {
            Trim(elapsed);
            if (elapsed - _lastUpdate >= Window || !_samples.TryPeek(out var start) || _written >= totalBytes)
                return null;

            var seconds = (elapsed - start.Elapsed).TotalSeconds;
            var processed = _written - start.Bytes;
            return seconds >= 2 && processed > 0 ? (totalBytes - _written) * seconds / processed : null;
        }

        private void Trim(TimeSpan elapsed)
        {
            while (_samples.Count > 1 && elapsed - _samples.Peek().Elapsed > Window)
                _samples.Dequeue();
        }
    }

    private sealed record FooterOperationRow(TextBlock Stage, TextBlock Estimate, ProgressBar Progress, Button Cancel,
        Button Pause, Border Surface, Button? QueueHandle);

    private readonly List<FooterOperation> _footerOperations = [];
    private readonly Dictionary<FooterOperation, FooterOperationRow> _footerOperationRows = [];
    private readonly DispatcherTimer _operationsTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private FooterOperation? _libraryScanOperation;
    private bool _archiveQueueDragActive;

    private void InitializeOperations()
    {
        Click(OpenOperations, () => ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations));
        _operationsTimer.Tick += (_, _) =>
        {
            if (!_archiveQueueDragActive) PumpArchiveQueue();
            PruneExpiredFooterOperations(Stopwatch.GetTimestamp());
            if (!IsFooterFlyoutOpen(OpenOperations)) return;
            foreach (var operation in _footerOperations.Where(operation => !operation.Finished))
                UpdateOperationRow(operation);
        };
        Closed += (_, _) =>
        {
            _operationsTimer.Stop();
            ClearArchiveQueue();
        };
    }

    private FooterOperation BeginFooterOperation(string title, string target, string stage, Action cancel,
        bool pausedForGameplay = false, bool openFlyout = true, bool showEstimate = true, string? targetLabel = null,
        bool queuedForArchive = false, object? rowKey = null)
    {
        var operation = new FooterOperation(title, target, cancel)
        {
            Stage = stage, IsPaused = pausedForGameplay, ShowEstimate = showEstimate, TargetLabel = targetLabel,
            QueuedForArchive = queuedForArchive, RowKey = rowKey
        };
        if (pausedForGameplay || queuedForArchive) operation.Elapsed.Stop();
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
            if (active.IsPaused != paused)
            {
                active.IsPaused = paused;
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
            targetLabel: String.IsNullOrEmpty(name) ? folder : name, rowKey: nameof(_libraryScanOperation));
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
        if (_archiveQueueDragActive) return;
        if (_footerOperations.RemoveAll(operation => operation.CompletedAt is { } completedAt &&
            Stopwatch.GetElapsedTime(completedAt, now) >= OperationResultLifetime) == 0) return;
        RefreshOperationCount();
        RefreshFooterFlyout(OpenOperations);
    }

    private Control BuildOperations()
    {
        _footerOperationRows.Clear();
        var list = new StackPanel { Spacing = 8, Tag = OpenOperations };
        if (_footerOperations.Count == 0)
        {
            list.Children.Add(Label("No current operations.", muted: true));
        }
        var displayOrder = _footerOperations.Where(operation => !operation.Finished && !operation.QueuedForArchive)
            .Concat(_archiveQueue.Select(item => item.Operation))
            .Concat(_footerOperations.Where(operation => operation.Finished));
        foreach (var operation in displayOrder)
        {
            var cancel = FooterOperationIcon("x", () =>
            {
                if (!operation.CanCancel) return;
                operation.CanCancel = false;
                operation.Stage = "Canceling…";
                UpdateOperationRow(operation);
                operation.Cancel();
            });
            var target = operation.TargetLabel ?? operation.Target;
            AutomationProperties.SetName(cancel, $"Cancel {operation.Title.ToLowerInvariant()} for {target}");
            AutomationProperties.SetAutomationId(cancel, $"operation-cancel-{operation.Id:N}");
            ToolTip.SetTip(cancel, "Cancel");
            var pause = FooterOperationIcon("pause", () =>
            {
                if (!operation.CanCancel || operation.RequestPause == null) return;
                operation.ManuallyPaused = !operation.ManuallyPaused;
                operation.RequestPause(operation.ManuallyPaused);
                UpdateOperationRow(operation);
            });
            AutomationProperties.SetAutomationId(pause, $"operation-pause-{operation.Id:N}");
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
            // Keep flyout rows styled even while they move between popup visual trees.
            var progress = new ProgressBar { Height = 6, CornerRadius = new CornerRadius(3), Classes = { "lg-progress" } };
            progress.Bind(ProgressBar.ForegroundProperty, this.GetResourceObservable("LG.Accent"));
            progress.Bind(ProgressBar.BackgroundProperty, this.GetResourceObservable("LG.Line"));
            AutomationProperties.SetName(progress, operation.Title + " progress");
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Children = { pause, cancel } };
            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6, Children = { title, actions } };
            var handle = operation.QueuedForArchive ? BuildArchiveQueueHandle(list, operation) : null;
            if (handle != null) top.Children.Add(handle);
            Grid.SetColumn(title, 1);
            Grid.SetColumn(actions, 2);
            var row = new StackPanel { Spacing = 5, Children = { top, stage, progress, estimate } };
            var box = new Border { Tag = operation.RowKey ?? operation, Padding = new Thickness(10, 6), Child = row, BorderThickness = new Thickness(1) };
            box.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Line"));
            box.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ControlRadius"));
            list.Children.Add(box);
            _footerOperationRows.Add(operation, new(stage, estimate, progress, cancel, pause, box, handle));
            UpdateOperationRow(operation);
        }
        return list;
    }

    private Button FooterOperationIcon(string glyph, Action action)
    {
        var button = ActionButton("", action, "quiet");
        button.Width = 30;
        button.Height = 30;
        button.MinHeight = 0;
        button.Padding = new Thickness(0);
        button.Content = new SymbolIcon { Data = LucideIconCatalog.Find(glyph)?.Geometry, Width = 16, Height = 16 };
        return button;
    }

    private Button BuildArchiveQueueHandle(StackPanel list, FooterOperation operation)
    {
        var handle = ActionButton("", null, "quiet");
        handle.Content = new SymbolIcon { Data = LucideIconCatalog.Find("grip-vertical")?.Geometry, Width = 16, Height = 16 };
        handle.Cursor = new Cursor(StandardCursorType.SizeNorthSouth);
        handle.IsEnabled = _archiveQueue.Count > 1;
        AutomationProperties.SetName(handle, $"Reorder operation for {operation.Target}");
        AutomationProperties.SetAutomationId(handle, $"archive-queue-handle-{operation.Id:N}");
        const string instructions = "Drag to reorder. Use Up or Down when focused.";
        AutomationProperties.SetHelpText(handle, instructions);
        ToolTip.SetTip(handle, instructions);
        IPointer? pointer = null;
        double startY = 0;
        int source = -1, target = -1;
        Border[] rows = [];

        handle.AddHandler(PointerPressedEvent, (_, args) =>
        {
            if (_archiveQueueDragActive || !args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            source = _archiveQueue.FindIndex(item => item.Operation == operation);
            if (source < 0 || _archiveQueue.Any(item => !_footerOperationRows.ContainsKey(item.Operation))) return;
            rows = _archiveQueue.Select(item => _footerOperationRows[item.Operation].Surface).ToArray();
            pointer = args.Pointer;
            startY = args.GetPosition(list).Y;
            _archiveQueueDragActive = true;
            handle.Focus();
            args.Pointer.Capture(handle);
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        handle.PointerMoved += (_, args) =>
        {
            if (args.Pointer != pointer) return;
            Preview(args.GetPosition(list).Y - startY);
            args.Handled = true;
        };
        handle.PointerReleased += (_, args) =>
        {
            if (args.Pointer != pointer || args.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            Preview(args.GetPosition(list).Y - startY);
            var index = target;
            var position = rows[source].Bounds.Y + (rows[source].RenderTransform?.Value.M32 ?? 0);
            args.Pointer.Capture(null);
            if (index >= 0)
            {
                MoveQueuedArchive(operation, index);
                UpdateLayout();
                if (_footerOperationRows.TryGetValue(operation, out var dropped))
                {
                    var offset = new Vector(0, position - dropped.Surface.Bounds.Y);
                    if (Math.Abs(offset.Y) > .5)
                        AnimateMotion(dropped.Surface, token => ViewMotion.Move(dropped.Surface, offset, token));
                }
            }
            args.Handled = true;
        };
        handle.PointerCaptureLost += (_, _) =>
        {
            if (pointer == null) return;
            if (target >= 0)
            {
                var lifted = rows[source];
                lifted.ZIndex = 0;
                lifted.ClearValue(Border.BackgroundProperty);
                handle.Classes.Remove("selected");
                foreach (var row in rows) row.RenderTransform = null;
            }
            rows = [];
            source = target = -1;
            pointer = null;
            _archiveQueueDragActive = false;
            UpdateArchiveQueuePositions();
        };
        handle.KeyDown += (_, args) =>
        {
            if (_archiveQueueDragActive)
            {
                if (args.Key == Key.Escape) pointer?.Capture(null);
                args.Handled = true;
                return;
            }
            var current = _archiveQueue.FindIndex(item => item.Operation == operation);
            if (current < 0) return;
            var index = args.Key switch
            {
                Key.Up => current - 1,
                Key.Down => current + 1,
                Key.Home => 0,
                Key.End => _archiveQueue.Count - 1,
                _ => -1
            };
            if (MoveQueuedArchive(operation, index)) args.Handled = true;
        };
        return handle;

        void Preview(double delta)
        {
            var lifted = rows[source];
            if (target < 0)
            {
                if (Math.Abs(delta) < 3) return;
                lifted.ZIndex = 1;
                lifted.Background = this.FindResource("LG.Canvas") as IBrush;
                handle.Classes.Add("selected");
                foreach (var row in rows)
                {
                    CancelMotion(row);
                    var shift = new TranslateTransform();
                    row.RenderTransform = shift;
                    if (row != lifted && CanAnimate(row))
                        shift.Transitions = new Transitions
                        {
                            new DoubleTransition
                            {
                                Property = TranslateTransform.YProperty,
                                Duration = TimeSpan.FromMilliseconds(155),
                                Easing = new CubicEaseOut()
                            }
                        };
                }
            }

            // Layout bounds stay fixed while transforms preview the gap, even when reversing direction.
            var bounds = lifted.Bounds;
            var offset = Math.Clamp(delta, rows[0].Bounds.Top - bounds.Top, rows[^1].Bounds.Bottom - bounds.Bottom);
            ((TranslateTransform)lifted.RenderTransform!).Y = offset;
            var center = bounds.Center.Y + offset;
            var next = source;
            while (next > 0 && center < (rows[next].Bounds.Center.Y + rows[next - 1].Bounds.Center.Y) / 2) next--;
            while (next + 1 < rows.Length && center > (rows[next].Bounds.Center.Y + rows[next + 1].Bounds.Center.Y) / 2) next++;
            if (target == next) return;
            target = next;
            var gap = bounds.Height + list.Spacing;
            for (var index = 0; index < rows.Length; index++)
            {
                var step = index > source && index <= target ? -1 : index < source && index >= target ? 1 : 0;
                var position = index == source ? target : index + step;
                if (index < _archiveQueue.Count && _footerOperationRows.TryGetValue(_archiveQueue[index].Operation, out var row))
                    row.Stage.Text = $"Queued · {position + 1} of {rows.Length}";
                if (index != source) ((TranslateTransform)rows[index].RenderTransform!).Y = step * gap;
            }
        }
    }

    private Action<int> MovePass(FooterOperation operation, string stage, long total, int pass, int passes,
        CancellationToken token)
    {
        // Each pass reads the same payload. Reserve the final percent for publication and cleanup.
        long processed = 0;
        var throttle = new Stopwatch();
        return count =>
        {
            processed += count;
            if (processed < total && throttle.IsRunning && throttle.ElapsedMilliseconds < 125) return;
            throttle.Restart();
            var bytes = processed;
            var fraction = Math.Min(1, bytes / (double)Math.Max(1, total));
            var percent = 99 * (pass + fraction) / passes;
            Dispatcher.UIThread.Post(() =>
            {
                if (operation.Finished || token.IsCancellationRequested || operation.Progress >= percent) return;
                operation.Progress = percent;
                operation.Stage = $"{stage} · {FormatWebTransferSize(bytes)} of {FormatWebTransferSize(total)}";
                UpdateOperationRow(operation);
            });
        };
    }

    private void UpdateOperationRow(FooterOperation operation)
    {
        if (!_footerOperationRows.TryGetValue(operation, out var row)) return;
        var paused = operation.IsPaused && operation.CanCancel;
        if (!_archiveQueueDragActive || !operation.QueuedForArchive)
            row.Stage.Text = paused ? (operation.ManuallyPaused ? "Paused" : "Paused during gameplay")
                : operation.ManuallyPaused && operation.CanCancel ? "Pausing…" : operation.Stage;
        row.Cancel.IsVisible = !operation.Finished;
        row.Cancel.IsEnabled = operation.CanCancel;
        row.Pause.IsVisible = !operation.Finished && operation.RequestPause != null;
        row.Pause.IsEnabled = operation.CanCancel && (!paused || operation.ManuallyPaused);
        var pauseLabel = operation.ManuallyPaused ? "Resume" : "Pause";
        ((SymbolIcon)row.Pause.Content!).Data = LucideIconCatalog.Find(operation.ManuallyPaused ? "play" : "pause")?.Geometry;
        AutomationProperties.SetName(row.Pause, pauseLabel + " " + operation.Title.ToLowerInvariant() + " for " + operation.Target);
        ToolTip.SetTip(row.Pause, pauseLabel);
        row.Progress.IsVisible = !operation.QueuedForArchive && (!operation.Finished || operation.Progress.HasValue);
        row.Progress.IsIndeterminate = !operation.QueuedForArchive && !paused && !operation.Finished && !operation.Progress.HasValue;
        row.Progress.Value = operation.Progress ?? 0;
        row.Estimate.IsVisible = !operation.QueuedForArchive && operation.ShowEstimate && !operation.Finished && !paused;
        var elapsed = operation.Elapsed.Elapsed;
        row.Estimate.Text = operation.CompressionOnlyEstimate
            ? FormatCompressionEstimate(operation.Progress, operation.Compression?.SecondsRemaining(elapsed))
            : FormatOperationEstimate(operation.Progress, elapsed);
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

    private static string FormatCompressionEstimate(double? percent, double? seconds)
    {
        var prefix = percent.HasValue ? $"{Math.Floor(percent.Value)}% · " : "";
        if (seconds is not > 0) return prefix + "Estimating time remaining…";

        var rounded = Math.Ceiling(seconds.Value);
        var hours = Math.Floor(rounded / 3600);
        var minutes = Math.Floor(rounded % 3600 / 60);
        var remainder = rounded % 60;
        var duration = hours > 0 ? $"{hours} hr {minutes} min {remainder} s"
            : minutes > 0 ? $"{minutes} min {remainder} s" : $"{remainder} s";
        return prefix + $"About {duration} left to compress";
    }
}
