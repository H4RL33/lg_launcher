using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace LGLauncher.Components;

public enum StatusTone
{
    Neutral,
    Active,
    Warning
}

public sealed class StatusIndicator : TemplatedControl
{
    public static readonly StyledProperty<string> LabelProperty =
        AvaloniaProperty.Register<StatusIndicator, string>(nameof(Label), "");
    public static readonly StyledProperty<StatusTone> ToneProperty =
        AvaloniaProperty.Register<StatusIndicator, StatusTone>(nameof(Tone));

    public string Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public StatusTone Tone { get => GetValue(ToneProperty); set => SetValue(ToneProperty, value); }
}

public sealed class LibraryRow : TemplatedControl
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<LibraryRow, string>(nameof(Title), "");
    public static readonly StyledProperty<IImage?> IconProperty =
        AvaloniaProperty.Register<LibraryRow, IImage?>(nameof(Icon));
    public static readonly StyledProperty<Geometry?> IconSymbolProperty =
        AvaloniaProperty.Register<LibraryRow, Geometry?>(nameof(IconSymbol));

    public static IValueConverter IconCornerRadius { get; } = new FuncValueConverter<Rect, CornerRadius>(
        bounds => new CornerRadius(Math.Min(bounds.Width, bounds.Height) * 0.2));

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public IImage? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public Geometry? IconSymbol { get => GetValue(IconSymbolProperty); set => SetValue(IconSymbolProperty, value); }
}

public sealed class GameCard : TemplatedControl
{
    public const double PlaytimeCaptionHeight = 13;
    public static Thickness PortraitInset { get; } = new(1);

    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<GameCard, string>(nameof(Title), "");
    public static readonly StyledProperty<string> PlaytimeProperty =
        AvaloniaProperty.Register<GameCard, string>(nameof(Playtime), "");
    public static readonly StyledProperty<bool> ShowPlaytimeProperty =
        AvaloniaProperty.Register<GameCard, bool>(nameof(ShowPlaytime), true);
    public static readonly StyledProperty<bool> IsModdedProperty =
        AvaloniaProperty.Register<GameCard, bool>(nameof(IsModded));
    public static readonly StyledProperty<bool> IsArchivedProperty =
        AvaloniaProperty.Register<GameCard, bool>(nameof(IsArchived));
    public static readonly StyledProperty<IImage?> ArtworkProperty =
        AvaloniaProperty.Register<GameCard, IImage?>(nameof(Artwork));
    public static readonly StyledProperty<IImage?> MonochromeArtworkProperty =
        AvaloniaProperty.Register<GameCard, IImage?>(nameof(MonochromeArtwork));
    public static readonly StyledProperty<IImage?> DisplayedArtworkProperty =
        AvaloniaProperty.Register<GameCard, IImage?>(nameof(DisplayedArtwork));
    public static readonly StyledProperty<double?> DownloadProgressProperty =
        AvaloniaProperty.Register<GameCard, double?>(nameof(DownloadProgress));
    public static readonly StyledProperty<IBrush?> DownloadProgressBrushProperty =
        AvaloniaProperty.Register<GameCard, IBrush?>(nameof(DownloadProgressBrush));
    public static readonly StyledProperty<Stretch> ArtworkStretchProperty =
        AvaloniaProperty.Register<GameCard, Stretch>(nameof(ArtworkStretch), Stretch.UniformToFill);
    public static readonly StyledProperty<double> ArtworkHeightProperty =
        AvaloniaProperty.Register<GameCard, double>(nameof(ArtworkHeight), 267);
    public static readonly StyledProperty<IBrush?> ArtworkBackgroundProperty =
        AvaloniaProperty.Register<GameCard, IBrush?>(nameof(ArtworkBackground));
    public static readonly StyledProperty<ICommand?> OpenCommandProperty =
        AvaloniaProperty.Register<GameCard, ICommand?>(nameof(OpenCommand));

