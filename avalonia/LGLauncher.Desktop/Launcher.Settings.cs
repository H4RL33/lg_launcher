using System.Diagnostics;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const string SupportUrl = "https://ko-fi.com/h4rl33";
    private const int DefaultTileColumns = 6;
    private const int MaximumTileColumns = 10;
    private const int DefaultTileMinimumWidth = 120;
    private const int DefaultCollectionTileColumns = MaximumTileColumns;
    private const int DefaultCollectionTileMinimumWidth = 162;
    private static readonly int[] TileColumnChoices = Enumerable.Range(1, MaximumTileColumns).ToArray();
    private static readonly int[] TileWidthChoices = [32, 48, 64, 80, 96, 112, DefaultTileMinimumWidth, 128, 144, 160, 192, 224, 256];
    private static readonly int[] CollectionTileWidthChoices = TileWidthChoices.Where(width => width >= 120)
        .Append(DefaultCollectionTileMinimumWidth).Order().ToArray();
    private const string UsageDisclosure =
        "Loosey Launcher is for legally obtained games. Do not use it to launch pirated copies. Loosey Launcher does not condone video game piracy.";
    private const int MinimumInterfaceScale = 75;
    private const int MaximumInterfaceScale = 200;
    private const int DefaultWidgetRadius = 4;
    private const int ThemeWidgetRadii = -1;
    private static readonly int[] FontSizes = [11, 12, 13, 14, 15, 16, 17, 18];
    private static readonly int[] InterfaceScales = [MinimumInterfaceScale, 100, 125, 150, 175, MaximumInterfaceScale];
    private sealed record Colourway(string Family, string? Variant, string Canvas, string Sidebar, string Surface, string Raised,
        string Line, string Text, string Muted, string Selection, string Folder)
    {
        // Preserve the original profile names for the first variants shipped with the launcher.
        internal string Name => (Family, Variant) switch
        {
            (_, null) or ("Adwaita", "Dark") or ("Everforest", "Dark Medium") or ("Tokyo Night", "Night") => Family,
            _ => $"{Family} {Variant}"
        };
        internal bool Fluent => Family == "Fluent / Mica";
        internal bool Light => Color.Parse(Canvas).R > 128;
    }

    private static readonly Colourway[] Colourways =
    [
        new("Classic", null, "#0E111C", "#121624", "#191D2E", "#252A40", "#323950", "#F1F2FC", "#A9AEC7", "#3C365D", "#F0BC79"),
        new("Adwaita", "Dark", "#222226", "#2E2E32", "#343438", "#39393D", "#4C4C51", "#FFFFFF", "#C0C0C6", "#45454A", "#F8E45C"),
        new("Adwaita", "Light", "#FAFAFB", "#EDEDF0", "#FFFFFF", "#F6F5F4", "#C8C8CD", "#202024", "#56565E", "#D1E4FB", "#915B00"),
        new("Catppuccin", "Mocha", "#1E1E2E", "#181825", "#242438", "#313244", "#45475A", "#CDD6F4", "#BAC2DE", "#45475A", "#F9E2AF"),
        new("Catppuccin", "Macchiato", "#24273A", "#1E2030", "#2B2F44", "#363A4F", "#494D64", "#CAD3F5", "#B8C0E0", "#494D64", "#EED49F"),
        new("Catppuccin", "Frappé", "#303446", "#292C3C", "#383C50", "#414559", "#51576D", "#C6D0F5", "#B5BFE2", "#51576D", "#E5C890"),
        new("Catppuccin", "Latte", "#EFF1F5", "#E6E9EF", "#F7F8FB", "#DCE0E8", "#BCC0CC", "#4C4F69", "#5C5F77", "#CCD0DA", "#945600"),
        new("Dracula", null, "#282A36", "#21222C", "#303341", "#383A4B", "#54576B", "#F8F8F2", "#C7CAE0", "#44475A", "#F1FA8C"),
        new("Everforest", "Dark Medium", "#2D353B", "#232A2E", "#343F44", "#3D484D", "#4F585E", "#D3C6AA", "#B7BDA8", "#4F585E", "#DBBC7F"),
        new("Everforest", "Dark Hard", "#272E33", "#1E2326", "#2E383C", "#374145", "#495156", "#D3C6AA", "#B7BDA8", "#414B50", "#DBBC7F"),
        new("Everforest", "Dark Soft", "#333C43", "#293136", "#3A464C", "#434F55", "#56635F", "#D3C6AA", "#BEC3AC", "#475258", "#DBBC7F"),
        new("Everforest", "Light Medium", "#FDF6E3", "#EFEBD4", "#F4F0D9", "#EFEBD4", "#D3CEB7", "#48584E", "#58685C", "#DDE5C7", "#855E12"),
        new("Everforest", "Light Hard", "#FFFBEF", "#F2EFDF", "#F8F5E4", "#F2EFDF", "#D6D1BE", "#46574C", "#58685C", "#E3EBD2", "#855E12"),
        new("Everforest", "Light Soft", "#F3EAD3", "#E5DFC5", "#EAE4CA", "#E5DFC5", "#C5BDA4", "#394B40", "#4A594C", "#D4DFC1", "#795613"),
        new("Fluent / Mica", "Dark", "#202020", "#202020", "#2D2D2D", "#383838", "#414141", "#FFFFFF", "#CECECE", "#393939", "#FFCB57"),
        new("Fluent / Mica", "Light", "#F3F3F3", "#F3F3F3", "#FBFBFB", "#FFFFFF", "#E2E2E2", "#1A1A1A", "#606060", "#E5E5E5", "#996100"),
        new("Gruvbox", "Dark Medium", "#282828", "#1D2021", "#32302F", "#3C3836", "#504945", "#EBDBB2", "#D5C4A1", "#504945", "#FABD2F"),
        new("Gruvbox", "Dark Hard", "#1D2021", "#161819", "#282828", "#32302F", "#504945", "#EBDBB2", "#D5C4A1", "#3C3836", "#FABD2F"),
        new("Gruvbox", "Dark Soft", "#32302F", "#282828", "#3C3836", "#45403D", "#665C54", "#EBDBB2", "#D5C4A1", "#504945", "#FABD2F"),
        new("Gruvbox", "Light Medium", "#FBF1C7", "#EBDDB2", "#F2E5BC", "#EBDBB2", "#BDAE93", "#3C3836", "#504945", "#D5C4A1", "#8F5100"),
        new("Gruvbox", "Light Hard", "#F9F5D7", "#F2E5BC", "#FBF1C7", "#EBDBB2", "#BDAE93", "#3C3836", "#504945", "#E0D3AC", "#8F5100"),
        new("Gruvbox", "Light Soft", "#F2E5BC", "#D5C4A1", "#EBDBB2", "#E2D1A9", "#BDAE93", "#282828", "#504945", "#D5C4A1", "#784600"),
        new("Kanagawa", "Wave", "#1F1F28", "#16161D", "#2A2A37", "#363646", "#54546D", "#DCD7BA", "#C8C093", "#2D4F67", "#E6C384"),
        new("Kanagawa", "Dragon", "#181616", "#12120F", "#212121", "#282727", "#393836", "#C5C9C5", "#B0B4A7", "#393F43", "#C4B28A"),
        new("Kanagawa", "Lotus", "#F2ECBC", "#E5DDB0", "#EAE4AD", "#DCD5AC", "#B5A981", "#43436C", "#545464", "#D5CEA3", "#805700"),
        new("Nord", null, "#2E3440", "#272C36", "#363D4B", "#3B4252", "#4C566A", "#ECEFF4", "#D8DEE9", "#434C5E", "#EBCB8B"),
        new("One", "Dark", "#282C34", "#21252B", "#313640", "#3A3F4B", "#4B5263", "#D7DAE0", "#ABB2BF", "#404859", "#E5C07B"),
        new("One", "Light", "#FAFAFA", "#F0F0F0", "#FFFFFF", "#EAEAEB", "#C8C8CA", "#383A42", "#5B5E67", "#DADEEA", "#865800"),
        new("Rosé Pine", "Main", "#191724", "#15131E", "#1F1D2E", "#26233A", "#403D52", "#E0DEF4", "#B6B2CF", "#403D52", "#F6C177"),
        new("Rosé Pine", "Moon", "#232136", "#1B1A2A", "#2A273F", "#393552", "#44415A", "#E0DEF4", "#B6B2CF", "#44415A", "#F6C177"),
        new("Rosé Pine", "Dawn", "#FAF4ED", "#F2E9E1", "#FFFAF3", "#F2E9E1", "#D6CDC9", "#504D67", "#625E76", "#DFDAE4", "#965911"),
        new("Solarized", "Dark", "#002B36", "#00212B", "#073642", "#0E4250", "#365764", "#C4D2D1", "#A4B7B9", "#164F5C", "#D6AC33"),
        new("Solarized", "Light", "#FDF6E3", "#EEE8D5", "#FFFBF0", "#EEE8D5", "#C8C4B6", "#344E57", "#50666D", "#D7E4DF", "#875F00"),
        new("Tokyo Night", "Night", "#1A1B26", "#16161E", "#222436", "#292E42", "#3B4261", "#C0CAF5", "#A9B1D6", "#394B70", "#E0AF68"),
        new("Tokyo Night", "Storm", "#24283B", "#1F2335", "#292E42", "#343B58", "#414868", "#C0CAF5", "#A9B1D6", "#394B70", "#E0AF68"),
        new("Tokyo Night", "Moon", "#222436", "#1E2030", "#292D42", "#2F334D", "#444A73", "#C8D3F5", "#A9B8E8", "#3B4261", "#FFC777"),
        new("Tokyo Night", "Day", "#E1E2E7", "#D0D5E3", "#ECEEF4", "#DADDEA", "#B4B9D0", "#343B58", "#4B5577", "#B8CAE9", "#795600")
    ];

    private static readonly Colourway DefaultColourway = Colourways.Single(palette => palette.Name == "Tokyo Night");
    private Colourway ActiveColourway => Colourways.FirstOrDefault(palette => palette.Name == _library.Preferences.Colourway) ?? DefaultColourway;
    private int EffectiveWidgetRadius => _library.Preferences.WidgetRadius ?? DefaultWidgetRadius;
    private event Action? PreferencesChanged;
    private bool TrackPlaytime => !_library.Preferences.DisablePlaytimeTracking;

    private int EffectiveFontSize => Math.Clamp(_library.Preferences.InterfaceFontSize is 0
        ? (int)Math.Round(_defaultFontSize) : _library.Preferences.InterfaceFontSize, 11, 18);
    private double EffectiveInterfaceScale => EffectiveInterfaceScalePercent / 100d;
    private Color BuiltInAccentColour => (Color)this.FindResource("LG.DefaultAccentColor")!;
    private Color? DefaultAccentColour =>
        ColourPicker.TryParseHex(_library.Preferences.DefaultAccentColour, out var colour) && colour != BuiltInAccentColour ? colour : null;

    private int EffectiveInterfaceScalePercent
    {
        get
        {
            var saved = _library.Preferences.InterfaceScalePercent;
            return saved == 0 ? 100 : Math.Clamp(saved, MinimumInterfaceScale, MaximumInterfaceScale);
        }
    }

    private Control BuildAppearance()
    {
        var prefs = _library.Preferences;
        bool SaveScale(int percent) => SavePreference(prefs.InterfaceScalePercent, percent, value => prefs.InterfaceScalePercent = value, ApplyInterfaceScale);
        var variants = new StackPanel();
        var accentPicker = BuildDefaultAccentPicker(out var refreshAccent);
        var families = Colourways.DistinctBy(palette => palette.Family).ToArray();
        var colourway = PalettePicker("Colourway", families, families.First(item => item.Family == ActiveColourway.Family),
            palette => palette.Family, palette =>
            {
                if (!SelectPalette(palette)) return false;
                RefreshVariants();
                return true;
            });
        RefreshVariants();

        bool SelectPalette(Colourway palette) =>
            SavePreference(prefs.Colourway, palette.Name, value => prefs.Colourway = value, () =>
            {
                ApplyColourway();
                refreshAccent();
            });

        void RefreshVariants()
        {
            variants.Children.Clear();
            var current = ActiveColourway;
            variants.IsVisible = current.Variant != null;
            if (!variants.IsVisible) return;
            var picker = PalettePicker("Colourway variant", Colourways.Where(item => item.Family == current.Family),
                current, item => item.Variant!, SelectPalette);
            variants.Children.Add(PreferenceRow("Variant", picker));
        }
        return new StackPanel
        {
            Spacing = 14,
            Children =
            {
                Section("Interface & Font", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceRow("Interface font", BuildFontPicker()),
                        PreferenceChoice("Base interface font size", FontSizes, EffectiveFontSize, "",
                            requested => SavePreference(prefs.InterfaceFontSize, requested, value => prefs.InterfaceFontSize = value, ApplyFont)),
                        PreferenceChoice("Base interface scale", InterfaceScales, EffectiveInterfaceScalePercent, "%",
                            SaveScale, EditInterfaceScale)
                    }
                }),
                Section("Theme", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceRow("Colourway", colourway),
                        variants,
                        PreferenceToggle("Translucency", "Use frosted glass in the launcher.",
                            !prefs.DisableTranslucency, value => prefs.DisableTranslucency = !value, ApplyTranslucency),
                        PreferenceToggle("Context menu translucency", "Use frosted glass behind context menus.",
                            !prefs.DisableContextMenuTranslucency, value => prefs.DisableContextMenuTranslucency = !value,
                            ApplyContextMenuTranslucency,
                            overrideReason: () => prefs.DisableTranslucency ? "Turn on Translucency to change this setting." : null,
                            effectiveValue: () => !prefs.DisableTranslucency && !prefs.DisableContextMenuTranslucency),
                        PreferenceRow("Default accent colour", accentPicker),
                        PreferenceToggle("Artwork accent colour", "Match the accent colour to the artwork on game details.",
                            !prefs.DisableArtworkAccent, value => prefs.DisableArtworkAccent = !value, ApplyArtworkAccent),
                        SettingsRow("Widget Customisation", "LG.Icon.Controls", Page.Widgets)
                    }
                }),
                Section("Motion", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceToggle("Reduce Motion", "Turn off launcher animations.", prefs.ReduceMotion,
                            value => prefs.ReduceMotion = value, ApplyMotionPreference),
                        PreferenceToggle("Interactive Artwork Shift", "Shift game artwork as the pointer moves across the window.",
                            !prefs.DisableArtworkShift, value => prefs.DisableArtworkShift = !value,
                            ApplyArtworkDepthPreference,
                            overrideReason: () => prefs.ReduceMotion ? "Overridden by Reduce Motion." : null),
                        PreferenceToggle("Depth Parallax",
                            "Downloads a 50 MB model for GPU depth on Game Details. Optimize fetched artwork in Storage can save disk space.",
                            prefs.EnableArtworkDepth, value => prefs.EnableArtworkDepth = value, ApplyArtworkDepthPreference,
                            overrideReason: ArtworkDepthOverride),
                        PreferenceToggle("Background Reconstruction",
                            "Fill gaps behind moving subjects. The first reconstruction takes longer and is saved for reuse.",
                            prefs.ReconstructArtworkBackground, value => prefs.ReconstructArtworkBackground = value,
                            ApplyArtworkDepthPreference, overrideReason: () => ArtworkDepthOverride() ??
                                (prefs.EnableArtworkDepth ? null : "Requires Depth Parallax."))
                    }
                })
            }
        };
    }

    private Control BuildWidgetSettings()
    {
        var prefs = _library.Preferences;
        var radius = BuildChoicePicker("Corner radius", new[] { ThemeWidgetRadii, 0, DefaultWidgetRadius, 8, 12, 16, 20 }, EffectiveWidgetRadius,
            value => value == ThemeWidgetRadii ? "Theme radii" : $"{value} px",
            value => SavePreference(prefs.WidgetRadius, value,
                radius => prefs.WidgetRadius = radius, ApplyWidgetTheme));
        var shadows = BuildChoicePicker("Shadow strength", new[] { 0, 25, 50, 75, 100 }, prefs.WidgetShadowStrength ?? 100,
            value => value == 0 ? "Off" : $"{value}%",
            value => SavePreference(prefs.WidgetShadowStrength, value == 100 ? (int?)null : value,
                strength => prefs.WidgetShadowStrength = strength, ApplyWidgetTheme));
        foreach (var picker in new[] { radius, shadows })
        {
            picker.HorizontalAlignment = HorizontalAlignment.Right;
            picker.MinWidth = 100;
        }
        return Section("Shape and shadows", new StackPanel
        {
            Spacing = 9,
            Children = { PreferenceRow("Corner radius", radius), PreferenceRow("Shadow strength", shadows) }
        });
    }

    private void ApplyWidgetTheme()
    {
        var prefs = _library.Preferences;
        var radius = EffectiveWidgetRadius;
        foreach (var key in new[] { "LG.ControlRadius", "LG.PanelRadius", "LG.ArtworkInsetRadius" })
        {
            if (radius == ThemeWidgetRadii) Resources.Remove(key);
            else if (prefs.WidgetRadius == null && ActiveColourway.Fluent && key == "LG.PanelRadius")
                Resources[key] = new CornerRadius(8);
            else Resources[key] = new CornerRadius(Math.Clamp(radius, 0, 20));
        }

        var strength = Math.Clamp(prefs.WidgetShadowStrength ?? 100, 0, 100);
        SetShadow("LG.SmallShadow", "0 2 8", 0x55);
        SetShadow("LG.PopupShadow", "0 7 20", 0x55);
        SetShadow("LG.ModalShadow", "0 14 48", 0x90);

        void SetShadow(string key, string geometry, int opacity)
        {
            Resources[key] = strength == 0 ? default(BoxShadows)
                : BoxShadows.Parse($"{geometry} #{opacity * strength / 100:X2}000000");
        }
    }

    private Button PalettePicker(string title, IEnumerable<Colourway> choices, Colourway current,
        Func<Colourway, string> format, Func<Colourway, bool> select)
    {
        var picker = BuildChoicePicker(title, choices, current, format, select);
        picker.HorizontalAlignment = HorizontalAlignment.Right;
        picker.MinWidth = 158;
        foreach (var item in picker.ContextMenu!.Items.OfType<MenuItem>())
        {
            if (item.Tag is not Colourway palette) continue;
            item.HeaderTemplate = new FuncDataTemplate<string>((name, _) =>
            {
                var canvas = Color.Parse(palette.Canvas);
                var selection = Color.Parse(palette.Selection);
                var text = Color.Parse(palette.Text);
                var swatch = ColourPicker.Swatch(canvas);
                swatch.Width = swatch.Height = 22;
                swatch.ClipToBounds = true;
                swatch.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ControlRadius"));
                var alternate = new Border { Background = new SolidColorBrush(selection) };
                var foreground = new Border { Background = new SolidColorBrush(text) };
                Grid.SetColumn(alternate, 1);
                Grid.SetColumn(foreground, 1);
                Grid.SetRow(foreground, 1);
                swatch.Child = new Grid
                {
                    ColumnDefinitions = ColumnDefinitions.Parse("*,*"), RowDefinitions = RowDefinitions.Parse("*,*"),
                    Children = { alternate, foreground }
                };
                return new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 9,
                    Children = { swatch, new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center } }
                };
            });
        }
        return picker;
    }

    private void ApplyColourway()
    {
        var palette = ActiveColourway;
        var classic = palette == Colourways[0];
        var canvas = Color.Parse(palette.Canvas);
        var sidebar = Color.Parse(palette.Sidebar);
        var surface = Color.Parse(palette.Surface);
        var raised = Color.Parse(palette.Raised);
        var text = Color.Parse(palette.Text);
        RequestedThemeVariant = palette.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        Classes.Set("fluent", palette.Fluent);
        if (palette.Fluent) Resources["LG.DefaultAccentColor"] = Color.Parse(palette.Light ? "#005FB8" : "#60CDFF");
        else Resources.Remove("LG.DefaultAccentColor");
        SetColour("LG.Canvas", canvas);
        SetColour("LG.FieldHover", palette.Fluent ? surface : ArtworkAccent.Mix(canvas, Colors.Black, palette.Light ? .06 : .35));
        SetColour("LG.Sidebar", sidebar);
        SetColour("LG.Surface", surface);
        SetColour("LG.SurfaceRaised", raised);
        SetColour("LG.Line", Color.Parse(palette.Line));
        SetColour("LG.Text", text);
        SetColour("LG.Muted", Color.Parse(palette.Muted));
        SetColour("LG.FolderIcon", Color.Parse(palette.Folder));
        SetColour("LG.ArtworkGlass", WithAlpha(sidebar, 0xB3));
        SetColour("LG.ArtworkGlassLine", WithAlpha(text, 0x38));
        foreach (var (key, colour) in new[] { ("LG.Error", "#A31D39"), ("LG.Warning", "#845100"),
            ("LG.Success", "#126047"), ("LG.Modified", "#165895"), ("LG.WarningFill", "#FFF1CE"),
            ("LG.DestructiveFill", "#FFDCE1") })
        {
            if (palette.Light) SetColour(key, Color.Parse(colour));
            else Resources.Remove(key);
        }
        if (classic)
        {
            foreach (var key in new[] { "LG.MainBackground", "LG.DetailShade", "LG.ArtworkFallback" }) Resources.Remove(key);
        }
        else
        {
            Resources["LG.DetailShade"] = new LinearGradientBrush
            {
                StartPoint = RelativePoint.Parse("0%,0%"),
                EndPoint = RelativePoint.Parse("0%,100%"),
                GradientStops = { new(WithAlpha(canvas, 3), 0), new(WithAlpha(canvas, 0x4D), .30),
                    new(WithAlpha(canvas, 0xC0), .68), new(canvas, 1) }
            };
            Resources["LG.ArtworkFallback"] = new SolidColorBrush(raised);
        }
        ApplyWindowMaterial();
        ApplyWidgetTheme();
        _targetAccent = null;
        ApplyArtworkAccent();

        void SetColour(string key, Color colour)
        {
            if (classic) Resources.Remove(key);
            else Resources[key] = new SolidColorBrush(colour);
        }

        static Color WithAlpha(Color colour, byte alpha) => Color.FromArgb(alpha, colour.R, colour.G, colour.B);
    }

    private Control BuildLibrarySettings()
    {
        var prefs = _library.Preferences;
        var clearPlaytime = ModDeleteButton("Clear playtime data", () => _ = ClearPlaytime());
        clearPlaytime.HorizontalAlignment = HorizontalAlignment.Right;
        var dateFormat = BuildChoicePicker("Date format", new[] { false, true }, prefs.FriendlyLaunchDates,
            friendly => friendly ? "Friendly" : "Numeric",
            friendly => SavePreference(prefs.FriendlyLaunchDates, friendly, value => prefs.FriendlyLaunchDates = value, null));
        dateFormat.MinWidth = 112;
        dateFormat.HorizontalAlignment = HorizontalAlignment.Right;
        const string recentlyPlayedTitle = "Recently played window";
        var recentlyPlayed = BuildChoicePicker(recentlyPlayedTitle, LauncherPreferences.RecentlyPlayedChoices, prefs.RecentlyPlayedWindow,
            period => period switch
            {
                (7, _) => "7 days",
                (14, _) => "2 weeks",
                (_, 1) => "1 month",
                (_, 12) => "1 year",
                _ => $"{period.Months} months"
            },
            period => SavePreference(prefs.RecentlyPlayedWindow, period, value => prefs.RecentlyPlayedWindow = value, null));
        recentlyPlayed.MinWidth = 112;
        recentlyPlayed.HorizontalAlignment = HorizontalAlignment.Right;
        var blurStrength = BuildChoicePicker("Download blur strength", LauncherPreferences.DownloadBlurStrengthChoices,
            prefs.EffectiveDownloadBlurStrength, value => $"{value}%",
            value => SavePreference(prefs.DownloadArtworkBlurStrength,
                value == LauncherPreferences.DefaultDownloadBlurStrength ? null : (int?)value,
                strength => prefs.DownloadArtworkBlurStrength = strength, ResetDownloadPortraits));
        blurStrength.Width = 100;
        blurStrength.HorizontalAlignment = HorizontalAlignment.Right;
        var blurStrengthRow = PreferenceRow("Download blur strength", blurStrength);
        BindPreferenceAvailability(blurStrengthRow, blurStrengthRow,
            () => prefs.DisableDownloadArtworkBlur ? "Turn on Blur unfinished downloads to adjust the strength." : null);
        return new StackPanel
        {
            Spacing = 14,
            Children =
            {
                Section("General", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceToggle("Track playtime", "Record how long games run and show their playtime.",
                            TrackPlaytime, value => prefs.DisablePlaytimeTracking = !value, ApplyPlaytimeTracking),
                        PreferenceRow("Clear playtime data", clearPlaytime)
                    }
                }),
                Section("Game Details", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceToggle("Use Game Logos", "Show custom or Steam logos on game details and Recently played.",
                            prefs.UseGameLogos, value => prefs.UseGameLogos = value),
                        PreferenceToggle("Show Store Tags", "Show tags below genres on game details.",
                            prefs.ShowStoreTags, value => prefs.ShowStoreTags = value),
                        PreferenceRow("Date format", dateFormat)
                    }
                }),
                Section("Game Tiles", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceToggle("Show mod indicator", "Show a wrench over modded game artwork.",
                            !prefs.HideTileModIndicator, value => prefs.HideTileModIndicator = !value),
                        PreferenceToggle("Show archive indicator", "Show an archive box over archived game artwork.",
                            !prefs.HideTileArchiveIndicator, value => prefs.HideTileArchiveIndicator = !value),
                        PreferenceToggle("Show playtime caption", "Show tracked time below game artwork.",
                            !prefs.HideTilePlaytime, value => prefs.HideTilePlaytime = !value,
                            overrideReason: () => TrackPlaytime ? null : "Turn on Track playtime to show captions."),
                        PreferenceToggle("Blur unfinished downloads", "Soften the grayscale part of a downloading game cover.",
                            !prefs.DisableDownloadArtworkBlur, value => prefs.DisableDownloadArtworkBlur = !value, ResetDownloadPortraits),
                        blurStrengthRow,
                        PreferenceChoice("Columns", TileColumnChoices, GameTileColumns, "",
                            value => SavePreference(prefs.TileColumns, value == DefaultTileColumns ? (int?)null : value,
                                count => prefs.TileColumns = count, null)),
                        PreferenceChoice("Minimum width", TileWidthChoices, GameTileMinimumWidth, " px",
                            value => SavePreference(prefs.TileMinimumWidth, value == DefaultTileMinimumWidth ? (int?)null : value,
                                width => prefs.TileMinimumWidth = width, null))
                    }
                }),
                Section("Collection Tiles", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceChoice("Columns", TileColumnChoices, CollectionTileColumns, "",
                            value => SavePreference(prefs.CollectionTileColumns, value == DefaultCollectionTileColumns ? (int?)null : value,
                                count => prefs.CollectionTileColumns = count, null), pickerName: "Collection tile columns"),
                        PreferenceChoice("Minimum width", CollectionTileWidthChoices, CollectionTileMinimumWidth, " px",
                            value => SavePreference(prefs.CollectionTileMinimumWidth, value == DefaultCollectionTileMinimumWidth ? (int?)null : value,
                                width => prefs.CollectionTileMinimumWidth = width, null), pickerName: "Collection tile minimum width")
                    }
                }),
                BuildAudioSettings(),
                Section("Home", new StackPanel
                {
                    Spacing = 9,
                    Children =
                    {
                        PreferenceRow(recentlyPlayedTitle, recentlyPlayed, "Set how far back Home looks for played games."),
                        PreferenceToggle("Display most-recent RSS articles on Home",
                            "Show a row of recent articles from enabled feeds.", prefs.ShowRecentRss, value => prefs.ShowRecentRss = value)
                    }
                })
            }
        };
    }

    private int GameTileColumns => Math.Clamp(_library.Preferences.TileColumns ?? DefaultTileColumns, 1, MaximumTileColumns);
    private int GameTileMinimumWidth =>
        _library.Preferences.TileMinimumWidth is { } width && TileWidthChoices.Contains(width) ? width : DefaultTileMinimumWidth;

    private int CollectionTileColumns => Math.Clamp(_library.Preferences.CollectionTileColumns ?? DefaultCollectionTileColumns, 1, MaximumTileColumns);
    private int CollectionTileMinimumWidth =>
        _library.Preferences.CollectionTileMinimumWidth is { } width && CollectionTileWidthChoices.Contains(width)
            ? width : DefaultCollectionTileMinimumWidth;

    private int FittingGameTileColumns(double width) => FittingTileColumns(width, GameTileColumnSpacing, GameTileMinimumWidth, GameTileColumns);

    private static int FittingTileColumns(double width, double spacing, int minimumWidth, int maximumColumns) =>
        Math.Clamp((int)((width + spacing) / (minimumWidth + spacing)), 1, maximumColumns);

    private void ApplyPlaytimeTracking()
    {
        if (TrackPlaytime) return;
        _sessions.StopTrackingPlaytime();
        if (_sort == 2) _sort = 0;
        if (_librarySort == 2) _librarySort = 0;
        if (_archivedSort == 2) _archivedSort = 0;
        if (_collectionsSort == 2) _collectionsSort = 0;
        RenderSidebar();
    }

    private async Task ClearPlaytime()
    {
        if (!await Confirm("Clear playtime data?", "Remove the recorded playtime for every game in your library.",
            "Clear playtime", destructive: true)) return;
        var previous = _library.Games.Where(game => game.PlaySeconds != 0).Select(game => (Game: game, game.PlaySeconds)).ToArray();
        var previouslyUnsaved = _saveFailed;
        foreach (var entry in previous) entry.Game.PlaySeconds = 0;
        if (!Save())
        {
            foreach (var entry in previous) entry.Game.PlaySeconds = entry.PlaySeconds;
            _saveFailed = previouslyUnsaved;
            return;
        }
        _sessions.ResetPlaytime();
        RenderSidebar();
        Status("Cleared playtime data.");
    }

    private Control BuildAbout()
    {
        var disclosure = Label(UsageDisclosure, muted: true);
        disclosure.Foreground = this.FindResource("LG.Neutral") as IBrush;
        disclosure.Margin = new Thickness(0, 8, 0, 0);
        disclosure.HorizontalAlignment = HorizontalAlignment.Center;
        disclosure.TextAlignment = TextAlignment.Center;
        return new StackPanel
        {
            Spacing = 12,
            Children =
            {
                BuildUpdateSettings(), BuildReleaseNotes(), BuildAttributions(),
                Section("LLM usage", Label("Frontier large language models from OpenAI wrote portions of the Loosey Launcher codebase.")),
                disclosure
            }
        };
    }

    private Control BuildAttributions()
    {
        var credits = new StackPanel { Spacing = 14 };
        AddGroup("Game data and artwork", "Steam supplies game information and artwork. SteamCMD.net helps locate logos. SteamGridDB provides additional artwork. RAWG supplies optional game metadata.");
        credits.Children.Add(Actions(RawgLink(), Site("Steam", "https://store.steampowered.com/"), Site("SteamGridDB", "https://www.steamgriddb.com/")));
        AddGroup("Interface and graphics", ".NET, Avalonia, SkiaSharp, HarfBuzzSharp, MicroCom.Runtime, Tmds.DBus.Protocol and System.Numerics.Tensors (MIT). Lucide icons (ISC) include work from Feather (MIT). ANGLE uses a BSD licence.");
        AddGroup("Artwork processing", "Magick.NET and Depth Anything V2 Small (Apache 2.0), ImageMagick (ImageMagick License), ONNX Runtime (MIT) and Microsoft DirectML (Microsoft licence).");
        AddGroup("Web and downloads", "Avalonia WebView, MonoTorrent, Mono.Nat and ReusableTasks (MIT), Markdig (BSD-2-Clause), Microsoft Edge WebView2 SDK (BSD) and uBlock Origin Lite (GPLv3).");
        AddGroup("Audio and archives", "NAudio, NVorbis, Concentus.Oggfile and SharpCompress (MIT), Concentus and Opus (BSD), and Lzma.Net (0BSD). Optional audio imports use yt-dlp and FFmpeg.");
        AddGroup("Services and integrations", "GitHub hosts releases, Inno Setup builds the installer and Supabase supports social features. Integrations include SteamDB, Ko-fi, qBittorrent, Google, DuckDuckGo and Startpage.");
        AddGroup("Optional mods", "Loosey Launcher can manage OptiScaler, REFramework, ReShade, RenoDX and Special K. Each project sets its own licence terms.");
        credits.Children.Add(Actions(ActionButton("Save licence notices", async () => await SaveLicenceNotices()),
            Site("Depth model", "https://huggingface.co/onnx-community/depth-anything-v2-small"),
            Site("uBlock Origin Lite", "https://github.com/uBlockOrigin/uBOL-home")));
        return Section("Third-party licences and attributions", credits);

        void AddGroup(string title, string text)
        {
            credits.Children.Add(new StackPanel { Spacing = 3, Children = { Label(title), Label(text, muted: true) } });
        }

        Button Site(string title, string url) => ActionButton(title, () => _ = OpenProjectPage(url, title), "quiet");
    }

    private static string LicenceNotices()
    {
        var text = new System.Text.StringBuilder();
        foreach (var assembly in new[] { typeof(Launcher).Assembly, typeof(SymbolIcon).Assembly })
        {
            foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
            {
                if (!name.EndsWith(".LICENSE.txt", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".NOTICE.txt", StringComparison.OrdinalIgnoreCase) &&
                    !name.EndsWith(".Notices.txt", StringComparison.OrdinalIgnoreCase)) continue;
                using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
                text.AppendLine(name).AppendLine().AppendLine(reader.ReadToEnd()).AppendLine();
            }
        }
        return text.ToString();
    }

    private async Task SaveLicenceNotices()
    {
        try
        {
            using var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save licence notices",
                SuggestedFileName = "Loosey Launcher licences.txt",
                DefaultExtension = "txt",
                FileTypeChoices = [FilePickerFileTypes.TextPlain]
            });
            if (file == null) return;
            var notices = LicenceNotices();
            await using var stream = await file.OpenWriteAsync();
            if (stream.CanSeek) stream.SetLength(0);
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(notices);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            await Notice("Could not save licence notices", error.Message);
        }
    }

    private static Grid PreferenceRow(string title, Control control, string? description = null)
    {
        var labels = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center, Children = { Label(title) } };
        if (description != null) labels.Children.Add(Label(description, muted: true));
        control.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(control, 1);
        return new Grid
        {
            Classes = { "lg-preference" },
            ColumnDefinitions = ColumnDefinitions.Parse(control is ToggleSwitch ? "*,Auto" : "*,*"),
            ColumnSpacing = 14, Children = { labels, control }
        };
    }

    private Grid SettingsGameDetails(Game? game, string title, Control subtitle)
    {
        var name = Label(title);
        name.FontWeight = FontWeight.SemiBold;
        var labels = new StackPanel { Spacing = 4, Children = { name, subtitle } };
        Grid.SetColumn(labels, 1);
        var fallback = Symbol("LG.Icon.Game", 19);
        var icon = new Panel { Children = { fallback } };
        if (game != null)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            image.PropertyChanged += (_, args) =>
            {
                if (args.Property == Image.SourceProperty) fallback.IsVisible = image.Source == null;
            };
            image.Bind(Image.SourceProperty, new Binding(nameof(LibraryEntry.SidebarIcon)) { Source = GetEntry(game) });
            icon.Children.Add(image);
        }
        var iconFrame = new Border
        {
            Classes = { "lg-game-icon" },
            Width = 26,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center,
            Child = icon
        };
        return new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 10, Children = { iconFrame, labels } };
    }

    private static Grid SettingsActionRow(Control details, Control actions)
    {
        details.VerticalAlignment = VerticalAlignment.Center;
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        actions.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(actions, 1);
        return new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 12, Children = { details, actions } };
    }

    private void AddSettingsActionRow(StackPanel list, Control row)
    {
        if (list.Children.Count > 0)
            list.Children.Add(new Border { Height = 1, Background = this.FindResource("LG.Line") as IBrush });
        list.Children.Add(row);
    }

    private static ToggleSwitch DialogToggle(string title, out Control row)
    {
        var toggle = CompactToggle();
        AutomationProperties.SetName(toggle, title);
        row = PreferenceRow(title, toggle);
        return toggle;
    }

    private static ToggleSwitch CompactToggle(bool isChecked = false) => new()
    {
        Classes = { "lg-compact" },
        IsChecked = isChecked,
        OnContent = "",
        OffContent = "",
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Control PreferenceToggle(string title, string description, bool current, Action<bool> save,
        Action? apply = null, Func<string?>? overrideReason = null, Func<bool>? effectiveValue = null, Button? settings = null)
    {
        var toggle = CompactToggle(current);
        AutomationProperties.SetName(toggle, title);
        var row = PreferenceRow(title, toggle, description);
        if (settings != null)
        {
            row.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            settings.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(settings, 2);
            row.Children.Add(settings);
        }
        var updating = false;
        toggle.IsCheckedChanged += (_, _) =>
        {
            if (updating) return;
            var requested = toggle.IsChecked == true;
            if (!toggle.IsEffectivelyEnabled)
            {
                toggle.IsChecked = effectiveValue?.Invoke() ?? current;
                return;
            }
            if (requested == current) return;
            if (SavePreference(current, requested, save, apply)) current = requested;
            else toggle.IsChecked = current;
        };
        if (overrideReason != null)
        {
            BindPreferenceAvailability(row, toggle, overrideReason, () =>
            {
                if (effectiveValue == null) return;
                updating = true;
                toggle.IsChecked = effectiveValue();
                updating = false;
            });
        }
        return row;
    }

    private void BindPreferenceAvailability(Grid row, Control control, Func<string?> disabledReason, Action? updateValue = null)
    {
        void UpdateAvailability()
        {
            var reason = disabledReason();
            row.IsEnabled = reason == null;
            ToolTip.SetTip(row, reason);
            AutomationProperties.SetHelpText(control, reason);
            updateValue?.Invoke();
        }

        ToolTip.SetShowOnDisabled(row, true);
        UpdateAvailability();
        row.AttachedToVisualTree += (_, _) =>
        {
            UpdateAvailability();
            PreferencesChanged += UpdateAvailability;
        };
        row.DetachedFromVisualTree += (_, _) => PreferencesChanged -= UpdateAvailability;
    }

    private Button BuildDefaultAccentPicker(out Action refresh)
    {
        var swatch = ColourPicker.Swatch(BuiltInAccentColour);
        var value = Label("");
        value.TextWrapping = TextWrapping.NoWrap;
        value.TextTrimming = TextTrimming.CharacterEllipsis;
        value.VerticalAlignment = VerticalAlignment.Center;
        var chevron = Symbol("LG.Icon.Chevron", 14);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(value, 1);
        Grid.SetColumn(chevron, 2);
        var picker = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Classes = { "lg", "choice-picker" },
            Content = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"),
                ColumnSpacing = 8,
                Children = { swatch, value, chevron }
            }
        };
        AutomationProperties.SetName(picker, "Default accent colour");
        refresh = UpdateTrigger;
        UpdateTrigger();
        Click(picker, () =>
        {
            var prefs = _library.Preferences;
            var editor = new ColourPicker(BuiltInAccentColour, DefaultAccentColour ?? BuiltInAccentColour);
            var dialog = new ModalDialog("Default accent colour", 420);
            editor.HexField.Classes.Add("lg-modal-field");
            dialog.Body.Children.Add(editor);
            DialogActions(dialog, "Apply", () =>
            {
                if (!editor.TryGetColour(out var colour)) return;
                dialog.Close(true);
                var requested = colour == BuiltInAccentColour ? null : ColourPicker.FormatHex(colour);
                if (requested != prefs.DefaultAccentColour &&
                    SavePreference(prefs.DefaultAccentColour, requested, saved => prefs.DefaultAccentColour = saved, ApplyArtworkAccent))
                    UpdateTrigger();
            });
            dialog.InitialFocus = editor.HexField;
            editor.HexField.SelectAll();
            _ = ShowModal(dialog);
        });
        return picker;

        void UpdateTrigger()
        {
            var colour = DefaultAccentColour;
            swatch.Background = new SolidColorBrush(colour ?? BuiltInAccentColour);
            value.Text = colour is { } custom ? ColourPicker.FormatHex(custom) : "Default blue";
            AutomationProperties.SetHelpText(picker, $"Current value {value.Text}");
        }
    }

    private void EditInterfaceScale(int current, Action<int> apply)
    {
        var dialog = new ModalDialog("Custom interface scale", 380);
        var field = ModalTextField(current.ToString(), "Interface scale percentage");
        var error = Label($"Enter a whole number from {MinimumInterfaceScale} to {MaximumInterfaceScale}.", muted: true);
        error.IsVisible = false;
        field.TextChanged += (_, _) => error.IsVisible = false;
        Field(dialog.Body, $"Scale ({MinimumInterfaceScale}%–{MaximumInterfaceScale}%)", field);
        dialog.Body.Children.Add(error);
        DialogActions(dialog, "Apply", () =>
        {
            if (!Int32.TryParse(field.Text, out var percent) || percent is < MinimumInterfaceScale or > MaximumInterfaceScale)
            {
                error.IsVisible = true;
                field.Focus();
                return;
            }
            dialog.Close(true);
            apply(percent);
        });
        dialog.InitialFocus = field;
        field.SelectAll();
        _ = ShowModal(dialog);
    }

    private Control PreferenceChoice(string title, int[] choices, int current, string suffix, Func<int, bool> select,
        Action<int, Action<int>>? editCustom = null, string? pickerName = null)
    {
        var picker = BuildChoicePicker(pickerName ?? title, choices, current, choice => $"{choice}{suffix}", select, editCustom: editCustom);
        picker.Width = 100;
        picker.HorizontalAlignment = HorizontalAlignment.Right;
        return PreferenceRow(title, picker);
    }

    private Button BuildChoicePicker<T>(string title, IEnumerable<T> choices, T current, Func<T, string> format, Func<T, bool> select,
        bool textSearch = false, bool wrapLabel = false, Action<T, Action<T>>? editCustom = null, bool textOnly = false,
        Func<T, string>? currentLabel = null, Func<T, Control>? choiceIcon = null, Action? addNew = null,
        TextBlock? availableSpace = null)
    {
        var value = Label("");
        value.VerticalAlignment = VerticalAlignment.Center;
        if (!wrapLabel)
        {
            value.TextWrapping = TextWrapping.NoWrap;
            value.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        var chevron = Symbol("LG.Icon.ChevronDown", 14);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(chevron, 1);
        var menu = LauncherMenus.CreateChoice(this);
        if (textSearch)
        {
            menu.IsTextSearchEnabled = true;
            TextSearch.SetTextBinding(menu, new Binding(nameof(MenuItem.Header)));
            menu.SelectionChanged += (_, _) =>
            {
                if (menu.SelectedItem is MenuItem item) item.Focus();
            };
        }
        var picker = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch, Classes = { "lg", "choice-picker" },
            Content = textOnly ? value : new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 8, Children = { availableSpace == null ? value : WithLibrarySpace(value, availableSpace), chevron } },
            ContextMenu = menu
        };
        if (textOnly)
        {
            picker.Classes.Remove("choice-picker");
            picker.Classes.Add("quiet");
            picker.Padding = new Thickness(7, 0);
        }
        AutomationProperties.SetName(picker, title);
        MenuItem? customItem = null;
        Action? commit = null;
        foreach (var choice in choices)
        {
            var item = menu.AddAction(format(choice), () => ApplyAfterClose(() => SelectChoice(choice)));
            item.ToggleType = MenuItemToggleType.Radio;
            item.Icon = choiceIcon?.Invoke(choice);
            item.Tag = choice;
        }
        if (addNew != null)
        {
            if (menu.Items.Count > 0) menu.AddSeparator();
            menu.AddAction("Add new", () => ApplyAfterClose(addNew), "LG.Icon.Plus");
        }
        if (editCustom != null)
        {
            menu.AddSeparator();
            customItem = menu.AddAction("Custom…", () => ApplyAfterClose(() => editCustom(current, SelectChoice)));
            customItem.ToggleType = MenuItemToggleType.Radio;
        }
        menu.Closed += (_, _) =>
        {
            var apply = commit;
            commit = null;
            apply?.Invoke();
            UpdateChoice();
        };
        menu.Opening += (_, _) => SizeMenu();
        menu.Opened += (_, _) =>
        {
            if (menu.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsChecked) is { } selected)
            {
                selected.BringIntoView();
                selected.Focus();
            }
        };
        Click(picker, OpenChoices);
        picker.KeyDown += (_, args) =>
        {
            if (args.Key is not (Key.Down or Key.F4)) return;
            OpenChoices();
            args.Handled = true;
        };
        UpdateChoice();
        return picker;

        void ApplyAfterClose(Action apply)
        {
            if (!menu.IsOpen || commit != null) return;
            commit = apply;
            menu.Close();
        }

        void SelectChoice(T choice)
        {
            if (!EqualityComparer<T>.Default.Equals(choice, current) && select(choice)) current = choice;
            UpdateChoice();
        }

        void OpenChoices()
        {
            if (menu.IsOpen) return;
            SizeMenu();
            menu.Open(picker);
        }

        void SizeMenu()
        {
            menu.MinWidth = picker.Bounds.Width * EffectiveInterfaceScale;
            menu.MaxHeight = 320 * EffectiveInterfaceScale;
        }

        void UpdateChoice()
        {
            value.Text = currentLabel?.Invoke(current) ?? format(current);
            AutomationProperties.SetHelpText(picker, $"Current value {format(current)}");
            var items = menu.Items.OfType<MenuItem>().Where(item => item.ToggleType == MenuItemToggleType.Radio);
            var selected = items.FirstOrDefault(item => item != customItem && Equals(item.Tag, current)) ?? customItem;
            foreach (var item in items) item.IsChecked = item == selected;
        }
    }

    private static void WireNumberPreference(NumericUpDown number, Func<decimal, bool> save)
    {
        var previous = number.Value;
        number.Spinned += (_, _) => Commit();
        number.ValueChanged += (_, _) =>
        {
            if (!number.IsKeyboardFocusWithin) Commit();
        };
        number.LostFocus += (_, _) =>
        {
            if (!number.IsKeyboardFocusWithin) Commit();
        };
        number.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key == Key.Enter && !args.Handled) Commit();
        });

        void Commit()
        {
            if (number.Value == previous) return;
            if (number.Value is { } value && save(value)) previous = value;
            else number.Value = previous;
        }
    }

    private bool SavePreference<T>(T previous, T requested, Action<T> save, Action? apply)
    {
        var previouslyUnsaved = _saveFailed;
        save(requested);
        if (Save())
        {
            apply?.Invoke();
            PreferencesChanged?.Invoke();
            return true;
        }
        save(previous);
        _saveFailed = previouslyUnsaved;
        return false;
    }

    private void ApplyInterfaceScale()
    {
        var scale = EffectiveInterfaceScale;
        InterfaceRoot.LayoutTransform = new ScaleTransform(scale, scale);
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var workArea = screen?.WorkingArea.Size.ToSize(screen.Scaling) ?? Size.Infinity;
        MinWidth = Math.Min(_unscaledWindowMinimum.Width * scale, workArea.Width);
        MinHeight = Math.Min(_unscaledWindowMinimum.Height * scale, workArea.Height);
        if (OperatingSystem.IsWindows()) ExtendClientAreaTitleBarHeightHint = DragBar.Height * scale;
        ApplyFont();
    }

    private void ApplyTranslucency()
    {
        ApplyWindowMaterial();
        Classes.Set("lg-opaque", _library.Preferences.DisableTranslucency);
        ApplyContextMenuTranslucency();
        RefreshArtworkGlass();
    }

    private void ApplyWindowMaterial()
    {
        var palette = ActiveColourway;
        var canvas = Color.Parse(palette.Canvas);
        var mica = palette.Fluent && !_library.Preferences.DisableTranslucency &&
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
        TransparencyBackgroundFallback = new SolidColorBrush(canvas);
        TransparencyLevelHint = mica ? [WindowTransparencyLevel.Mica, WindowTransparencyLevel.None] : [WindowTransparencyLevel.None];
        // Windows already tints Mica. Leave navigation on that base and lift the content one layer.
        Background = mica ? Brushes.Transparent : new SolidColorBrush(canvas);
        var content = palette.Fluent ? ArtworkAccent.Mix(canvas, Colors.White, palette.Light ? .32 : .025) : canvas;
        if (palette == Colourways[0]) Resources.Remove("LG.MainBackground");
        else Resources["LG.MainBackground"] = new SolidColorBrush(mica ? Color.FromArgb(palette.Light ? (byte)82 : (byte)6, 255, 255, 255) : content);
        if (palette.Fluent) Resources["LG.Sidebar"] = new SolidColorBrush(mica ? Colors.Transparent : canvas);
    }

    private void ApplyContextMenuTranslucency() =>
        Classes.Set("lg-opaque-context-menus", _library.Preferences.DisableContextMenuTranslucency);

    private void ApplyMotionPreference()
    {
        var capable = !_verification && WindowsDesktop.AllowAnimations();
        _motion = capable && !_library.Preferences.ReduceMotion;
        WindowsDesktop.SetWindowMotion(this, _library.Preferences.ReduceMotion);
        Classes.Set("lg-motion", _motion);
        var tooltipMotion = new Transitions();
        if (_motion) tooltipMotion.Add(new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(150) });
        Application.Current!.Resources["LG.TooltipMotion"] = tooltipMotion;
        if (_motion) return;
        SettleFooterFlyoutMotion();
        CancelMotion();
        SmoothScroll.Cancel(ContentScroll);
        ResetArtworkParallax(immediate: true);
    }

    private void OpenSupportPage() => _ = OpenProjectPage(SupportUrl, "Ko-fi");

    private async Task OpenProjectPage(string address, string site)
    {
        try { Process.Start(new ProcessStartInfo(address) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            await Notice($"Could not open {site}", error.Message);
        }
    }
}
