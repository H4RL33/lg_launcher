using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace LGLauncher.Components;

public sealed class FrostedSubmenuItem : MenuItem
{
    private Popup? _popup;
    private Border? _face;
    private Border? _backdrop;
    private RenderTargetBitmap? _snapshot;

    protected override Type StyleKeyOverride => typeof(MenuItem);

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
        _face.Child = new Panel { Children = { _backdrop, contents } };
        _face.ClipToBounds = true;
        _popup.Opened += OpenBackdrop;
        _popup.Closed += CloseBackdrop;
    }

    private void OpenBackdrop(object? sender, EventArgs args)
    {
        if (_face == null || _backdrop == null) return;
        var top = TopLevel.GetTopLevel(this);
        while (top is PopupRoot popup) top = popup.ParentTopLevel;
        if (top is not Window window) return;

        _face.Background = window.FindResource("LG.Surface") as IBrush;
        _face.BorderBrush = window.FindResource("LG.Line") as IBrush;
        _face.BorderThickness = new Thickness(1);
        _face.CornerRadius = (CornerRadius)window.FindResource("LG.ControlRadius")!;
        _face.Padding = (Thickness)window.FindResource("LG.ChoicePopupPadding")!;
        _face.UpdateLayout();
        if (!window.Classes.Contains("lg-opaque") && !window.Classes.Contains("lg-opaque-context-menus") &&
            window.Content is Control content)
            _snapshot = FrostedContextMenu.CaptureBackdrop(content, _backdrop);
    }

    private void CloseBackdrop(object? sender, EventArgs args)
    {
        if (_backdrop != null) _backdrop.Background = null;
        _snapshot?.Dispose();
        _snapshot = null;
    }
}
