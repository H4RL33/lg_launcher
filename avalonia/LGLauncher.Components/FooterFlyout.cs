using System.Windows.Input;
using Avalonia;
using Avalonia.Controls.Primitives;

namespace LGLauncher.Components;

public sealed class FooterFlyout : HeaderedContentControl
{
    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<FooterFlyout, ICommand?>(nameof(CloseCommand));

    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
    }
}
