using Avalonia;
using System.Diagnostics;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const double FooterFlyoutSlide = 18;
    private const double FooterFlyoutOpeningOpacity = .3;
    private readonly FooterFlyout StatusFlyout = new() { Name = "StatusFlyout" };
    private FooterPopup _footerPopup = null!;
    private Button? _footerFlyoutAnchor;
    private Func<Control>? _buildFooterFlyout;
    private bool _footerFlyoutClosing;

    private void InitializeFooterFlyout()
    {
        _footerPopup = new FooterPopup(StatusFlyout)
        {
            Placement = PlacementMode.TopEdgeAlignedRight,
            HorizontalOffset = -10,
            VerticalOffset = -7,
            OverlayDismissEventPassThrough = true,
            OverlayInputPassThroughElement = StatusSurface
        };
        _footerPopup.Popup.InheritsTransform = true;
        SmoothScroll.EnableWheel(StatusFlyout);
        StatusFlyout.CloseCommand = new LauncherCommand(CloseFooterFlyout);
        _footerPopup.Closing += (_, args) =>
        {
            if (!CanAnimate(StatusFlyout)) return;
            args.Cancel = true;
            if (_footerFlyoutClosing) return;
            _footerFlyoutClosing = true;
            _footerFlyoutAnchor?.Classes.Set("selected", false);
            StatusFlyout.IsHitTestVisible = false;
            SlideFooterFlyout(opening: false);
        };
        _footerPopup.Closed += (_, _) =>
        {
            CancelMotion(StatusFlyout);
            _footerOperationRows.Clear();
            _footerFlyoutClosing = false;
            _footerFlyoutAnchor?.Classes.Set("selected", false);
            _footerFlyoutAnchor = null;
            _buildFooterFlyout = null;
            StatusFlyout.Content = null;
            SetFooterSlidePosition(0, 1);
            StatusFlyout.IsHitTestVisible = true;
        };
        StatusFlyout.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            CloseFooterFlyout();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        ShellSurface.SizeChanged += (_, _) => SizeFooterFlyout();
    }

    private bool IsFooterFlyoutOpen(Button anchor) =>
        _footerPopup.IsOpen && !_footerFlyoutClosing && _footerFlyoutAnchor == anchor;

    private void ToggleFooterFlyout(Button anchor, string title, Func<Control> buildContent)
    {
        if (IsFooterFlyoutOpen(anchor)) CloseFooterFlyout();
        else OpenFooterFlyout(anchor, title, buildContent);
    }

    private void OpenFooterFlyout(Button anchor, string title, Func<Control> buildContent)
    {
        if (_closed || DialogHost.HasModal) return;
        var alreadyOpen = _footerPopup.IsOpen;
        var slide = !alreadyOpen || _footerFlyoutClosing;
        var sameAnchor = _footerFlyoutAnchor == anchor;
        _footerFlyoutClosing = false;
        StatusFlyout.IsHitTestVisible = true;
        _footerFlyoutAnchor?.Classes.Set("selected", false);
        _footerFlyoutAnchor = anchor;
        _buildFooterFlyout = buildContent;
        anchor.Classes.Set("selected", true);
        StatusFlyout.Header = title;
        AutomationProperties.SetName(StatusFlyout, title);
        if (!sameAnchor) _footerOperationRows.Clear();
        RefreshFooterFlyout(anchor, preservePosition: sameAnchor);
        SizeFooterFlyout();
        if (!alreadyOpen)
        {
            // A separate popup window can layer above WebView2's native browser child.
            _footerPopup.Popup.ShouldUseOverlayLayer = _page != Page.Web || _webView != WebView.Browser;
            if (CanAnimate(StatusSurface)) SetFooterSlidePosition(FooterFlyoutSlide, FooterFlyoutOpeningOpacity);
            _footerPopup.ShowAt(StatusSurface);
        }
        if (slide)
        {
            if (CanAnimate(StatusFlyout)) SlideFooterFlyout(opening: true);
            else SettleFooterFlyoutMotion();
        }
        StatusFlyout.Focus();
    }

    private void RefreshFooterFlyout(Button anchor, bool preservePosition = true)
    {
        if (_footerFlyoutClosing || _footerFlyoutAnchor != anchor || _buildFooterFlyout is not { } build) return;
        var scroll = FooterFlyoutScroll();
        var offset = preservePosition ? scroll?.Offset : null;
        if (scroll != null) SmoothScroll.Cancel(scroll);
        if (!preservePosition && scroll != null) scroll.Offset = default;
        var focus = TopLevel.GetTopLevel(StatusFlyout)?.FocusManager?.GetFocusedElement() as Control;
        var focusId = focus != null && StatusFlyout.IsVisualAncestorOf(focus) ? AutomationProperties.GetAutomationId(focus) : null;
        StatusFlyout.Content = build();
        if (!_footerPopup.IsOpen || offset == null) return;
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
        if (!_footerPopup.IsOpen || _footerFlyoutClosing) return;
        var anchor = _footerFlyoutAnchor;
        _footerPopup.Hide();
        anchor?.Focus();
    }

    private void DismissFooterFlyout() => _footerPopup.HideImmediately();

    private void SettleFooterFlyoutMotion()
    {
        CancelMotion(StatusFlyout);
        if (FooterFlyoutScroll() is { } scroll) SmoothScroll.Cancel(scroll);
        if (_footerFlyoutClosing) DismissFooterFlyout();
        else SetFooterSlidePosition(0, 1);
    }

    private void SlideFooterFlyout(bool opening)
    {
        var offset = StatusFlyout.RenderTransform?.Value.M32 ?? 0;
        var opacity = StatusFlyout.Opacity;
        var targetOffset = opening ? 0 : FooterFlyoutSlide;
        var targetOpacity = opening ? 1d : 0d;
        CancelMotion(StatusFlyout);
        SetFooterSlidePosition(offset, opacity);
        var translation = (TranslateTransform)StatusFlyout.RenderTransform!;
        AnimateMotion(StatusFlyout, async token =>
        {
            var host = TopLevel.GetTopLevel(StatusFlyout) ?? this;
            var duration = opening ? ViewMotion.FadeDuration : TimeSpan.FromMilliseconds(125);
            var easing = new CubicEaseOut();
            var started = Stopwatch.GetTimestamp();
            var finished = new TaskCompletionSource();
            host.RequestAnimationFrame(ApplyFrame);
            await finished.Task.WaitAsync(token);
            if (!opening && !token.IsCancellationRequested) DismissFooterFlyout();

            void ApplyFrame(TimeSpan _)
            {
                if (token.IsCancellationRequested) return;
                var progress = Math.Min(1, Stopwatch.GetElapsedTime(started) / duration);
                if (progress < 1 || opening)
                {
                    // Direct frame values avoid restoring the animation's base position at completion.
                    var amount = easing.Ease(progress);
                    translation.Y = offset + (targetOffset - offset) * amount;
                    StatusFlyout.Opacity = opacity + (targetOpacity - opacity) * amount;
                }
                if (progress < 1) host.RequestAnimationFrame(ApplyFrame);
                else finished.SetResult();
            }
        });
    }

    private void SetFooterSlidePosition(double offset, double opacity)
    {
        StatusFlyout.RenderTransform = new TranslateTransform(0, offset);
        StatusFlyout.Opacity = opacity;
    }

    private void SizeFooterFlyout()
    {
        StatusFlyout.Width = Math.Clamp(ShellSurface.Bounds.Width - 20, 260, 440);
        StatusFlyout.MaxHeight = Math.Clamp(ShellSurface.Bounds.Height - StatusSurface.Bounds.Height - 48, 160, 560);
    }

    private sealed class FooterPopup(FooterFlyout content) : PopupFlyoutBase
    {
        protected override Control CreatePresenter() => content;

        internal void HideImmediately() => HideCore(canCancel: false);
    }
}