    public GameCard()
    {
        SizeChanged += (_, args) =>
        {
            if (args.WidthChanged) SizeArtworkForWidth(args.NewSize.Width);
        };
    }

    public void SizeArtworkForWidth(double width)
    {
        if (!double.IsFinite(width) || width <= 2) return;
        ArtworkHeight = ArtworkHeightForWidth(width);
        PseudoClasses.Set(":compact", width < 64);
    }

    public static double PortraitHeight(double width) => ArtworkHeightForWidth(width) + PortraitInset.Top + PortraitInset.Bottom;

    private static double ArtworkHeightForWidth(double width) => Math.Max(0, (width - PortraitInset.Left - PortraitInset.Right) * 1.5);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        // Fluent's horizontal style has a 200-DIP minimum. The bar must fit narrower portraits.
        if (e.NameScope.Find<ProgressBar>("DownloadProgressBar") is { } progress)
            progress.MinWidth = 0;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DisplayedArtworkProperty)
            PseudoClasses.Set(":has-artwork", DisplayedArtwork != null);
        if (change.Property == DownloadProgressProperty)
            PseudoClasses.Set(":downloading", DownloadProgress.HasValue);
        if (change.Property != ArtworkProperty && change.Property != MonochromeArtworkProperty &&
            change.Property != DownloadProgressProperty) return;

        DisplayedArtwork = DownloadProgress is { } progress && Artwork is { } colour && MonochromeArtwork is { } monochrome
            ? new ArtworkColourReveal(colour, monochrome, progress)
            : Artwork;
    }

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Playtime { get => GetValue(PlaytimeProperty); set => SetValue(PlaytimeProperty, value); }
    public bool ShowPlaytime { get => GetValue(ShowPlaytimeProperty); set => SetValue(ShowPlaytimeProperty, value); }
    public bool IsModded { get => GetValue(IsModdedProperty); set => SetValue(IsModdedProperty, value); }
    public bool IsArchived { get => GetValue(IsArchivedProperty); set => SetValue(IsArchivedProperty, value); }
    public IImage? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    public IImage? MonochromeArtwork { get => GetValue(MonochromeArtworkProperty); set => SetValue(MonochromeArtworkProperty, value); }
    public IImage? DisplayedArtwork { get => GetValue(DisplayedArtworkProperty); private set => SetValue(DisplayedArtworkProperty, value); }
    public double? DownloadProgress { get => GetValue(DownloadProgressProperty); set => SetValue(DownloadProgressProperty, value); }
    public IBrush? DownloadProgressBrush { get => GetValue(DownloadProgressBrushProperty); set => SetValue(DownloadProgressBrushProperty, value); }
    public Stretch ArtworkStretch { get => GetValue(ArtworkStretchProperty); set => SetValue(ArtworkStretchProperty, value); }
    public double ArtworkHeight { get => GetValue(ArtworkHeightProperty); private set => SetValue(ArtworkHeightProperty, value); }
    public IBrush? ArtworkBackground { get => GetValue(ArtworkBackgroundProperty); set => SetValue(ArtworkBackgroundProperty, value); }
    public ICommand? OpenCommand { get => GetValue(OpenCommandProperty); set => SetValue(OpenCommandProperty, value); }
}

public sealed class ArtworkColourReveal(IImage colour, IImage monochrome, double progress) : IImage
{
    public Size Size => colour.Size;

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
    {
        if (progress <= 0)
        {
            monochrome.Draw(context, sourceRect, destRect);
            return;
        }
        if (progress >= 100)
        {
            colour.Draw(context, sourceRect, destRect);
            return;
        }

        var revealed = destRect.Width * progress / 100;
        var left = destRect.WithWidth(revealed);
        var right = new Rect(destRect.X + revealed, destRect.Y, destRect.Width - revealed, destRect.Height);
        using (context.PushClip(left)) colour.Draw(context, sourceRect, destRect);
        using (context.PushClip(right)) monochrome.Draw(context, sourceRect, destRect);
    }
}

