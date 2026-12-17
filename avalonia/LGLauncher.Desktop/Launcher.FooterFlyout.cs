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
            if (args.Key != Key.Escape || _archiveQueueDragActive) return;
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
        var next = build();
        if (preservePosition && IsFooterFlyoutOpen(anchor) && !_archiveQueueDragActive && CanAnimate(StatusFlyout) &&
            StatusFlyout.Content is StackPanel previous && next is StackPanel list && Equals(previous.Tag, list.Tag))
            AnimateFooterRows(previous, list);
        StatusFlyout.Content = next;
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

    private void AnimateFooterRows(StackPanel previous, StackPanel list)
    {
        // Retain departing visuals only. The new list already owns all live actions.
        var changes = new List<(Control Row, double From, bool Leaving)>();
        static object? Key(Control row) => row.Tag ?? AutomationProperties.GetAutomationId(row);
        var old = previous.Children.ToArray();
        foreach (var row in list.Children)
        {
            var from = old.FirstOrDefault(item => Equals(Key(item), Key(row)))?.Opacity ?? 0;
            if (from < 1) changes.Add((row, from, false));
        }
        for (var index = 0; index < old.Length; index++)
        {
            var row = old[index];
            if (row.Opacity == 0 || list.Children.Any(item => Equals(Key(item), Key(row)))) continue;
            previous.Children.Remove(row);
            row.IsHitTestVisible = false;
            row.IsEnabled = false;
            row.Focusable = false;
            list.Children.Insert(Math.Min(index, list.Children.Count), row);
            changes.Add((row, row.Opacity, true));
        }
        if (changes.Count == 0) return;

        var host = TopLevel.GetTopLevel(StatusFlyout) ?? this;
        var spacing = list.Spacing;
        list.Spacing = 0;
        var started = Stopwatch.GetTimestamp();
        var easing = new CubicEaseOut();
        Apply(0);
        host.RequestAnimationFrame(Frame);

        void Frame(TimeSpan timestamp)
        {
            if (StatusFlyout.Content != list) return;
            var progress = Stopwatch.GetElapsedTime(started).TotalMilliseconds / 220;
            if (progress < 1 && CanAnimate(StatusFlyout) && !_archiveQueueDragActive)
            {
                Apply(progress);
                host.RequestAnimationFrame(Frame);
                return;
            }
            foreach (var (row, _, leaving) in changes)
            {
                if (leaving) list.Children.Remove(row);
                else
                {
                    row.Opacity = 1;
                    row.RenderTransform = null;
                    row.MaxHeight = double.PositiveInfinity;
                    row.ClearValue(ClipToBoundsProperty);
                    row.ClearValue(MinHeightProperty);
                }
            }
            foreach (var row in list.Children) row.Margin = default;
            list.Spacing = spacing;
        }

        void Apply(double progress)
        {
            foreach (var (row, from, leaving) in changes)
            {
                var amount = leaving ? from * (1 - progress * progress * (3 - 2 * progress)) : from + (1 - from) * easing.Ease(progress);
                row.Opacity = amount;
                row.RenderTransform = new TranslateTransform(32 * (1 - amount), 0);
                row.ClipToBounds = true;
                row.Margin = default;
                row.MaxHeight = double.PositiveInfinity;
                row.Measure(new Size(list.Bounds.Width > 0 ? list.Bounds.Width : previous.Bounds.Width, double.PositiveInfinity));
                row.MinHeight = 0;
                row.MaxHeight = row.DesiredSize.Height * amount;
            }
            // Include each gap in the resize, even when the final row becomes the empty message.
            double preceding = 0;
            foreach (var row in list.Children)
            {
                row.Margin = new Thickness(0, spacing * Math.Clamp(preceding + row.Opacity - 1, 0, row.Opacity), 0, 0);
                preceding += row.Opacity;
            }
        }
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
