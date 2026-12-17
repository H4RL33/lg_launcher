using System.ComponentModel;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace LGLauncher.Components;

public sealed class FrostedContextMenu : ContextMenu
{
    public static readonly StyledProperty<double> RevealProgressProperty =
        AvaloniaProperty.Register<FrostedContextMenu, double>(nameof(RevealProgress), 1d);

    private Panel? _surface;
    private Border? _backdrop;
    private Border? _viewport;
    private RenderTargetBitmap? _snapshot;
    private CancellationTokenSource? _motion;
    private bool _collapsing;
    private PixelPoint? _pointerAnchor;
    private bool _revealUpwards;
    private (Popup Host, PlacementMode Placement, Rect? Rect)? _originalPlacement;

    static FrostedContextMenu()
    {
        ContextRequestedEvent.AddClassHandler<Control>((control, args) =>
        {
            if (control.ContextMenu is FrostedContextMenu menu && !menu.IsOpen)
                menu._pointerAnchor = args.TryGetPosition(control, out var point) ? control.PointToScreen(point) : null;
        }, RoutingStrategies.Tunnel);
    }

    public FrostedContextMenu()
    {
        Opened += (_, _) => Present();
        Closing += Dismiss;
        Closed += (_, _) => Reset();
    }

    public double RevealProgress => GetValue(RevealProgressProperty);
    public static IMultiValueConverter HighlightRadius { get; } = new HighlightRadiusConverter();

