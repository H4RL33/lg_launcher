using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace LGLauncher.Components;

public sealed class FrostedSubmenuItem : MenuItem
{
    private static readonly StyledProperty<double> RevealProgressProperty =
        FrostedContextMenu.RevealProgressProperty.AddOwner<FrostedSubmenuItem>();
    private CancellationTokenSource? _motion;
    private bool _upwards;
    private PlacementMode? _originalPlacement;
    private FrostedContextMenu? _owner;
    private Popup? _popup;
    private Border? _face;
    private Border? _backdrop;
    private Border? _viewport;
    private RenderTargetBitmap? _snapshot;

    protected override Type StyleKeyOverride => typeof(MenuItem);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == RevealProgressProperty && _face != null)
            FrostedContextMenu.ApplyRevealClip(_face, GetValue(RevealProgressProperty), _upwards);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs args)
    {
        if (_popup != null)
        {
            _popup.Opened -= OpenBackdrop;
            _popup.Closed -= CloseBackdrop;
        }
        CloseBackdrop(null, EventArgs.Empty);
        base.OnApplyTemplate(args);
        _popup = args.NameScope.Find<Popup>("PART_Popup");
        _face = _popup?.Child as Border;
        _backdrop = null;
        if (_popup == null || _face?.Child is not { } contents) return;

        _backdrop = new Border
        {
            Name = "FrostedSubmenuBackdrop",
            IsHitTestVisible = false,
            Opacity = .47,
            Effect = new BlurEffect { Radius = 12 }
        };
        _face.Child = null;
        _viewport = new Border { Child = contents, ClipToBounds = true };
        _face.Child = new Panel { Children = { _backdrop, _viewport } };
        _face.ClipToBounds = true;
        _popup.Opened += OpenBackdrop;
        _popup.Closed += CloseBackdrop;
    }

    private async void OpenBackdrop(object? sender, EventArgs args)
    {
        if (_popup == null || _face == null || _backdrop == null || _viewport == null) return;
        var top = TopLevel.GetTopLevel(this);
        while (top is PopupRoot popup) top = popup.ParentTopLevel;
        if (top is not Window window) return;

        _face.Background = window.FindResource("LG.Surface") as IBrush;
        _face.BorderBrush = window.FindResource("LG.Line") as IBrush;
        _face.BorderThickness = new Thickness(1);
        _face.CornerRadius = (CornerRadius)window.FindResource("LG.ControlRadius")!;
        // Fluent adds its own vertical inset around the nested items.
        _face.Padding = (Thickness)window.FindResource("LG.ChoicePopupPadding")!;
        _viewport.CornerRadius = FrostedContextMenu.InsetRadius(_face.CornerRadius, _face.Padding, _face.BorderThickness);
        if (_face.GetVisualDescendants().OfType<ItemsPresenter>().FirstOrDefault() is { } presenter)
            presenter.Margin = default;
        _face.UpdateLayout();
        var bottom = _face.PointToScreen(new Point(0, _face.Bounds.Height));
        var windowBottom = window.PointToScreen(new Point(0, window.ClientSize.Height));
        var trigger = this.PointToScreen(default);
        _upwards = _face.PointToScreen(default).Y < trigger.Y - Bounds.Height * window.RenderScaling;
        if (bottom.Y > windowBottom.Y)
        {
            _originalPlacement = _popup.Placement;
            var side = bottom.X < trigger.X ? PlacementMode.LeftEdgeAlignedBottom : PlacementMode.RightEdgeAlignedBottom;
            _popup.SetCurrentValue(Popup.PlacementProperty, side);
            _upwards = true;
        }
        if (!window.Classes.Contains("lg-opaque") && !window.Classes.Contains("lg-opaque-context-menus") &&
            window.Content is Control content)
            _snapshot = FrostedContextMenu.CaptureBackdrop(content, _backdrop);

        if (!window.Classes.Contains("lg-motion")) return;
        _owner = Parent as FrostedContextMenu;
        if (_owner != null) _owner.PropertyChanged += FollowCollapse;
        using var motion = new CancellationTokenSource();
        _motion = motion;
        SetValue(RevealProgressProperty, 0d);
        try { await ViewMotion.RevealFromTop(this, RevealProgressProperty, 0, 1, motion.Token); }
        catch (OperationCanceledException) when (motion.IsCancellationRequested) { }
        finally
        {
            if (_motion == motion)
            {
                _motion = null;
                SetValue(RevealProgressProperty, 1d);
            }
        }
    }

    private void FollowCollapse(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (_face != null && _owner != null && args.Property == FrostedContextMenu.RevealProgressProperty &&
            _owner.RevealProgress < GetValue(RevealProgressProperty))
            FrostedContextMenu.ApplyRevealClip(_face, _owner.RevealProgress, _upwards);
    }

    private void CloseBackdrop(object? sender, EventArgs args)
    {
        if (_owner != null) _owner.PropertyChanged -= FollowCollapse;
        _owner = null;
        if (_originalPlacement is { } placement) _popup?.SetCurrentValue(Popup.PlacementProperty, placement);
        _originalPlacement = null;
        _motion?.Cancel();
        _motion = null;
        SetValue(RevealProgressProperty, 1d);
        if (_face != null) _face.Clip = null;
        if (_backdrop != null) _backdrop.Background = null;
        _snapshot?.Dispose();
        _snapshot = null;
    }
}
