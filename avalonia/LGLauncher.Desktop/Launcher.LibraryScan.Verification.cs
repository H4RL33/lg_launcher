using Avalonia.Automation;
using Avalonia.Controls;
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
            Require(!IsFooterFlyoutOpen(OpenOperations) && _libraryScanOperation is { PausedForGameplay: true, Finished: false },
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
                var watch = StatusFlyout.GetVisualDescendants().OfType<Button>().Single(button =>
                    AutomationProperties.GetName(button) == "Manage library folder");
                var title = StatusFlyout.GetVisualDescendants().OfType<TextBlock>().Single(label =>
                    Equals(ToolTip.GetTip(label), operation.Target));
                var row = _footerOperationRows[operation];
                Require(watch.Content is StatusIndicator { Tone: StatusTone.Active } &&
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
            var manage = StatusFlyout.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Manage library folder");
            manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => DialogHost.HasModal && !IsFooterFlyoutOpen(OpenOperations),
                "The folder control did not open its existing management dialog.");
            DialogHost.DismissTop();

            OpenOperations.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            var rescan = StatusFlyout.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "rescan-library-folder");
            rescan.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => _libraryScanOperation is { Finished: true } scan && scan != operation,
                "Rescan did not finish as a new operation.");
            Require(_libraryScanOperation?.Stage == "Library scan complete." &&
                !_footerOperations.Contains(operation) && _discoveries.Count == 1,
                "Rescan did not update discoveries and replace the previous scan result.");
            DismissFooterFlyout();
            OpenReviews.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(_page == Page.Discoveries, "Items for review no longer opens Discoveries.");
        }
        finally
        {
            _playing.Remove(session);
            DismissFooterFlyout();
            (Width, Height) = originalSize;
            Navigate(Page.Home);
        }
    }
}