    private sealed class HighlightRadiusConverter : IMultiValueConverter
    {
        public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture) =>
            values is [Rect bounds, CornerRadius radius]
                ? new CornerRadius(Math.Min(radius.TopLeft, Math.Min(bounds.Width, bounds.Height) / 2))
                : default(CornerRadius);
    }

    // The menu uses a uniform stroke and padding. Keep the inner arc concentric with its frame.
    internal static CornerRadius InsetRadius(CornerRadius radius, Thickness padding, Thickness stroke) =>
        new(Math.Max(0, radius.TopLeft - padding.Left - stroke.Left));

    public bool IsPointerPlacement => (_originalPlacement?.Placement ?? (Parent as Popup)?.Placement) == PlacementMode.Pointer;

    protected override void OnApplyTemplate(TemplateAppliedEventArgs args)
    {
        if (_surface != null) _surface.SizeChanged -= ResizeClip;
        base.OnApplyTemplate(args);
        _surface = args.NameScope.Find<Panel>("RevealSurface");
        _backdrop = args.NameScope.Find<Border>("FrostedBackdrop");
        _viewport = args.NameScope.Find<Border>("MenuViewport");
        UpdateViewportRadius();
        if (_surface == null) return;
        _surface.SizeChanged += ResizeClip;
        UpdateClip();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RevealProgressProperty) UpdateClip();
        if (change.Property == CornerRadiusProperty || change.Property == PaddingProperty ||
            change.Property == BorderThicknessProperty) UpdateViewportRadius();
    }

    private void UpdateViewportRadius()
    {
        if (_viewport != null) _viewport.CornerRadius = InsetRadius(CornerRadius, Padding, BorderThickness);
    }

    private void ResizeClip(object? sender, SizeChangedEventArgs args) => UpdateClip();

    private void UpdateClip()
    {
        if (_surface == null) return;
        ApplyRevealClip(_surface, RevealProgress, _revealUpwards);
    }

    internal static void ApplyRevealClip(Control surface, double progress, bool upwards)
    {
        if (progress >= 1)
        {
            surface.Clip = null;
            return;
        }
        // Assign a new clip so Avalonia synchronizes the changed geometry to the compositor.
        var height = surface.Bounds.Height * Math.Clamp(progress, 0, 1);
        surface.Clip = new RectangleGeometry(
            new Rect(0, upwards ? surface.Bounds.Height - height : 0, surface.Bounds.Width, height));
    }

    private void Present()
    {
        var pointerAnchor = _pointerAnchor;
        Reset();
        UpdateLayout();
        if (_surface == null || Parent is not Popup { PlacementTarget: { } target } popup ||
            TopLevel.GetTopLevel(target) is not Window window) return;
        Classes.Set("lg-motion", window.Classes.Contains("lg-motion"));
        _revealUpwards = PlaceForReveal(popup, target, window, pointerAnchor, _surface);
        if (!window.Classes.Contains("lg-opaque") && !window.Classes.Contains("lg-opaque-context-menus") &&
            window.Content is Control content && _backdrop != null) _snapshot = CaptureBackdrop(content, _backdrop);
        if (!window.Classes.Contains("lg-motion")) return;

        StartMotion(0d, 1d);
    }

    private bool PlaceForReveal(Popup popup, Control target, Window window, PixelPoint? pointerAnchor, Panel surface)
    {
        var placement = popup.Placement;
        var anchor = popup.PlacementRect ?? new Rect(target.Bounds.Size);
        if (placement == PlacementMode.Pointer && pointerAnchor is { } point)
            anchor = new Rect(target.PointToClient(point), new Size(1, 1));

        var top = target.PointToScreen(anchor.TopLeft);
        var bottom = surface.PointToScreen(new Point(0, surface.Bounds.Height));
        var clientBottom = window.PointToScreen(new Point(0, window.ClientSize.Height));
        var pointerOverflow = placement == PlacementMode.Pointer && pointerAnchor != null &&
            top.Y + surface.Bounds.Height * window.RenderScaling > clientBottom.Y;
        if (!pointerOverflow && bottom.Y <= top.Y + 1) return true;

        // Native popups can fit on the monitor while overflowing the launcher window.
        var above = placement switch
        {
            PlacementMode.Pointer when pointerAnchor != null => PlacementMode.TopEdgeAlignedLeft,
            PlacementMode.BottomEdgeAlignedLeft => PlacementMode.TopEdgeAlignedLeft,
            PlacementMode.BottomEdgeAlignedRight => PlacementMode.TopEdgeAlignedRight,
            PlacementMode.Bottom => PlacementMode.Top,
            _ => placement
        };
        if (above == placement || (!pointerOverflow && bottom.Y <= clientBottom.Y)) return false;

        _originalPlacement = (popup, placement, popup.PlacementRect);
        if (placement == PlacementMode.Pointer) popup.SetCurrentValue(Popup.PlacementRectProperty, anchor);
        popup.SetCurrentValue(Popup.PlacementProperty, above);
        return true;
    }

    private void Dismiss(object? sender, CancelEventArgs args)
    {
        if (args.Cancel || !IsOpen || RevealProgress <= 0 ||
            Parent is not Popup { PlacementTarget: { IsEffectivelyVisible: true } target } popup ||
            TopLevel.GetTopLevel(target) is not Window { IsVisible: true } window ||
            !window.Classes.Contains("lg-motion")) return;
        args.Cancel = true;
        if (_collapsing) return;

        _collapsing = true;
        popup.IsHitTestVisible = false;
        StartMotion(RevealProgress, 0d, popup);
    }

    internal static RenderTargetBitmap? CaptureBackdrop(Control content, Border backdrop)
    {
        if (!backdrop.IsAttachedToVisualTree() || content.Bounds.Width <= 0 ||
            content.Bounds.Height <= 0 || backdrop.Bounds.Width <= 0 || backdrop.Bounds.Height <= 0) return null;
        var size = content.Bounds.Size;
        var origin = content.PointToClient(backdrop.PointToScreen(default));
        var sampledArea = new Rect(origin, backdrop.Bounds.Size).Intersect(new Rect(size));
        if (sampledArea.Width <= 0 || sampledArea.Height <= 0) return null;

        // Sample the owning window once at low resolution, including for menus hosted in a separate native popup.
        var scale = Math.Min(.5, 600 / Math.Max(size.Width, size.Height));
        var snapshot = new RenderTargetBitmap(PixelSize.FromSize(size, scale), new Vector(96 * scale, 96 * scale));
        snapshot.Render(content);
        backdrop.Background = new ImageBrush(snapshot)
        {
            SourceRect = new RelativeRect(
                sampledArea.X / size.Width, sampledArea.Y / size.Height,
                sampledArea.Width / size.Width, sampledArea.Height / size.Height, RelativeUnit.Relative),
            DestinationRect = new RelativeRect(new Rect(sampledArea.Position - (Vector)origin, sampledArea.Size), RelativeUnit.Absolute),
            Stretch = Stretch.Fill
        };
        return snapshot;
    }

    private void StartMotion(double from, double to, Popup? dismiss = null)
    {
        StopMotion();
        SetValue(RevealProgressProperty, from);
        var motion = new CancellationTokenSource();
        _motion = motion;
        _ = Animate(motion, from, to, dismiss);
    }

    private async Task Animate(CancellationTokenSource motion, double from, double to, Popup? dismiss)
    {
        try { await ViewMotion.RevealFromTop(this, RevealProgressProperty, from, to, motion.Token); }
        catch (OperationCanceledException) { }
        finally
        {
            if (_motion == motion)
            {
                _motion = null;
                SetValue(RevealProgressProperty, to);
                // Close the host directly because its IsOpen property may already have requested a close.
                dismiss?.Close();
            }
            motion.Dispose();
        }
    }

    private void StopMotion()
    {
        var motion = _motion;
        _motion = null;
        motion?.Cancel();
    }

    private void Reset()
    {
        StopMotion();
        if (_originalPlacement is { } original)
        {
            original.Host.SetCurrentValue(Popup.PlacementProperty, original.Placement);
            original.Host.SetCurrentValue(Popup.PlacementRectProperty, original.Rect);
            _originalPlacement = null;
        }
        _collapsing = false;
        _pointerAnchor = null;
        _revealUpwards = false;
        if (Parent is Popup popup) popup.IsHitTestVisible = true;
        SetValue(RevealProgressProperty, 1d);
        if (_backdrop != null) _backdrop.Background = null;
        _snapshot?.Dispose();
        _snapshot = null;
    }
}