public sealed class LandscapeGameCard : Button
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<LandscapeGameCard, string>(nameof(Title), "");
    public static readonly StyledProperty<IImage?> ArtworkProperty =
        AvaloniaProperty.Register<LandscapeGameCard, IImage?>(nameof(Artwork));
    public static readonly StyledProperty<bool> IsArchivedProperty =
        AvaloniaProperty.Register<LandscapeGameCard, bool>(nameof(IsArchived));
    public static readonly StyledProperty<IImage?> LogoProperty =
        AvaloniaProperty.Register<LandscapeGameCard, IImage?>(nameof(Logo));
    public static readonly StyledProperty<int> LogoVerticalPositionProperty =
        AvaloniaProperty.Register<LandscapeGameCard, int>(nameof(LogoVerticalPosition), 50);

    private Grid? _logoLayout;

    protected override Type StyleKeyOverride => typeof(LandscapeGameCard);

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public IImage? Artwork { get => GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
    public bool IsArchived { get => GetValue(IsArchivedProperty); set => SetValue(IsArchivedProperty, value); }
    public IImage? Logo { get => GetValue(LogoProperty); set => SetValue(LogoProperty, value); }
    public int LogoVerticalPosition { get => GetValue(LogoVerticalPositionProperty); set => SetValue(LogoVerticalPositionProperty, value); }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _logoLayout = e.NameScope.Find<Grid>("LandscapeLogoLayout");
        UpdateLogoPosition();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == LogoProperty) PseudoClasses.Set(":has-logo", Logo != null);
        if (change.Property == LogoVerticalPositionProperty) UpdateLogoPosition();
        if (change.Property == WidthProperty && double.IsFinite(Width)) Height = Width * 9 / 16;
    }

    private void UpdateLogoPosition()
    {
        if (_logoLayout == null) return;
        var position = Math.Clamp(LogoVerticalPosition, 0, 100);
        _logoLayout.RowDefinitions[0].Height = new GridLength(position, GridUnitType.Star);
        _logoLayout.RowDefinitions[2].Height = new GridLength(100 - position, GridUnitType.Star);
    }
}

public sealed class CollectionCard : Button
{
    public static readonly StyledProperty<string> TitleProperty =
        AvaloniaProperty.Register<CollectionCard, string>(nameof(Title), "");
    public static readonly StyledProperty<string> GameCountProperty =
        AvaloniaProperty.Register<CollectionCard, string>(nameof(GameCount), "");
    public static readonly StyledProperty<bool> IsDynamicProperty =
        AvaloniaProperty.Register<CollectionCard, bool>(nameof(IsDynamic));

    protected override Type StyleKeyOverride => typeof(CollectionCard);

    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string GameCount { get => GetValue(GameCountProperty); set => SetValue(GameCountProperty, value); }
    public bool IsDynamic { get => GetValue(IsDynamicProperty); set => SetValue(IsDynamicProperty, value); }
}

public sealed class ArtworkToolbar : TemplatedControl
{
    public static readonly StyledProperty<string> ZoomLabelProperty =
        AvaloniaProperty.Register<ArtworkToolbar, string>(nameof(ZoomLabel), "100%");
    public static readonly StyledProperty<ICommand?> CancelCommandProperty =
        AvaloniaProperty.Register<ArtworkToolbar, ICommand?>(nameof(CancelCommand));
    public static readonly StyledProperty<ICommand?> SaveCommandProperty =
        AvaloniaProperty.Register<ArtworkToolbar, ICommand?>(nameof(SaveCommand));

    public string ZoomLabel { get => GetValue(ZoomLabelProperty); set => SetValue(ZoomLabelProperty, value); }
    public ICommand? CancelCommand { get => GetValue(CancelCommandProperty); set => SetValue(CancelCommandProperty, value); }
    public ICommand? SaveCommand { get => GetValue(SaveCommandProperty); set => SetValue(SaveCommandProperty, value); }
}
