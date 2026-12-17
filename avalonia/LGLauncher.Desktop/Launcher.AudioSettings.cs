using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const int DefaultThemeMusicVolume = 30;
    private const int DefaultThemeReverbStrength = 25;
    private const int DefaultThemeVisualizerStrength = 45;
    private const int DefaultThemeStartDelay = 1000;
    private const int DefaultThemeFade = 350;
    private const int MaximumThemeTiming = 60000;
    private readonly DispatcherTimer _themeVisualizerTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly SolidColorBrush _volumeRail = new() { Opacity = .35 };

    private string ThemeLoudness => _library.Preferences.ThemeMusicLoudness switch
    {
        "Quiet" => "Quiet",
        "Loud" => "Loud",
        _ => "Normal"
    };

    private void InitializeTitleAudio()
    {
        if (!OperatingSystem.IsWindows()) return;

        TitleAudio.IsVisible = true;
        var prefs = _library.Preferences;
        var icon = new SymbolIcon { Width = 15, Height = 15 };
        var toggle = new Button
        {
            Content = icon,
            Classes = { "lg", "quiet" },
            Height = 26,
            MinHeight = 0,
            Padding = new(5, 0),
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Click(toggle, () => SetThemeMusicEnabled(!prefs.PlayThemeMusic));
        TitleAudio.Children.Add(toggle);
        var volume = BuildAudioSlider("Theme music volume", () => prefs.ThemeMusicVolume, value => prefs.ThemeMusicVolume = value,
            DefaultThemeMusicVolume, 76, previewVolume: true);
        volume.Classes.Add("caption-audio");
        // Fluent swaps brushes on hover and press. Share the live palette brush across states.
        var accent = this.FindResource("LG.Accent")!;
        volume.Background = _volumeRail;
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            volume.Resources["SliderThumbBackground" + state] = accent;
            volume.Resources["SliderTrackValueFill" + state] = accent;
            volume.Resources["SliderTrackFill" + state] = _volumeRail;
        }
        TitleAudio.Children.Add(volume);
        PreferencesChanged += RefreshToggle;
        RefreshToggle();

        _themeVisualizerTimer.Tick += (_, _) => RefreshThemeVisualizer();

        void RefreshToggle()
        {
            var action = prefs.PlayThemeMusic ? "Turn theme music off" : "Turn theme music on";
            icon.Data = LucideIconCatalog.Find(prefs.PlayThemeMusic ? "volume-2" : "volume-x")?.Geometry;
            AutomationProperties.SetName(toggle, action);
            ToolTip.SetTip(toggle, action);
        }
    }

    private Control BuildAudioSettings()
    {
        var prefs = _library.Preferences;
        var loudness = BuildChoicePicker("Loudness", new[] { "Quiet", "Normal", "Loud" }, ThemeLoudness,
            value => value, value => SavePreference(prefs.ThemeMusicLoudness, value == "Normal" ? null : value,
                saved => prefs.ThemeMusicLoudness = saved, ApplyThemeAudio));
        loudness.MinWidth = 112;
        loudness.HorizontalAlignment = HorizontalAlignment.Right;
        var loudnessRow = PreferenceRow("Loudness", loudness, "Set the playback level used by volume normalisation.");
        BindPreferenceAvailability(loudnessRow, loudnessRow,
            () => AudioPlatformReason() ?? (prefs.NormalizeThemeMusic ? null : "Turn on Volume normalisation to set loudness."));
        var reverbStrength = AudioStrengthRow("Reverb strength", () => prefs.ThemeMusicReverbStrength,
            value => prefs.ThemeMusicReverbStrength = value, DefaultThemeReverbStrength,
            () => prefs.EnableThemeMusicReverb ? null : "Turn on Reverberation to adjust the strength.");
        var visualizerStrength = AudioStrengthRow("Visualiser strength", () => prefs.ThemeMusicVisualizerStrength,
            value => prefs.ThemeMusicVisualizerStrength = value, DefaultThemeVisualizerStrength,
            () => VisualizerAvailability() ?? (prefs.EnableThemeMusicVisualizer ? null : "Turn on Backdrop visualiser to adjust the strength."));
        return Section("Audio", new StackPanel
        {
            Spacing = 9,
            Children =
            {
                BuildThemeMusicToggle(),
                AudioTimingRow("Start delay (ms)", prefs.ThemeMusicStartDelay, value => prefs.ThemeMusicStartDelay = value,
                    DefaultThemeStartDelay, "Wait before the theme starts fading in."),
                AudioTimingRow("Fade-in time (ms)", prefs.ThemeMusicFadeIn, value => prefs.ThemeMusicFadeIn = value,
                    DefaultThemeFade, "Set how long the theme takes to reach the chosen volume."),
                AudioTimingRow("Fade-out time (ms)", prefs.ThemeMusicFadeOut, value => prefs.ThemeMusicFadeOut = value,
                    DefaultThemeFade, "Set how long the theme takes to fall silent."),
                PreferenceToggle("Volume normalisation", "Balance loud and quiet tracks at the selected loudness.",
                    prefs.NormalizeThemeMusic, value => prefs.NormalizeThemeMusic = value, ApplyThemeAudio, overrideReason: AudioPlatformReason),
                loudnessRow,
                PreferenceToggle("Reverberation", "Give theme music a sense of space.", prefs.EnableThemeMusicReverb,
                    value => prefs.EnableThemeMusicReverb = value, ApplyThemeAudio, overrideReason: AudioPlatformReason),
                reverbStrength,
                PreferenceToggle("Backdrop visualiser", "Brighten highlights in the game backdrop to the music.",
                    prefs.EnableThemeMusicVisualizer, value => prefs.EnableThemeMusicVisualizer = value, ApplyThemeAudio,
                    overrideReason: VisualizerAvailability),
                visualizerStrength
            }
        });

        string? VisualizerAvailability() =>
            AudioPlatformReason() ?? (prefs.ReduceMotion ? "Overridden by Reduce Motion." : null);
    }

    private static string? AudioPlatformReason() =>
        OperatingSystem.IsWindows() ? null : "Theme music playback is available on Windows.";

    private Control BuildThemeMusicToggle()
    {
        var toggle = CompactToggle(_library.Preferences.PlayThemeMusic);
        AutomationProperties.SetName(toggle, "Theme music");
        var row = PreferenceRow("Theme music", toggle, "Play a custom track or a matched, installed Steam theme when viewing a game.");
        BindPreferenceAvailability(row, toggle, AudioPlatformReason, () => toggle.IsChecked = _library.Preferences.PlayThemeMusic);
        toggle.IsCheckedChanged += (_, _) =>
        {
            var enabled = toggle.IsChecked == true;
            if (enabled == _library.Preferences.PlayThemeMusic) return;
            if (!toggle.IsEffectivelyEnabled || !SetThemeMusicEnabled(enabled)) toggle.IsChecked = _library.Preferences.PlayThemeMusic;
        };
        return row;
    }

    private bool SetThemeMusicEnabled(bool enabled)
    {
        var prefs = _library.Preferences;
        return SavePreference(prefs.PlayThemeMusic, enabled, value => prefs.PlayThemeMusic = value, ApplyThemeAudio);
    }

    private static int ThemeTiming(int? saved, int fallback) => Math.Clamp(saved ?? fallback, 0, MaximumThemeTiming);

    private Control AudioTimingRow(string title, int? stored, Action<int?> write, int defaultValue, string description)
    {
        var field = new NumericUpDown
        {
            Minimum = 0,
            Maximum = MaximumThemeTiming,
            Increment = 1,
            FormatString = "0",
            ShowButtonSpinner = false,
            Width = 112,
            HorizontalAlignment = HorizontalAlignment.Right,
            Classes = { "lg-number" },
            Value = ThemeTiming(stored, defaultValue)
        };
        AutomationProperties.SetName(field, title);
        WireNumberPreference(field, value =>
        {
            var milliseconds = (int)Math.Round(value);
            var requested = milliseconds == defaultValue ? null : (int?)milliseconds;
            if (!SavePreference(stored, requested, write, ApplyThemeAudio)) return false;
            stored = requested;
            return true;
        });
        var row = PreferenceRow(title, field, description);
        BindPreferenceAvailability(row, row, AudioPlatformReason);
        return row;
    }

    private Control AudioStrengthRow(string title, Func<int?> stored, Action<int?> write, int defaultValue, Func<string?> reason)
    {
        var slider = BuildAudioSlider(title, stored, write, defaultValue, 112);
        var caption = Label("", muted: true);
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Width = 35;
        caption.TextAlignment = Avalonia.Media.TextAlignment.Right;
        caption.Text = $"{slider.Value:0}%";
        slider.ValueChanged += (_, _) => caption.Text = $"{slider.Value:0}%";
        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { slider, caption }
        };
        var row = PreferenceRow(title, controls);
        BindPreferenceAvailability(row, row, () => AudioPlatformReason() ?? reason());
        return row;
    }

    private Slider BuildAudioSlider(string name, Func<int?> stored, Action<int?> write, int defaultValue, double width,
        bool previewVolume = false)
    {
        var slider = new Slider
        {
            Classes = { "lg-audio-slider" },
            Width = width,
            Maximum = 100,
            SmallChange = 1,
            LargeChange = 10,
            TickFrequency = 1,
            IsSnapToTickEnabled = true,
            Value = StoredValue(),
            VerticalAlignment = VerticalAlignment.Center
        };
        slider.Resources["SliderPreContentMargin"] = new GridLength(0);
        slider.Resources["SliderPostContentMargin"] = new GridLength(0);
        var dragging = false;
        var refreshing = false;
        AutomationProperties.SetName(slider, name);
        slider.AddHandler(Thumb.DragStartedEvent, (_, _) => dragging = true, RoutingStrategies.Bubble, handledEventsToo: true);
        slider.AddHandler(Thumb.DragCompletedEvent, (_, _) =>
        {
            dragging = false;
            Commit();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        slider.ValueChanged += (_, _) =>
        {
            ToolTip.SetTip(slider, $"{name} · {slider.Value:0}%");
            if (refreshing) return;
            if (!dragging) Commit();
            else if (previewVolume) ConfigureThemeAudio((float)slider.Value / 100);
        };
        ToolTip.SetTip(slider, $"{name} · {slider.Value:0}%");
        slider.AttachedToVisualTree += (_, _) => PreferencesChanged += Refresh;
        slider.DetachedFromVisualTree += (_, _) =>
        {
            PreferencesChanged -= Refresh;
            if (dragging) ConfigureThemeAudio();
        };
        return slider;

        int StoredValue() => Math.Clamp(stored() ?? defaultValue, 0, 100);

        void Refresh()
        {
            if (dragging) return;
            refreshing = true;
            slider.Value = StoredValue();
            refreshing = false;
        }

        void Commit()
        {
            var value = (int)Math.Round(slider.Value);
            if (value != StoredValue())
            {
                if (SavePreference(stored(), value == defaultValue ? null : (int?)value, write, ApplyThemeAudio)) return;
                Refresh();
            }
            if (previewVolume) ConfigureThemeAudio();
        }
    }

    private void ApplyThemeAudio()
    {
        ConfigureThemeAudio();
        UpdateThemeMusic();
        RefreshThemeVisualizer();
    }

    private void ConfigureThemeAudio(float? volumePreview = null)
    {
        var prefs = _library.Preferences;
        var volume = volumePreview ?? Math.Clamp(prefs.ThemeMusicVolume ?? DefaultThemeMusicVolume, 0, 100) / 100f;
        var reverb = prefs.EnableThemeMusicReverb ? Math.Clamp(prefs.ThemeMusicReverbStrength ?? DefaultThemeReverbStrength, 0, 100) / 100f : 0;
        var targetLoudness = ThemeLoudness switch { "Quiet" => -19f, "Loud" => -11f, _ => -14f };
        _themeMusic.Configure(volume, prefs.NormalizeThemeMusic, reverb, targetLoudness,
            ThemeTiming(prefs.ThemeMusicFadeIn, DefaultThemeFade), ThemeTiming(prefs.ThemeMusicFadeOut, DefaultThemeFade));
    }

    private void RefreshThemeVisualizer()
    {
        var prefs = _library.Preferences;
        var active = _playing.Count == 0 && _themeMusic.IsPlaying && _page == Page.Game &&
            _artwork.Picture != null && prefs.EnableThemeMusicVisualizer && !prefs.ReduceMotion && IsVisible;
        if (active)
        {
            var strength = Math.Clamp(prefs.ThemeMusicVisualizerStrength ?? DefaultThemeVisualizerStrength, 0, 100) / 100d;
            var brightness = VisualizerBrightness(_themeMusic.Level, strength);
            _artwork.HighlightStrength += (brightness - _artwork.HighlightStrength) * .30;
        }
        else _artwork.HighlightStrength = 0;

        if (_themeMusic.IsPlaying && prefs.EnableThemeMusicVisualizer && !prefs.ReduceMotion)
            _themeVisualizerTimer.Start();
        else
            _themeVisualizerTimer.Stop();
    }

    private static double VisualizerBrightness(double level, double strength) =>
        Math.Clamp(level * 4, 0, 1) * strength * .70;
}
