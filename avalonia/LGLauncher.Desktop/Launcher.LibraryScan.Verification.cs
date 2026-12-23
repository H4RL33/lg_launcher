using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task VerifyLibraryScanOperations(string previews)
    {
        Require(!IsFooterFlyoutOpen(OpenOperations) && _libraryScanOperation is { Finished: true },
            "The startup scan should finish in Operations without opening its fly-out.");
        var originalSize = (Width, Height);
        const string session = "library-scan-fixture";
        _playing.Add(session);
        try
        {
            await ScanLibrary();
            Require(!IsFooterFlyoutOpen(OpenOperations) && _libraryScanOperation is { IsPaused: true, Finished: false },
                "A library scan requested during play did not wait quietly.");
            var operation = _libraryScanOperation!;
            OpenOperations.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => IsFooterFlyoutOpen(OpenOperations) && _footerOperationRows.ContainsKey(operation),
                "The Operations fly-out did not expose the queued library scan.");
            foreach (var requested in new[] { (730, 645), (1230, 805), (1600, 900) })
            {
                var size = FitVerificationWindow(requested.Item1, requested.Item2);
                (Width, Height) = size;
                await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3 && StatusFlyout.Bounds.Width > 0,
                    "Folder Operations did not fit the window.");
                await Task.Delay(100);
                UpdateLayout();
                var title = StatusFlyout.GetVisualDescendants().OfType<TextBlock>().Single(label =>
                    Equals(ToolTip.GetTip(label), operation.Target));
                var row = _footerOperationRows[operation];
                Require(Grid.GetColumn(OpenReviews) == 0 &&
                    title.Text == "Library scan · " + Path.GetFileName(operation.Target) &&
                    row.Stage.Text == "Paused during gameplay" && row.Cancel.IsEnabled && !row.Estimate.IsVisible &&
                    OpenReviews.IsEffectivelyVisible,
                    "Folder Operations did not preserve an accessible review action and correct scan controls.");
                Capture(Path.Combine(previews, $"library-scan-operations-{size.Width}.png"));
            }

            _footerOperationRows[operation].Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(operation.Finished && !_rescan && _discoveries.Count == 1,
                "Canceling a deferred scan changed existing discoveries or left a queued scan.");
            _playing.Remove(session);
            DismissFooterFlyout();
            Navigate(Page.Storage);
            UpdateLayout();
            RescanLibraryFolder();
            await WaitFor(() => _libraryScanOperation is { Finished: true } scan && scan != operation,
                "Rescan did not finish as a new operation.");
            Require(_libraryScanOperation?.Stage == "Library scan complete." &&
                !_footerOperations.Contains(operation) && _discoveries.Count == 1,
                "Rescan did not update discoveries and replace the previous scan result.");
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetName(button) == "Choose game library directory" && Equals(ToolTip.GetTip(button), _library.Folder)),
                "Storage did not show the game library path button.");

            DismissFooterFlyout();
            OpenReviews.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(_page == Page.Discoveries, "Items for review no longer opens Discoveries.");
            var originalDirectory = _library.Folder!;
            var replacement = Directory.CreateDirectory(Path.Combine(previews, "selected-library")).FullName;
            var replacementGame = Path.Combine(replacement, "New game.exe");
            File.WriteAllBytes(replacementGame, []);
            await ChooseDirectory(replacement);
            await WaitFor(() => _discoveries.Any(item => item.Path == replacementGame),
                "Discovery did not scan the newly selected directory.");
            Require(_store.Load().Folder == replacement, "Storage did not save the selected game library directory.");
            var liveGame = Path.Combine(replacement, "Live discovery.exe");
            File.WriteAllBytes(liveGame, []);
            await WaitFor(() => _discoveries.Any(item => item.Path == liveGame),
                "Live discovery did not follow the newly selected directory.");
            await ChooseDirectory(originalDirectory);
            await WaitFor(() => _discoveries.Any(item => item.Path == Path.Combine(originalDirectory, "New Discovery.exe")),
                "Discovery did not restore the original library fixture.");
        }
        finally
        {
            _playing.Remove(session);
            DismissFooterFlyout();
            (Width, Height) = originalSize;
            Navigate(Page.Home);
        }
    }

    private async Task ChooseDirectory(string path)
    {
        Navigate(Page.Storage);
        UpdateLayout();
        await WaitFor(() => PageBody.GetVisualDescendants().OfType<Button>().Any(button =>
            AutomationProperties.GetName(button) == "Choose game library directory"), "The library path did not load.");
        var trigger = PageBody.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == "Choose game library directory");
        trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => DialogHost.HasModal, "The game library setting did not open the directory picker.");
        await PickFixtureDirectory(path);
        await WaitFor(() => _library.Folder == path && !DialogHost.HasModal, "The new game library directory did not take effect.");
    }

    private async Task PickFixtureDirectory(string path)
    {
        var picker = DialogHost.Children.OfType<ModalDialog>().Last();
        UpdateLayout();
        var address = picker.GetVisualDescendants().OfType<TextBox>().Single(field => field.Name == "WebFilesPath");
        var selected = picker.GetVisualDescendants().OfType<TextBox>().Single(field => field.Name == "LocalPickerPath");
        address.Text = path;
        address.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
        var choose = picker.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Use this folder"));
        await WaitFor(() => selected.Text == path && choose.IsEnabled, "The picker did not reach the requested directory.");
        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !DialogHost.Children.Contains(picker), "The directory picker did not close.");
    }

    private async Task VerifyOperationsFlyout(string root)
    {
        var previous = _page;
        ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations);
        Require(IsFooterFlyoutOpen(OpenOperations) && _page == previous && !DialogHost.HasModal,
            "Opening Operations changed or blocked the current page.");
        ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations);
        Require(!IsFooterFlyoutOpen(OpenOperations), "Pressing Operations again did not dismiss the fly-out.");
        ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations);
        HandleKeys(this, new KeyEventArgs { Key = Key.Escape });
        Require(!IsFooterFlyoutOpen(OpenOperations), "Escape did not dismiss the Operations fly-out.");
        await VerifyFooterSlide(root);
        StopWatchers();
        var testScan = TrackLibraryScan(root, false);
        OpenFooterFlyout(OpenOperations, "Operations", BuildOperations);
        var scanKey = _footerOperationRows[testScan].Surface.Tag;
        var scanBar = _footerOperationRows[testScan].Progress;
        await Task.Delay(450);
        UpdateLayout();
        Require(scanBar.Height == 6 && scanBar.IsIndeterminate && Equals(scanBar.Foreground, this.FindResource("LG.Accent")),
            "The running scan lost its height or dynamic accent.");
        Capture(Path.Combine(root, "scan-running.png"));
        FinishFooterOperation(testScan, "Library scan complete.", succeeded: true);
        await Task.Delay(300);
        Require(!scanBar.IsIndeterminate && scanBar.Height == 6 && Equals(scanBar.Foreground, this.FindResource("LG.Accent")),
            "The completed scan changed its bar style.");
        Capture(Path.Combine(root, "scan-finished.png"));
        var nextScan = TrackLibraryScan(root, false);
        Require(Equals(_footerOperationRows[nextScan].Surface.Tag, scanKey),
            "Repeated watcher scans created separate animation slots.");
        FinishFooterOperation(nextScan, "Library scan complete.", succeeded: true);
        StartWatcher();
        var moving = BeginFooterOperation("Moving game", "Move fixture", "Measuring…", () => { });
        var report = MovePass(moving, "Verifying copy", 1024 * 1024, 1, 5, CancellationToken.None);
        report(512 * 1024);
        await WaitFor(() => moving.Progress is > 29 and < 30 && moving.Stage.Contains("512 KiB of 1 MiB"),
            "The move did not report byte progress within its verification pass.");
        await Task.Delay(350);
        Capture(Path.Combine(root, "move-progress.png"));
        FinishFooterOperation(moving, "Game moved.", succeeded: true);
        var canceled = false;
        var operation = BeginFooterOperation("Archiving game", "Progress fixture", "Compressing files…", () => canceled = true);
        var pause = AttachArchivePause(operation, pauseForGameplay: false);
        var actions = _footerOperationRows[operation];
        Require(actions.Pause.IsVisible && actions.Pause.Classes.Contains("quiet") &&
            actions.Cancel.Classes.Contains("quiet") && actions.Pause.Content is SymbolIcon && actions.Cancel.Content is SymbolIcon,
            "The archive did not show quiet symbolic Pause and Cancel actions.");
        actions.Pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var checkpoint = pause.CheckpointAsync(CancellationToken.None);
        await WaitFor(() => operation.IsPaused, "The Pause action did not hold the archive at its checkpoint.");
        Require(!checkpoint.IsCompleted && actions.Stage.Text == "Paused" &&
            AutomationProperties.GetName(actions.Pause)?.StartsWith("Resume", StringComparison.Ordinal) == true,
            "Manual pause did not show a Resume action.");
        actions.Pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await checkpoint;
        Require(!operation.IsPaused && operation.Elapsed.IsRunning, "The Resume action did not release the checkpoint.");
        operation.Progress = 42;
        UpdateOperationRow(operation);
        Require(FormatOperationEstimate(42, TimeSpan.FromSeconds(30)).Contains("42 s left", StringComparison.Ordinal),
            "The Operations ETA did not use elapsed time and progress.");
        var rate = new CompressionRate(200);
        rate.Record(TimeSpan.Zero, 0);
        rate.Record(TimeSpan.FromSeconds(5), 10);
        rate.Record(TimeSpan.FromSeconds(10), 20);
        Require(rate.SecondsRemaining(TimeSpan.FromSeconds(10)) == 90, "Compression ETA did not use bytes remaining.");
        rate.Record(TimeSpan.FromSeconds(15), 60);
        rate.Record(TimeSpan.FromSeconds(20), 100);
        Require(rate.SecondsRemaining(TimeSpan.FromSeconds(20)) == 12.5, "Compression ETA kept outdated throughput.");
        rate.Restart(TimeSpan.FromSeconds(20));
        Require(rate.SecondsRemaining(TimeSpan.FromSeconds(20)) == null, "Compression ETA kept samples across a pause.");
        rate.Record(TimeSpan.FromSeconds(24), 140);
        Require(rate.SecondsRemaining(TimeSpan.FromSeconds(24)) == 6 &&
            rate.SecondsRemaining(TimeSpan.FromSeconds(34)) == null, "Compression ETA did not expire after progress stalled.");
        Require(FormatCompressionEstimate(42, 3723.2) == "42% · About 1 hr 2 min 4 s left to compress",
            "Compression ETA did not format hours, minutes, and seconds.");

        operation.CompressionOnlyEstimate = true;
        operation.Compression = new CompressionRate(5000);
        var elapsed = operation.Elapsed.Elapsed;
        operation.Compression.Record(elapsed - TimeSpan.FromSeconds(5), 0);
        operation.Compression.Record(elapsed, 5);
        UpdateOperationRow(operation);
        Require(_footerOperationRows[operation].Estimate.Text?.EndsWith("left to compress", StringComparison.Ordinal) == true,
            "The Operations row did not show the compression estimate.");
        foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            var size = FitVerificationWindow(requested.Item1, requested.Item2);
            (Width, Height) = size;
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3 && StatusFlyout.Bounds.Width > 0,
                "Operations did not fit the window.");
            var surface = _footerOperationRows[operation].Surface;
            var rowLeft = surface.TranslatePoint(default, StatusFlyout)!.Value.X;
            var rowRight = surface.TranslatePoint(new Point(surface.Bounds.Width, 0), StatusFlyout)!.Value.X;
            Require(Math.Abs(rowLeft - (StatusFlyout.Bounds.Width - rowRight)) < 2,
                "Operations row did not have equal side insets.");
            Capture(Path.Combine(root, $"operations-{size.Width}.png"));
        }
        _footerOperationRows[operation].Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(canceled && !operation.CanCancel, "Operations did not forward Cancel to its owner.");
        FinishFooterOperation(operation, "Game archiving canceled.");
        var succeeded = BeginFooterOperation("Successful fixture", "Test", "Working", () => { }, openFlyout: false);
        var failed = BeginFooterOperation("Failed fixture", "Test", "Working", () => { }, openFlyout: false);
        var previousMotion = _motion;
        _motion = true;
        var active = BeginFooterOperation("Active fixture", "Test", "Working", () => { }, openFlyout: false);
        var incoming = _footerOperationRows[active].Surface;
        await WaitFor(() => incoming.Opacity is > 0 and < 1 && incoming.Bounds.Height > 0,
            "The new operation did not slide into the list.");
        Capture(Path.Combine(root, "operations-row-in.png"));
        await WaitFor(() => incoming.Opacity == 1, "The incoming operation did not settle.");
        FinishFooterOperation(succeeded, "Done", succeeded: true);
        FinishFooterOperation(failed, "Failed");
        var now = Stopwatch.GetTimestamp();
        PruneExpiredFooterOperations(now);
        Require(_footerOperations.Contains(operation) && _footerOperations.Contains(succeeded) && _footerOperations.Contains(failed),
            "Terminal operations did not remain visible briefly.");
        UpdateLayout();
        var outgoing = _footerOperationRows[succeeded].Surface;
        var fullHeight = ((Control)StatusFlyout.Content!).Bounds.Height;
        PruneExpiredFooterOperations(now + (long)(Stopwatch.Frequency * OperationResultLifetime.TotalSeconds));
        var shrinking = (Control)StatusFlyout.Content!;
        await WaitFor(() => outgoing.Opacity is > 0 and < 1 && !outgoing.IsEnabled &&
            shrinking.Bounds.Height < fullHeight && shrinking.Bounds.Height > incoming.Bounds.Height,
            "The list did not shrink while completed rows slid out.");
        Capture(Path.Combine(root, "operations-row-out.png"));
        await WaitFor(() => outgoing.Parent == null, "Cleared operations remained in the list.");
        Require(!_footerOperations.Contains(operation) && !_footerOperations.Contains(succeeded) &&
            !_footerOperations.Contains(failed) && _footerOperations.Contains(active),
            "Expiring finished operations removed an active operation or left a terminal row behind.");
        _motion = false;
        _footerOperations.Remove(active);
        RefreshOperationCount();
        RefreshFooterFlyout(OpenOperations);
        Require(StatusFlyout.Content is StackPanel { Children.Count: 1 } empty && empty.Children[0] is TextBlock { Opacity: 1 },
            "Reduce Motion delayed the empty state.");
        CloseFooterFlyout();
        _motion = previousMotion;
    }

    private async Task VerifyFooterSlide(string root)
    {
        var previousMotion = _motion;
        try
        {
            _motion = true;
            OpenFooterFlyout(OpenOperations, "Operations", BuildOperations);
            Require(IsFooterFlyoutOpen(OpenOperations) && Offset() > 0 && StatusFlyout.Opacity > 0,
                "Operations did not begin visibly below its resting position.");
            await WaitFor(() => Offset() == 0 && StatusFlyout.Opacity == 1,
                "Operations did not finish sliding into view.");
            CloseFooterFlyout();
            Require(_footerPopup.IsOpen && !IsFooterFlyoutOpen(OpenOperations) && !StatusFlyout.IsHitTestVisible,
                "The footer popup closed before its exit animation or could still take input.");
            await WaitFor(() => Offset() > 0 && Offset() < FooterFlyoutSlide && StatusFlyout.Opacity < 1,
                "Operations did not slide out before closing.");
            Capture(Path.Combine(root, "operations-slide-out.png"));
            OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
            await WaitFor(() => IsFooterFlyoutOpen(OpenNotifications) && Offset() == 0 && StatusFlyout.Opacity == 1,
                "Switching to Notifications during an exit did not reverse the motion.");
            _footerPopup.Popup.Close();
            Require(_footerPopup.IsOpen && !IsFooterFlyoutOpen(OpenNotifications),
                "The popup did not animate its light-dismiss close.");
            await WaitFor(() => !_footerPopup.IsOpen, "The exit animation did not close the host.");

            _motion = false;
            OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
            Require(IsFooterFlyoutOpen(OpenNotifications) && Offset() == 0 && StatusFlyout.Opacity == 1,
                "Reduce Motion did not open Notifications immediately.");
            CloseFooterFlyout();
            Require(!_footerPopup.IsOpen, "Reduce Motion did not close Notifications immediately.");
        }
        finally
        {
            DismissFooterFlyout();
            _motion = previousMotion;
        }

        double Offset() => StatusFlyout.RenderTransform?.Value.M32 ?? 0;
    }

}
