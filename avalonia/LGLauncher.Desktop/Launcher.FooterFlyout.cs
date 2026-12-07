using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private Button? _footerFlyoutAnchor;
    private Func<Control>? _buildFooterFlyout;

    private void InitializeFooterFlyout()
    {
        StatusFlyoutPopup.PlacementTarget = StatusSurface;
        StatusFlyoutPopup.OverlayInputPassThroughElement = StatusSurface;
        StatusFlyout.CloseCommand = new LauncherCommand(CloseFooterFlyout);
        StatusFlyoutPopup.Closed += (_, _) =>
        {
            _footerFlyoutAnchor?.Classes.Set("selected", false);
            _footerFlyoutAnchor = null;
            _buildFooterFlyout = null;
            StatusFlyout.Content = null;
        };
        StatusFlyout.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            CloseFooterFlyout();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        ShellSurface.SizeChanged += (_, _) => SizeFooterFlyout();
    }

    private bool IsFooterFlyoutOpen(Button anchor) => StatusFlyoutPopup.IsOpen && _footerFlyoutAnchor == anchor;

    private void ToggleFooterFlyout(Button anchor, string title, Func<Control> buildContent)
    {
        if (IsFooterFlyoutOpen(anchor)) CloseFooterFlyout();
        else OpenFooterFlyout(anchor, title, buildContent);
    }

    private void OpenFooterFlyout(Button anchor, string title, Func<Control> buildContent)
    {
        if (_closed || DialogHost.HasModal) return;
        var alreadyOpen = StatusFlyoutPopup.IsOpen;
        _footerFlyoutAnchor?.Classes.Set("selected", false);
        _footerFlyoutAnchor = anchor;
        _buildFooterFlyout = buildContent;
        anchor.Classes.Set("selected", true);
        StatusFlyout.Header = title;
        AutomationProperties.SetName(StatusFlyout, title);
        RefreshFooterFlyout(anchor);
        SizeFooterFlyout();
        if (!alreadyOpen)
        {
            // A separate popup window can layer above WebView2's native browser child.
            StatusFlyoutPopup.ShouldUseOverlayLayer = _page != Page.Web || _webView != WebView.Browser;
            StatusFlyoutPopup.IsOpen = true;
        }
        StatusFlyout.Focus();
    }

    private void RefreshFooterFlyout(Button anchor)
    {
        if (_footerFlyoutAnchor != anchor || _buildFooterFlyout is not { } build) return;
        var scroll = FooterFlyoutScroll();
        var offset = scroll?.Offset;
        var focus = TopLevel.GetTopLevel(StatusFlyout)?.FocusManager?.GetFocusedElement() as Control;
        var focusId = focus != null && StatusFlyout.IsVisualAncestorOf(focus) ? AutomationProperties.GetAutomationId(focus) : null;
        StatusFlyout.Content = build();
        if (!StatusFlyoutPopup.IsOpen || offset == null) return;
        var content = StatusFlyout.Content;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsFooterFlyoutOpen(anchor) || !ReferenceEquals(content, StatusFlyout.Content)) return;
            if (FooterFlyoutScroll() is { } current) current.Offset = offset.Value;
            if (!string.IsNullOrEmpty(focusId))
            {
                var replacement = StatusFlyout.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                    AutomationProperties.GetAutomationId(control) == focusId && control.IsEffectivelyEnabled);
                if (replacement?.Focus() != true) StatusFlyout.Focus();
            }
        }, DispatcherPriority.Loaded);
    }

    private ScrollViewer? FooterFlyoutScroll() => StatusFlyout.GetVisualDescendants().OfType<ScrollViewer>()
        .FirstOrDefault(viewer => viewer.Name == "FooterFlyoutScroll");

    private void CloseFooterFlyout()
    {
        if (!StatusFlyoutPopup.IsOpen) return;
        var anchor = _footerFlyoutAnchor;
        StatusFlyoutPopup.IsOpen = false;
        anchor?.Focus();
    }

    private void SizeFooterFlyout()
    {
        StatusFlyout.Width = Math.Clamp(ShellSurface.Bounds.Width - 20, 260, 440);
        StatusFlyout.MaxHeight = Math.Clamp(ShellSurface.Bounds.Height - StatusSurface.Bounds.Height - 48, 160, 560);
    }
}
