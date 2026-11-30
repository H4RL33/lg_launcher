using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace LGLauncher.Components;

public sealed class SocialAvatarView : Border
{
    private readonly Image _image;
    private readonly SymbolIcon _placeholder;

    public SocialAvatarView(double size)
    {
        Width = Height = size;
        Classes.Add("social-avatar");
        _placeholder = new SymbolIcon
        {
            Data = LucideIconCatalog.Find("user-round")?.Geometry,
            Width = size * .58,
            Height = size * .58,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _image = new Image
        {
            Stretch = Stretch.UniformToFill,
            IsVisible = false
        };
        Child = new Grid { Children = { _placeholder, _image } };
        UpdateClip();
    }

    protected override Type StyleKeyOverride => typeof(Border);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CornerRadiusProperty && _image != null) UpdateClip();
    }

    private void UpdateClip()
    {
        var radius = Math.Min(CornerRadius.TopLeft, Width / 2);
        _image.Clip = new RectangleGeometry(new Rect(0, 0, Width, Height), radius, radius);
    }

    public void Show(IImage? avatar)
    {
        _image.Source = avatar;
        _image.IsVisible = avatar != null;
        _placeholder.IsVisible = avatar == null;
    }
}
