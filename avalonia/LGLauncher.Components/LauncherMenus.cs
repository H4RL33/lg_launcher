using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Input;
using Avalonia.Media;

namespace LGLauncher.Components;

public static class LauncherMenus
{
    public static ContextMenu Create(PlacementMode placement = PlacementMode.Pointer) =>
        new FrostedContextMenu { Placement = placement, Classes = { "lg-menu" } };

    public static ContextMenu CreateChoice(Window window)
    {
        var menu = Create(PlacementMode.Custom);
        menu.CustomPopupPlacementCallback = placement =>
        {
            const int gap = 4;
            var anchor = placement.AnchorRectangle;
            var right = anchor.Left + placement.PopupSize.Width > window.ClientSize.Width;
            var below = window.ClientSize.Height - anchor.Bottom;
            var above = placement.PopupSize.Height + gap > below && anchor.Top > below;
            placement.Anchor = above
                ? (right ? PopupAnchor.TopRight : PopupAnchor.TopLeft)
                : (right ? PopupAnchor.BottomRight : PopupAnchor.BottomLeft);
            placement.Gravity = above
                ? (right ? PopupGravity.TopLeft : PopupGravity.TopRight)
                : (right ? PopupGravity.BottomLeft : PopupGravity.BottomRight);
            placement.Offset = new Point(0, above ? -gap : gap);
        };
        return menu;
    }

    public static MenuItem AddAction(this ContextMenu menu, string label, Action action, string? iconKey = null, bool destructive = false) =>
        menu.Items.AddAction(label, action, iconKey, destructive);

    public static MenuItem AddAction(this ItemCollection items, string label, Action action, string? iconKey = null, bool destructive = false)
    {
        var item = new MenuItem { Header = label, Classes = { "lg-menu-item" } };
        if (iconKey != null && Application.Current?.FindResource(iconKey) is Geometry geometry)
            item.Icon = new SymbolIcon { Data = geometry, Width = 16, Height = 16 };
        if (destructive) item.Classes.Add("destructive");
        item.Click += (_, _) => action();
        items.Add(item);
        return item;
    }

    public static void AddSeparator(this ContextMenu menu) => menu.Items.AddSeparator();

    public static void AddSeparator(this ItemCollection items) =>
        items.Add(new Separator { Classes = { "lg-menu-separator" } });

    public static void UseTextEditingMenu(this TextBox field)
    {
        var menu = Create();
        AddEdit("Cut", field.Cut, "LG.Icon.Cut", TextBox.CutGesture, TextBox.CanCutProperty);
        AddEdit("Copy", field.Copy, "LG.Icon.Copy", TextBox.CopyGesture, TextBox.CanCopyProperty);
        AddEdit("Paste", field.Paste, "LG.Icon.Paste", TextBox.PasteGesture, TextBox.CanPasteProperty);
        field.ContextFlyout = null;
        field.ContextMenu = menu;

        void AddEdit(string label, Action command, string icon, KeyGesture? gesture, AvaloniaProperty<bool> enabled)
        {
            var item = menu.AddAction(label, command, icon);
            item.InputGesture = gesture;
            item.Bind(InputElement.IsEnabledProperty, field.GetObservable(enabled));
        }
    }
}
