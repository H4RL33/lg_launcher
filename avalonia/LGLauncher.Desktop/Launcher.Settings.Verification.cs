using System.Net;
using System.Net.Http.Headers;
using Avalonia.Animation;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using LGLauncher.Components;
using SkiaSharp;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task VerifyPreferences(Game game, string preview)
    {
        await VerifyArtworkAccent(preview);
        await VerifyColourwaysAndWidgets(preview);
        var font = Setting<Button>("Base interface font size");
        var previousFontSize = EffectiveFontSize;
        var inheritedHeadingSize = PageTitle.FontSize;
        await ChoosePreference(font, "16");
        Require(_store.Load().Preferences.InterfaceFontSize == 16 && FontSize == 16 &&
            PageTitle.FontSize == inheritedHeadingSize + 16 - previousFontSize, "The base font size did not update the interface typography or persist.");
        await ChoosePreference(font, previousFontSize.ToString());

        var windowSize = new Size(Width, Height);
        _library.Preferences.InterfaceScalePercent = 120;
        ApplyInterfaceScale();
        Navigate(Page.Settings);
        Navigate(Page.Appearance);
        UpdateLayout();
        var scale = Setting<Button>("Base interface scale");
        font = Setting<Button>("Base interface font size");
        Require(scale.Classes.Contains("choice-picker") &&
            scale.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(["75%", "100%", "125%", "150%", "175%", "200%", "Custom…"]),
            "The scale dropdown did not offer the presets and Custom.");
        Require(AutomationProperties.GetHelpText(scale) == "Current value 120%" && InterfaceRoot.LayoutTransform?.Value.M11 == 1.2,
            "The launcher did not preserve an in-range scale value between presets.");
        Require(scale.TranslatePoint(new Point(scale.Bounds.Width, 0), this) is { } scaleEdge &&
            font.TranslatePoint(new Point(font.Bounds.Width, 0), this) is { } settingEdge &&
            Math.Abs(scaleEdge.X - settingEdge.X) < 1,
            "The scale dropdown did not align with the right edge of the other appearance settings.");
        await ChoosePreference(scale, "200%");
        Require(InterfaceRoot.LayoutTransform?.Value.M11 == 2 && _store.Load().Preferences.InterfaceScalePercent == 200,
            "Selecting 200% did not apply and save the scale.");
        await ChoosePreference(scale, "75%");
        Require(InterfaceRoot.LayoutTransform?.Value.M11 == .75 && _store.Load().Preferences.InterfaceScalePercent == 75,
            "Selecting 75% did not apply and save the scale.");
        await ChoosePreference(scale, "125%");
        Require(_store.Load().Preferences.InterfaceScalePercent == 125 &&
            InterfaceRoot.LayoutTransform?.Value is { M11: 1.25, M22: 1.25 }, "Selecting 125% did not apply and save the scale.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "appearance-scaled.png"));
        await ChoosePreference(scale, "100%");
        await VerifyCustomInterfaceScale(scale, preview);
        await ChoosePreference(scale, "100%");
        Width = windowSize.Width;
        Height = windowSize.Height;
        await VerifyPreferencePickers(_fontPicker!, font, scale, preview);

        _motion = true;
        Classes.Add("lg-motion");
        var reduceMotion = Setting<ToggleSwitch>("Reduce Motion");
        var artworkShift = Setting<ToggleSwitch>("Interactive Artwork Shift");
        var artworkDepth = Setting<ToggleSwitch>("Depth Parallax");
        await VerifyDepthPreferences(artworkDepth, preview);
        var artworkShiftRow = (Grid)artworkShift.Parent!;
        var artworkShiftTrack = artworkShift.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "SwitchKnobBounds");
        var enabledTrack = artworkShiftTrack.Background;
        try
        {
            artworkShiftRow.IsEnabled = false;
            Require(!artworkShift.IsEffectivelyEnabled, "The setting remained interactive during its disabled fade.");
            await WaitFor(() => artworkShiftRow.Opacity is > .58 and < 1, "The setting did not fade to its disabled appearance.");
            await WaitFor(() => Math.Abs(artworkShiftRow.Opacity - .58) < .001, "The disabled appearance did not settle.");
            artworkShiftRow.IsEnabled = true;
            await WaitFor(() => artworkShiftRow.Opacity is > .58 and < 1, "The setting did not fade back to its enabled appearance.");
            await WaitFor(() => artworkShiftRow.Opacity == 1, "The enabled appearance did not settle.");
        }
        finally { artworkShiftRow.IsEnabled = true; }
        reduceMotion.IsChecked = true;
        Require(_store.Load().Preferences.ReduceMotion && !_motion && !Classes.Contains("lg-motion"),
            "Reduce Motion did not disable launcher animations and persist.");
        Require(!artworkShift.IsEffectivelyEnabled && Math.Abs(artworkShiftRow.Opacity - .58) < .001 &&
            !Equals(artworkShiftTrack.Background, enabledTrack) &&
            AutomationProperties.GetHelpText(artworkShift) == "Overridden by Reduce Motion.",
            "Reduce Motion did not dim and disable the Interactive Artwork Shift setting.");
        Require(!artworkDepth.IsEffectivelyEnabled, "Reduce Motion did not override Depth Parallax.");
        artworkShift.IsChecked = false;
        Require(artworkShift.IsChecked == true && !_store.Load().Preferences.DisableArtworkShift,
            "An overridden toggle changed its stored preference.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "appearance-reduced-motion.png"));
        reduceMotion.IsChecked = false;
        Require(artworkShift.IsEffectivelyEnabled && artworkShiftRow.Opacity == 1 && artworkShift.IsChecked == true,
            "Turning off Reduce Motion did not restore the saved artwork shift setting.");
        Setting<ToggleSwitch>("Translucency").IsChecked = false;
        artworkShift.IsChecked = false;
        SelectGame(game);
        await WaitFor(() => _detailsRequest == null, "Game artwork did not load while translucent backgrounds were disabled.");
        Require(_artwork.Picture != null && !_chromeArtwork.IsVisible && Classes.Contains("lg-opaque"),
            "Translucency did not switch game chrome to the standard theme.");
        Require(SteamAppId.IsVisible, "Turning off translucency hid the Steam App ID stat.");
        _motion = true;
        MoveArtworkParallax(new Point(0, 0));
        Require(ArtworkHost.RenderTransform?.Value.IsIdentity == true, "Artwork still shifted with that setting disabled.");
        _motion = false;
        GameMenu(GameOptions, game);
        var options = GameOptions.ContextMenu!;
        Require(options.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "FrostedBackdrop").Background == null,
            "A context menu still sampled a translucent backdrop.");
        options.Close();
        Navigate(Page.Appearance);
        UpdateLayout();
        Setting<ToggleSwitch>("Translucency").IsChecked = true;
        Setting<ToggleSwitch>("Interactive Artwork Shift").IsChecked = true;

        Navigate(Page.LibrarySettings);
        UpdateLayout();
        var useLogos = Setting<ToggleSwitch>("Use Game Logos");
        var playtime = Setting<ToggleSwitch>("Track playtime");
        var themeMusic = Setting<ToggleSwitch>("Theme music");
        var storeTags = Setting<ToggleSwitch>("Show Store Tags");
        var rssArticles = Setting<ToggleSwitch>("Display most-recent RSS articles on Home");
        var recentWindow = Setting<Button>("Recently played window");
        Require(playtime.IsChecked == true && useLogos.IsChecked == true && themeMusic.IsChecked == false && storeTags.IsChecked == true && rssArticles.IsChecked == true &&
            !PageBody.GetVisualDescendants().OfType<ToggleSwitch>().Any(toggle => AutomationProperties.GetName(toggle) == "Unlimited Genres"),
            "An existing profile did not receive the expected library defaults.");
        Require(AutomationProperties.GetHelpText(recentWindow) == "Current value 2 weeks" &&
            _store.Load().Preferences.RecentlyPlayedMonths == null, "A legacy profile did not get the default Recently played window.");
        recentWindow.BringIntoView();
        UpdateLayout();
        var recentMenu = PreferenceMenu(recentWindow);
        Require(recentMenu.Items.OfType<MenuItem>().Select(item => item.Header)
            .SequenceEqual(["7 days", "2 weeks", "1 month", "3 months", "6 months", "1 year"]),
            "Library settings did not offer the six Recently played presets.");
        await ChoosePreference(recentWindow, "1 year");
        Require(_store.Load().Preferences.RecentlyPlayedMonths == 12, "The selected Recently played window did not persist.");
        await ChoosePreference(recentWindow, "2 weeks");
        Require(_store.Load().Preferences.RecentlyPlayedMonths == null, "Resetting the Recently played window did not restore the profile default.");
        ContentScroll.Offset = default;
        useLogos.IsChecked = false;
        themeMusic.IsChecked = true;
        storeTags.IsChecked = false;
        rssArticles.IsChecked = false;
        var titleTheme = TitleAudio.Children.OfType<Button>().Single();
        var titleVolume = TitleAudio.Children.OfType<Slider>().Single();
        Require(titleVolume.Value == 30 && AutomationProperties.GetName(titleTheme) == "Turn theme music off",
            "The title bar did not reflect the saved theme music switch and default volume.");
        titleTheme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(themeMusic.IsChecked == false && !_store.Load().Preferences.PlayThemeMusic,
            "The title switch did not update Library settings.");
        titleTheme.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        titleVolume.Value = 41;
        Require(_store.Load().Preferences.ThemeMusicVolume == 41 && themeMusic.IsChecked == true,
            "The title audio controls did not persist their state.");
        var normalization = Setting<ToggleSwitch>("Volume normalisation");
        var loudness = Setting<Button>("Loudness");
        Require(!loudness.IsEffectivelyEnabled && AutomationProperties.GetHelpText(loudness) == "Current value Normal",
            "The loudness picker did not default to Normal with normalisation off.");
        normalization.IsChecked = true;
        await ChoosePreference(loudness, "Loud");
        Require(_store.Load().Preferences.ThemeMusicLoudness == "Loud", "Loudness did not persist.");
        await ChoosePreference(loudness, "Quiet");
        Require(_store.Load().Preferences.ThemeMusicLoudness == "Quiet", "Quiet loudness did not persist.");
        await ChoosePreference(loudness, "Normal");
        Require(_store.Load().Preferences.ThemeMusicLoudness == null, "Normal did not restore the default loudness.");
        var delay = Setting<NumericUpDown>("Start delay (ms)");
        var fadeIn = Setting<NumericUpDown>("Fade-in time (ms)");
        var fadeOut = Setting<NumericUpDown>("Fade-out time (ms)");
        Require(delay.Value == 1000 && fadeIn.Value == 350 && fadeOut.Value == 350,
            "The theme timing fields did not retain their prior defaults.");
        delay.Value = 0;
        fadeIn.Value = 125;
        fadeOut.Value = 275;
        var timings = _store.Load().Preferences;
        Require(timings.ThemeMusicStartDelay == 0 && timings.ThemeMusicFadeIn == 125 && timings.ThemeMusicFadeOut == 275,
            "The timing settings did not save the typed milliseconds.");
        var reverb = Setting<ToggleSwitch>("Reverberation");
        var visualizer = Setting<ToggleSwitch>("Backdrop visualiser");
        reverb.IsChecked = visualizer.IsChecked = true;
        var reverbStrength = Setting<Slider>("Reverb strength");
        var visualizerStrength = Setting<Slider>("Visualiser strength");
        reverbStrength.Value = 40;
        visualizerStrength.Value = 60;
        var effects = _store.Load().Preferences;
        Require(effects.EnableThemeMusicReverb && effects.EnableThemeMusicVisualizer &&
            effects.ThemeMusicReverbStrength == 40 && effects.ThemeMusicVisualizerStrength == 60,
            "The audio effects and strength controls did not persist.");
        var prefs = _store.Load().Preferences;
        Require(!prefs.UseGameLogos && prefs.PlayThemeMusic && !prefs.ShowStoreTags && !prefs.ShowRecentRss,
            "The library and Home preferences did not round-trip.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "library-settings.png"));
        var librarySize = (Width, Height);
        var tileCaption = Setting<ToggleSwitch>("Show playtime caption");
        var clearButton = Setting<Button>("Clear playtime data");
        var dateFormatPicker = Setting<Button>("Date format");
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(85);
            Require(clearButton.Parent is Grid row && clearButton.Content is SymbolIcon icon &&
                Math.Abs(clearButton.Bounds.Width - (icon.Bounds.Width + clearButton.Padding.Left + clearButton.Padding.Right +
                    clearButton.BorderThickness.Left + clearButton.BorderThickness.Right)) <= 1 &&
                Math.Abs(clearButton.Bounds.Right - row.Bounds.Width) <= 1,
                "Clear playtime did not use the compact, right-aligned symbolic delete button.");
            var deleteEdge = clearButton.TranslatePoint(new Point(clearButton.Bounds.Width, 0), PageBody)!.Value.X;
            var tracks = playtime.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Name is "OuterBorder" or "SwitchKnobBounds").ToArray();
            Require(tracks.Length == 2 && tracks.All(track =>
                Math.Abs(track.TranslatePoint(new Point(track.Bounds.Width, 0), PageBody)!.Value.X - deleteEdge) <= 1),
                $"The playtime toggle tracks did not align with the delete button at {size.Item1}px.");
            if (themeMusic.TranslatePoint(default, ContentScroll) is { } themePosition)
                ContentScroll.Offset = new Vector(0, Math.Max(0, ContentScroll.Offset.Y + themePosition.Y - 80));
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"library-theme-music-{size.Item1}.png"));
            visualizerStrength.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"library-audio-effects-{size.Item1}.png"));
            tileCaption.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"library-game-tiles-{size.Item1}.png"));
            Require(dateFormatPicker.Parent is Grid dateRow && dateFormatPicker.Bounds.Width is >= 112 and <= 136 &&
                Math.Abs(dateFormatPicker.Bounds.Right - dateRow.Bounds.Width) <= 1,
                "The Date format picker was not compact and right-aligned.");
            var dateMenu = PreferenceMenu(dateFormatPicker);
            dateFormatPicker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => dateMenu.IsOpen && dateMenu.RevealProgress == 1, "The Date format menu did not open.");
            dateMenu.UpdateLayout();
            CaptureControl(dateMenu, Path.Combine(Path.GetDirectoryName(preview)!, $"library-date-format-menu-{size.Item1}.png"));
            var dateMenuWidth = dateMenu.Bounds.Width / EffectiveInterfaceScale;
            Require(dateMenuWidth >= dateFormatPicker.Bounds.Width - 1 && dateMenuWidth <= 160 &&
                dateMenu.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(["Numeric", "Friendly"]),
                $"The Date format menu did not fit both choices at a compact width ({dateMenuWidth:0} DIP).");
            dateMenu.Close();
            await WaitFor(() => !dateMenu.IsOpen, "The Date format menu did not close.");
            ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y);
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"library-recently-played-{size.Item1}.png"));
            recentWindow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => recentMenu.IsOpen && recentMenu.RevealProgress == 1, "The Recently played window menu did not open.");
            var monthScroll = recentMenu.GetVisualDescendants().OfType<ScrollViewer>().Single();
            monthScroll.Offset = default;
            CaptureControl(recentMenu, Path.Combine(Path.GetDirectoryName(preview)!, $"library-recently-played-menu-{size.Item1}.png"));
            if (size.Item1 == 730)
            {
                monthScroll.Offset = new Vector(0, monthScroll.ScrollBarMaximum.Y);
                CaptureControl(recentMenu, Path.Combine(Path.GetDirectoryName(preview)!, "library-recently-played-menu-end-730.png"));
            }
            recentMenu.Close();
            await WaitFor(() => !recentMenu.IsOpen, "The Recently played window menu did not close.");
            ContentScroll.Offset = default;
        }
        (Width, Height) = librarySize;
        titleVolume.Value = 30;
        normalization.IsChecked = reverb.IsChecked = visualizer.IsChecked = false;
        reverbStrength.Value = 25;
        visualizerStrength.Value = 45;
        delay.Value = 1000;
        fadeIn.Value = fadeOut.Value = 350;
        useLogos.IsChecked = true;
        themeMusic.IsChecked = false;
        storeTags.IsChecked = true;
        rssArticles.IsChecked = true;
        Require(!_store.Load().Preferences.PlayThemeMusic, "Disabling theme music did not persist.");
        playtime.IsChecked = false;
        Require(_store.Load().Preferences.DisablePlaytimeTracking && !GameSortChoices().Contains(2), "Disabling playtime did not persist or hide its sort.");
        SelectGame(game);
        Require(!PlaytimeDetail.IsVisible, "Game details displayed playtime with tracking disabled.");
        await VerifyThemeMusicVisualiser(preview);
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        Setting<ToggleSwitch>("Track playtime").IsChecked = true;
        var archiveIndicator = Setting<ToggleSwitch>("Show archive indicator");
        var archiveFixture = new Game { Title = "Archived portrait", Archive = new GameArchiveRecord() };
        Require(archiveIndicator.IsChecked == true && BuildGameCard(archiveFixture).IsArchived,
            "The archive badge did not default on.");
        archiveIndicator.IsChecked = false;
        Require(!BuildGameCard(archiveFixture).IsArchived && archiveFixture.Archive != null,
            "Hiding the archive badge changed the archive or left the badge on.");
        archiveIndicator.IsChecked = true;
        var modIndicator = Setting<ToggleSwitch>("Show mod indicator");
        var tilePlaytime = Setting<ToggleSwitch>("Show playtime caption");
        var tileFixture = new Game { Title = "Modded portrait", IsModded = true, PlaySeconds = 120 };
        Require(BuildGameCard(tileFixture) is { ShowPlaytime: true, IsModded: true }, "Tile preferences did not default on.");
        modIndicator.IsChecked = tilePlaytime.IsChecked = false;
        var tilePreferences = _store.Load().Preferences;
        Require(tilePreferences.HideTileModIndicator && tilePreferences.HideTilePlaytime &&
            BuildGameCard(tileFixture) is { ShowPlaytime: false, IsModded: false }, "The tile controls did not apply and save.");
        modIndicator.IsChecked = tilePlaytime.IsChecked = true;

        await ChoosePreference(Setting<Button>("Date format"), "Friendly");
        var previousCulture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-GB");
            var date = new DateTime(DateTime.Now.Year, 11, 22, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            Require(_store.Load().Preferences.FriendlyLaunchDates && FormatLastLaunched(date) == "Nov. 22" &&
                FormatLastLaunched(date.AddYears(-1)) == $"Nov. 22, {DateTime.Now.Year - 1}" && FormatLastLaunched(null) == "Never",
                "The friendly date format did not preserve the month, date, and older year.");
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previousCulture; }
        await ChoosePreference(Setting<Button>("Date format"), "Numeric");
        var previousTimes = _library.Games.Select(entry => (Game: entry, entry.PlaySeconds)).ToArray();
        Setting<Button>("Clear playtime data").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(ActiveModDialog is { } clear && AutomationProperties.GetName(clear) == "Clear playtime data?",
            "Clearing playtime did not require confirmation.");
        DialogHost.DismissTop();
        Require(previousTimes.All(entry => entry.Game.PlaySeconds == entry.PlaySeconds), "Cancelling clear playtime changed history.");
        Setting<Button>("Clear playtime data").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Clear playtime"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => _store.Load().Games.All(entry => entry.PlaySeconds == 0), "Confirmed playtime clearing did not save.");
        foreach (var entry in previousTimes) entry.Game.PlaySeconds = entry.PlaySeconds;
        Require(Save(), "The verification fixture could not restore its history.");

        var version = UpdateFeed.CurrentVersion;
        var releaseTag = UpdateFeed.ReleaseTag(version);
        using var missingRelease = new HttpClient(new InstalledReleaseFixture(releaseTag, HttpStatusCode.NotFound));
        _releaseNotesRequest = LoadReleaseNotes(CancellationToken.None, missingRelease);
        Navigate(Page.About);
        await WaitFor(() => AboutText("Release notes are unavailable for this version."),
            "A missing release did not show the release-notes fallback.");
        var reports = Path.GetDirectoryName(preview)!;
        Capture(Path.Combine(reports, "about-release-unavailable.png"));

        Navigate(Page.Settings);
        using var mismatchedRelease = new HttpClient(new InstalledReleaseFixture("v99.2.0"));
        Require(await UpdateFeed.GetReleaseNotes(CancellationToken.None, mismatchedRelease) == null,
            "GitHub notes for another version were accepted as the installed release.");
        using var installedRelease = new HttpClient(new InstalledReleaseFixture(releaseTag));
        var pendingNotes = new TaskCompletionSource<RssBlock[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        _releaseNotesRequest = pendingNotes.Task;
        Navigate(Page.About);
        await WaitFor(() => AboutText("Loading release notes…"), "About did not show that release notes were loading.");
        pendingNotes.SetResult(await LoadReleaseNotes(CancellationToken.None, installedRelease));
        await WaitFor(() => AboutRuns().Any(run => run.Text == "Library and game details"),
            "The installed release notes did not render in About.");
        UpdateLayout();
        var about = PageBody.GetVisualDescendants().OfType<Control>().ToArray();
        Require(about.OfType<Button>().Any(button => Equals(button.Content, "Check for new updates")) &&
            about.OfType<TextBlock>().Any(text => text.Text == $"Version {UpdateFeed.DisplayVersion(version)} · Build {version}") &&
            about.OfType<TextBlock>().Any(text => text.Text == "Support on Ko-fi") &&
            about.OfType<TextBlock>().Any(text => text.Text == UsageDisclosure && Equals(text.Foreground, this.FindResource("LG.Neutral")) &&
                text.HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Center && text.TextAlignment == TextAlignment.Center &&
                !text.GetVisualAncestors().OfType<HeaderedContentControl>().Any()) &&
            Grid.GetColumn(SupportButton) > Grid.GetColumn(GameCount), "About or the status line was missing a requested detail.");
        var aboutSections = about.OfType<HeaderedContentControl>().ToArray();
        Require(aboutSections.Length == 4 && Equals(aboutSections[0].Header, "Version & Updates") &&
            aboutSections[1].Header is Grid && AboutText($"Release notes · {releaseTag}") && !about.OfType<TabControl>().Any(),
            "About did not show the installed version's release notes beneath the update controls.");
        Require(Equals(aboutSections[2].Header, "Third-party licences and attributions") &&
            Equals(aboutSections[3].Header, "LLM usage") &&
            about.OfType<Button>().Any(button => Equals(button.Content, "Data by RAWG")) &&
            about.OfType<TextBlock>().Any(label => label.Text?.Contains("OpenAI") == true),
            "About did not credit RAWG and disclose LLM usage without an API key.");
        var notices = LicenceNotices();
        Require(notices.Contains("Lucide.LICENSE.txt") && notices.Contains("Web.LICENSE.txt") &&
            notices.Contains("Markdig.LICENSE.txt") && notices.Contains("DirectML.Notices.txt") &&
            notices.Contains("SharpCompress.LICENSE.txt") && notices.Contains("ThemeAudio.LICENSE.txt"),
            "The notice export omitted embedded licences.");
        Require(HasReleaseLink(releaseTag) &&
            UpdateFeed.ReleasePage(version).AbsoluteUri == $"https://github.com/H4RL33/lg_launcher/releases/tag/{releaseTag}" &&
            AboutRuns().Any(run => run.FontWeight == FontWeight.Bold && run.Text == "Refresh from Steam") &&
            AboutRuns().Any(run => run.Text?.StartsWith("• ", StringComparison.Ordinal) == true),
            "About did not render the release notes as native rich text or link to the installed release.");
        VerifyReleaseTypography();
        Capture(Path.Combine(reports, "about.png"));
        var channel = Setting<Button>("Release channel");
        Require(AutomationProperties.GetHelpText(channel) == "Current value Stable" && !_store.Load().Preferences.UsePreviewUpdates,
            "About did not use the Stable channel for the existing profile.");
        await ChoosePreference(channel, "Next preview");
        Require(_store.Load().Preferences.UsePreviewUpdates, "Choosing Next did not save the channel.");
        await ChoosePreference(channel, "Hotfix");
        Require(_store.Load().Preferences.UpdateChannel == ReleaseChannel.Hotfix && !_store.Load().Preferences.UsePreviewUpdates,
            "Choosing Hotfix did not save the channel or clear the preview opt-in.");
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(85);
            Capture(Path.Combine(reports, $"about-release-channel-{size.Item1}.png"));
            var channelMenu = PreferenceMenu(channel);
            channel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => channelMenu.IsOpen && channelMenu.RevealProgress == 1, "The channel picker did not open.");
            VerifyMenuTheme(channelMenu, Path.Combine(reports, $"about-release-channel-menu-{size.Item1}.png"));
            channelMenu.Close();
            await WaitFor(() => !channelMenu.IsOpen, "The channel picker did not close.");
        }
        await ChoosePreference(channel, "Stable");
        Require(_store.Load().Preferences.UpdateChannel == ReleaseChannel.Stable, "Returning to Stable did not clear the Hotfix opt-in.");
        var newerVersion = new Version(version.Major, version.Minor, version.Build + 1);
        var newerTag = $"v{newerVersion}";
        var earlierResult = _updateResult;
        _updateResult = UpdateFeed.Read(JsonSerializer.Serialize(new { tag_name = newerTag, body = "### New in this release\n\n- **Managed mods** help set up OptiScaler and its dependencies on supported games." }), version);
        RefreshReleaseNotes();
        UpdateLayout();
        var tabs = PageBody.GetVisualDescendants().OfType<TabControl>().Single();
        Require(tabs.Items.OfType<TabItem>().Select(tab => tab.Header).SequenceEqual(["Current release", "Available release"]) &&
            tabs.SelectedIndex == 0 && HasReleaseLink(releaseTag), "About did not default to the installed release when a newer release was found.");
        VerifyReleaseTypography();
        var underlines = tabs.Items.OfType<TabItem>().Select(tab => tab.GetVisualDescendants().OfType<Border>()
            .Single(border => border.Name == "SelectionUnderline")).ToArray();
        Require(underlines[0].Opacity == 1 && underlines[1].Opacity == 0 &&
            Equals(underlines[0].Background, this.FindResource("LG.Accent")), "Only the selected release tab should have an accent underline.");
        var motionWasEnabled = Classes.Contains("lg-motion");
        try
        {
            Classes.Add("lg-motion");
            Require(underlines.All(line => line.Transitions?.Count == 1), "The tab underline did not receive its motion transition.");
            tabs.SelectedIndex = 1;
            await WaitFor(() => underlines[1].Opacity is > .01 and < .99, "The selected tab underline did not animate.");
            await WaitFor(() => underlines[0].Opacity == 0 && underlines[1].Opacity == 1, "The underline transition did not settle.");
            Classes.Remove("lg-motion");
            tabs.SelectedIndex = 0;
            Require(underlines[0].Opacity == 1 && underlines[1].Opacity == 0, "The underline did not change immediately with motion disabled.");
        }
        finally { Classes.Set("lg-motion", motionWasEnabled); }
        foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
        {
            Width = size.Width;
            Height = size.Height;
            await Task.Delay(100);
            tabs.SelectedIndex = size.Width == 730 ? 0 : 1;
            UpdateLayout();
            Require(tabs.SelectedIndex == 0 ? HasReleaseLink(releaseTag) && AboutRuns().Any(run => run.Text == "Library and game details") :
                HasReleaseLink(newerTag) && AboutRuns().Any(run => run.Text == "Managed mods"),
                "The selected release tab showed notes or a GitHub link for the wrong version.");
            Capture(Path.Combine(reports, $"about-release-notes-{size.Width}.png"));
            if (size.Width != 1230)
            {
                aboutSections[2].BringIntoView();
                await Task.Delay(250);
                Capture(Path.Combine(reports, $"about-credits-{size.Width}.png"));
                ContentScroll.ScrollToEnd();
                await Task.Delay(250);
                Capture(Path.Combine(reports, $"about-disclosure-{size.Width}.png"));
                ContentScroll.Offset = default;
            }
        }
        _updateResult = earlierResult;
        RefreshReleaseNotes();
        Width = windowSize.Width;
        Height = windowSize.Height;
        Navigate(Page.Appearance);
        UpdateLayout();

        T Setting<T>(string name) where T : Control => PageBody.GetVisualDescendants().OfType<T>()
            .Single(control => AutomationProperties.GetName(control) == name);
        bool AboutText(string value) => PageBody.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == value);
        bool HasReleaseLink(string tag) => PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .Select(section => section.Header).OfType<Grid>().SelectMany(header => header.Children.OfType<Button>()).Any(button =>
                button.IsEffectivelyVisible && Grid.GetColumn(button) == 1 && button.Content is SymbolIcon icon &&
                Equals(icon.Data, this.FindResource("LG.Icon.ExternalLink")) &&
                AutomationProperties.GetName(button) == $"View {tag} on GitHub" &&
                Equals(ToolTip.GetTip(button), $"View {tag} on GitHub"));
        IEnumerable<Run> AboutRuns() => PageBody.GetVisualDescendants().OfType<SelectableTextBlock>()
            .SelectMany(paragraph => paragraph.Inlines!.OfType<Run>());
        void VerifyReleaseTypography()
        {
            var body = AboutRuns().Single(run => run.Text?.Contains("retries metadata and artwork", StringComparison.Ordinal) == true);
            var heading = AboutRuns().Single(run => run.Text == "Library and game details");
            Require(body.FontWeight == FontWeight.Normal && body.FontFamily == FontFamily && heading.FontWeight == FontWeight.SemiBold,
                $"Release note typography was {body.FontFamily.Name} {body.FontWeight} for body text and {heading.FontWeight} for the heading.");
        }
    }

    internal async Task VerifyAudioControls(string preview)
    {
        var root = Path.GetDirectoryName(preview)!;
        var volume = TitleAudio.Children.OfType<Slider>().Single();
        var classes = (IPseudoClasses)volume.Classes;
        UpdateLayout();
        var thumb = volume.GetVisualDescendants().OfType<Thumb>().Single();
        SetArtworkPalette(Colors.Orange);
        CheckAccent(preview);
        classes.Add(":pointerover");
        CheckAccent(Path.Combine(root, "volume-hover.png"));
        SetArtworkPalette(Colors.SpringGreen);
        classes.Add(":pressed");
        CheckAccent(Path.Combine(root, "volume-pressed.png"));
        classes.Remove(":pressed");
        classes.Remove(":pointerover");

        SelectGame(_library.Games.First());
        await WaitFor(() => _artwork.Picture != null && _detailsRequest == null, "The visualiser fixture did not load.");
        Require(VisualizerBrightness(0, 1) == 0 && VisualizerBrightness(.2, 0) == 0 &&
            Math.Abs(VisualizerBrightness(.1, 1) - .28) < .001 && VisualizerBrightness(1, 1) == .70,
            "The visualiser lost its volume response or intensity cap.");
        using var ramp = new SKBitmap(4, 1);
        ramp.SetPixel(0, 0, SKColors.Black);
        ramp.SetPixel(1, 0, SKColors.Gray);
        ramp.SetPixel(2, 0, SKColors.LightGray);
        ramp.SetPixel(3, 0, SKColors.Transparent);
        using var source = ramp.ToShader();
        using var shader = ArtworkDepthFrame.HighlightShader(source, .70);
        using var output = new SKBitmap(4, 1);
        output.Erase(SKColors.Transparent);
        using var canvas = new SKCanvas(output);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawPaint(paint);
        Require(output.GetPixel(0, 0) == SKColors.Black && output.GetPixel(1, 0) == SKColors.Gray &&
            output.GetPixel(2, 0).Red > 230 && output.GetPixel(3, 0).Alpha == 0,
            "The visualiser must lift highlights while preserving shadows, midtones and transparency.");
        Capture(Path.Combine(root, "visualiser-idle.png"));
        _artwork.HighlightStrength = VisualizerBrightness(.1, 1);
        await Task.Delay(100);
        Capture(Path.Combine(root, "visualiser.png"));
        RefreshThemeVisualizer();
        Require(_artwork.HighlightStrength == 0, "An idle visualiser left the artwork brightened.");

        void CheckAccent(string path)
        {
            UpdateLayout();
            CaptureControl(TitleAudio, path);
            using var bitmap = SKBitmap.Decode(path);
            var center = thumb.TranslatePoint(new Rect(thumb.Bounds.Size).Center, TitleAudio)!.Value;
            var expected = ((ISolidColorBrush)this.FindResource("LG.Accent")!).Color;
            foreach (var offset in new[] { 0, -10 })
            {
                var actual = bitmap.GetPixel((int)center.X + offset, (int)center.Y);
                Require(Math.Abs(actual.Red - expected.R) + Math.Abs(actual.Green - expected.G) +
                    Math.Abs(actual.Blue - expected.B) < 6, $"The volume accent changed at {offset} in {path}.");
            }
        }
    }

    private async Task VerifyTitleAudioLayout(string preview)
    {
        var originalSize = (Width, Height);
        var volume = TitleAudio.Children.OfType<Slider>().Single();
        var speaker = (SymbolIcon)TitleAudio.Children.OfType<Button>().Single().Content!;
        try
        {
            foreach (var width in new[] { 730, 1230, 1600 })
            {
                Width = width;
                await Task.Delay(65);
                UpdateLayout();
                var thumb = volume.GetVisualDescendants().OfType<Thumb>().Single();
                var thumbCenter = thumb.TranslatePoint(new Rect(thumb.Bounds.Size).Center, TitleAudio);
                var speakerCenter = speaker.TranslatePoint(new Rect(speaker.Bounds.Size).Center, TitleAudio);
                CaptureControl(TitleAudio, Path.Combine(Path.GetDirectoryName(preview)!, $"title-audio-{width}.png"));
                Require(thumb.Bounds.Width is >= 9 and <= 11 && thumb.Bounds.Height is >= 9 and <= 11 &&
                    thumbCenter is { } thumbPoint && speakerCenter is { } speakerPoint && Math.Abs(thumbPoint.Y - speakerPoint.Y) <= 1,
                    $"The title-bar thumb at {width} DIPs was {thumb.Bounds.Size}, centred at {thumbCenter}, against speaker {speakerCenter}.");
            }
        }
        finally
        {
            (Width, Height) = originalSize;
            UpdateLayout();
        }
    }

    private async Task VerifyThemeMusicVisualiser(string preview)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var devices = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        if (!devices.HasDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia)) return;

        var prefs = _library.Preferences;
        var previous = (prefs.EnableThemeMusicVisualizer, prefs.ThemeMusicVisualizerStrength, prefs.ReduceMotion);
        var size = (Width, Height);
        try
        {
            prefs.EnableThemeMusicVisualizer = true;
            prefs.ThemeMusicVisualizerStrength = 100;
            prefs.ReduceMotion = false;
            _themeMusic.Configure(.12f, false, 0, fadeInMilliseconds: 0);
            var sample = Path.Combine(Program.DataDirectory, "theme-audio-samples", "tone.mp3");
            Require(PlayThemeMusic(sample), "The fixture could not play the visualiser sample.");
            await WaitFor(() => _artwork.HighlightStrength > .003, "The backdrop did not respond to theme audio.");
            foreach (var width in new[] { 730, 1230, 1600 })
            {
                Width = width;
                await Task.Delay(50);
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"game-audio-visualiser-{width}.png"));
            }
            prefs.ReduceMotion = true;
            RefreshThemeVisualizer();
            Require(_artwork.HighlightStrength == 0, "Reduce Motion did not suppress the backdrop visualiser.");
        }
        finally
        {
            (Width, Height) = size;
            (prefs.EnableThemeMusicVisualizer, prefs.ThemeMusicVisualizerStrength, prefs.ReduceMotion) = previous;
            StopThemeMusic();
            ConfigureThemeAudio();
        }
    }

    private async Task VerifyGameTileLayout(Game game, string preview)
    {
        var librarySize = (Width, Height);
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        var layoutPicker = Picker("Minimum width");
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(40);
            layoutPicker.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"library-game-tile-layout-{size.Item1}.png"));
        }
        (Width, Height) = librarySize;

        var columns = Picker("Columns");
        columns.BringIntoView();
        UpdateLayout();
        var minimumWidth = Picker("Minimum width");
        Require(AutomationProperties.GetHelpText(columns) == "Current value 6" && GameTileColumns == 6,
            "Existing profiles did not default to six game tile columns.");
        Require(AutomationProperties.GetHelpText(minimumWidth) == "Current value 120 px" && GameTileMinimumWidth == 120,
            "Existing profiles did not default to a 120 px minimum tile width.");
        await ChoosePreference(columns, "10");
        minimumWidth.BringIntoView();
        UpdateLayout();
        await ChoosePreference(minimumWidth, "32 px");
        var saved = _store.Load().Preferences;
        Require(saved is { TileColumns: 10, TileMinimumWidth: 32, CollectionTileColumns: null, CollectionTileMinimumWidth: null },
            "Changing the game tile layout did not save both preferences independently of collection tiles.");
        var collection = _library.Collections.First(candidate => candidate.Includes(game));
        (Width, Height) = (730, 510);
        Navigate(Page.Collections, collection);
        UpdateLayout();
        var members = _cardGrid;
        Require(members is { Columns: 10 } && Math.Abs(members.Bounds.Width - PageBody.Bounds.Width) <= 1,
            "Collection members did not fill the available space with ten columns.");
        var playedTile = members!.Children.OfType<Border>().Select(host => host.Child).OfType<GameCard>().First(card => card.ShowPlaytime);
        var caption = playedTile.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PlaytimePill");
        Require(caption.Bounds.Width > 0 && caption.Bounds.Width <= playedTile.Bounds.Width,
            "A dense game tile's playtime caption overflowed the tile.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "collection-game-columns-10-730.png"));
        Navigate(Page.Home);
        UpdateLayout();
        var homeLibrary = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
        homeLibrary.BringIntoView();
        await WaitFor(() => homeLibrary.GetVisualDescendants().OfType<UniformGrid>().Any(grid => grid.Columns == 10),
            "The Home Library did not use the saved game column count.");
        (Width, Height) = librarySize;
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        minimumWidth = Picker("Minimum width");
        minimumWidth.BringIntoView();
        UpdateLayout();
        await ChoosePreference(minimumWidth, "160 px");
        for (var count = 2; count <= 10; count++)
        {
            var threshold = count * 160 + (count - 1) * GameTileColumnSpacing;
            Require(FittingGameTileColumns(threshold - 1) == count - 1 && FittingGameTileColumns(threshold) == count,
                $"Tile sizing skipped the {count}-column threshold.");
        }
        (Width, Height) = (730, 510);
        Navigate(Page.Collections, collection);
        await WaitFor(() => _cardGrid?.Columns == 2, "The narrow collection did not reduce columns at the higher minimum tile width.");
        (Width, Height) = librarySize;
        await WaitFor(() => _cardGrid?.Columns > 2, "The collection did not restore columns at the wider size.");
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        await ChoosePreference(Picker("Columns"), "6");
        await ChoosePreference(Picker("Minimum width"), "120 px");
        Require(_store.Load().Preferences is { TileColumns: null, TileMinimumWidth: null }, "Restoring default tile settings did not persist.");
        Navigate(Page.Home);

        Button Picker(string name) => PageBody.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == name);
    }

    private async Task VerifyCollectionTileLayout(string preview)
    {
        var previousSize = (Width, Height);
        var captures = Path.GetDirectoryName(preview)!;
        var sizes = new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) }
            .Select(size => FitVerificationWindow(size.Width, size.Height)).Distinct().ToArray();
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        var columns = Picker("Collection tile columns");
        var minimumWidth = Picker("Collection tile minimum width");
        Require(AutomationProperties.GetHelpText(columns) == "Current value 10" &&
            AutomationProperties.GetHelpText(minimumWidth) == "Current value 162 px",
            "An existing profile did not show the default collection tile settings.");
        foreach (var size in sizes)
        {
            await Resize(size);
            minimumWidth.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(captures, $"library-collection-tile-layout-{size.Width}.png"));
            var menu = PreferenceMenu(columns);
            columns.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => menu.IsOpen && menu.RevealProgress == 1, "The collection columns picker did not open.");
            CaptureControl(menu, Path.Combine(captures, $"library-collection-tile-columns-menu-{size.Width}.png"));
            menu.Close();
            await WaitFor(() => !menu.IsOpen, "The collection columns picker did not close.");
        }

        await ChoosePreference(minimumWidth, "120 px");
        Navigate(Page.Collections);
        await Resize(sizes[0]);
        var dense = PageBody.Children.OfType<CollectionBrowseGrid>().Single();
        Require(dense.Children.OfType<Border>().Select(host => host.Child).OfType<CollectionCard>()
            .All(card => card.Bounds.Width >= 119 && card.GetVisualDescendants().OfType<StackPanel>()
                .Any(caption => caption.Name == "CollectionCaption" && caption.Bounds.Bottom < card.Bounds.Height)),
            "The smallest Collection Tiles preset did not leave room for captions.");
        Capture(Path.Combine(captures, "collection-minimum-width.png"));
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        columns = Picker("Collection tile columns");
        minimumWidth = Picker("Collection tile minimum width");
        await ChoosePreference(columns, "3");
        await ChoosePreference(minimumWidth, "224 px");
        var saved = _store.Load().Preferences;
        Require(saved is { CollectionTileColumns: 3, CollectionTileMinimumWidth: 224, TileColumns: null, TileMinimumWidth: null },
            "Changing the collection tile layout did not save both preferences independently of game tiles.");
        Navigate(Page.Collections);
        UpdateLayout();
        var grid = PageBody.Children.OfType<CollectionBrowseGrid>().Single();
        var cards = grid.Children.OfType<Border>().Select(host => host.Child).OfType<CollectionCard>().ToArray();
        foreach (var size in sizes)
        {
            await Resize(size);
            await WaitFor(() =>
            {
                var expectedColumns = Enumerable.Range(1, 3).Last(count => count == 1 ||
                    224 * count + grid.ColumnSpacing * (count - 1) <= grid.Bounds.Width);
                return grid.Columns == expectedColumns && cards.All(card => card.Bounds.Height > 0 &&
                    Math.Abs(card.Bounds.Width / card.Bounds.Height - 5d / 4) < .01);
            }, $"The configured collection tiles did not fit at {size.Width} DIP while keeping their aspect ratio.");
            Capture(Path.Combine(captures, $"collection-configured-layout-{size.Width}.png"));
        }

        (Width, Height) = previousSize;
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        await ChoosePreference(Picker("Collection tile columns"), "10");
        await ChoosePreference(Picker("Collection tile minimum width"), "162 px");
        Require(_store.Load().Preferences is { CollectionTileColumns: null, CollectionTileMinimumWidth: null },
            "Restoring the default collection tile settings did not persist.");
        Navigate(Page.Home);

        Button Picker(string name) => PageBody.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == name);

        async Task Resize((int Width, int Height) size)
        {
            (Width, Height) = size;
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3,
                $"The collection layout fixture window did not reach {size.Width} DIP.");
            UpdateLayout();
        }
    }

    private async Task VerifyDepthPreferences(ToggleSwitch artworkDepth, string preview)
    {
        var reconstruction = PageBody.GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle =>
            AutomationProperties.GetName(toggle) == "Background Reconstruction");
        Require(!reconstruction.IsEffectivelyEnabled && reconstruction.IsChecked != true &&
            !_store.Load().Preferences.ReconstructArtworkBackground, "Background reconstruction was not opt-in.");
        Require(artworkDepth.IsChecked != true && !_store.Load().Preferences.EnableArtworkDepth,
            "Depth Parallax was enabled without opt-in.");
        if (ArtworkDepthOverride() == null)
        {
            artworkDepth.IsChecked = true;
            Require(_store.Load().Preferences.EnableArtworkDepth, "The Depth Parallax opt-in was not saved.");
            Require(reconstruction.IsEffectivelyEnabled, "Depth Parallax did not enable reconstruction.");
            reconstruction.IsChecked = true;
            Require(_store.Load().Preferences.ReconstructArtworkBackground, "Reconstruction was not saved.");
            var artworkDepthSize = (Width, Height);
            var depthCaptures = Path.GetDirectoryName(preview)!;
            foreach (var (width, height) in new[] { (730, 540), (1230, 805), (1600, 900) })
            {
                (Width, Height) = (width, height);
                await Task.Delay(200);
                ((Control)artworkDepth.Parent!).BringIntoView();
                UpdateLayout();
                ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y);
                UpdateLayout();
                Capture(Path.Combine(depthCaptures, $"appearance-depth-{width}.png"));
            }
            (Width, Height) = artworkDepthSize;
            await Task.Delay(200);
            artworkDepth.IsChecked = false;
            Require(!reconstruction.IsEffectivelyEnabled && _store.Load().Preferences.ReconstructArtworkBackground,
                "Disabling Depth Parallax lost the reconstruction preference.");
            ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y);
            await Task.Delay(250);
            Capture(Path.Combine(depthCaptures, "appearance-depth-disabled.png"));
            artworkDepth.IsChecked = true;
            reconstruction.IsChecked = false;
            artworkDepth.IsChecked = false;
        }
    }

    internal async Task VerifyAppearanceOptions(string preview)
    {
        var folder = Path.GetDirectoryName(preview)!;
        var prefs = _library.Preferences;
        (Width, Height) = (730, 560);
        prefs.WidgetRadius = 20;
        ApplyWidgetTheme();
        Navigate(Page.Appearance);
        UpdateLayout();
        var artworkDepth = PageBody.GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle =>
            AutomationProperties.GetName(toggle) == "Depth Parallax");
        await VerifyDepthPreferences(artworkDepth, preview);
        Button Picker(string name) => PageBody.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == name);
        async Task ShowPicker(string name, string file)
        {
            var picker = Picker(name);
            picker.BringIntoView();
            await Task.Delay(150);
            var menu = PreferenceMenu(picker);
            picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => menu.IsOpen && menu.RevealProgress == 1, "Picker failed to open.");
            if (name == "Interface font")
            {
                menu.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = "Arial" });
                Require(menu.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Arial" && label.FontFamily.Name == "Arial"),
                    "The font choices inherited the interface font.");
            }
            await Task.Delay(220);
            CaptureControl(menu, Path.Combine(folder, file));
            menu.Close();
            await WaitFor(() => !menu.IsOpen, "Picker failed to close.");
        }
        await ShowPicker("Interface font", "font-preview.png");
        prefs.WidgetRadius = 4;
        ApplyWidgetTheme();
        await ShowPicker("Colourway", "families.png");
        await ChoosePreference(Picker("Colourway"), "Everforest");
        await ShowPicker("Colourway variant", "variants.png");
        await ChoosePreference(Picker("Colourway variant"), "Light Hard");
        Require(_store.Load().Preferences.Colourway == "Everforest Light Hard", "The selected variant did not persist.");
        Capture(preview);
        await ChoosePreference(Picker("Colourway"), "Nord");
        Require(!PageBody.GetVisualDescendants().OfType<Button>().Any(item =>
            AutomationProperties.GetName(item) == "Colourway variant"), "A single palette retained the variant picker.");
        prefs.WidgetRadius = null;
        await ChoosePreference(Picker("Colourway"), "Fluent / Mica");
        await Task.Delay(250);
        CaptureFluent("dark", "#60CDFF");
        await ChoosePreference(Picker("Colourway variant"), "Light");
        await Task.Delay(250);
        CaptureFluent("light", "#005FB8");

        void CaptureFluent(string theme, string accent)
        {
            Require(BuiltInAccentColour == Color.Parse(accent) && PageTitle.FontWeight == FontWeight.SemiBold &&
                Equals(Picker("Colourway").Background, this.FindResource("LG.SurfaceRaised")),
                $"Fluent {theme} did not apply the title, accent and elevated control fill.");
            // Offscreen renders cannot capture the desktop compositor behind the window.
            var material = Background;
            try
            {
                Background = TransparencyBackgroundFallback;
                Capture(Path.Combine(folder, $"mica-{theme}.png"));
            }
            finally { Background = material; }
        }
        prefs.DisableTranslucency = true;
        ApplyTranslucency();
        Require(Background is ISolidColorBrush { Color.A: 255 } && MainArea.Background is ISolidColorBrush { Color.A: 255 },
            "Fluent did not respect disabled translucency.");
        foreach (var palette in Colourways)
        {
            prefs.Colourway = palette.Name;
            ApplyColourway();
            Require(ActiveColourway == palette && ArtworkAccent.Contrast(Color.Parse(palette.Text), Color.Parse(palette.Surface)) >= 4.5,
                $"Palette lookup or contrast failed for {palette.Name}.");
        }
        prefs.Colourway = "Tokyo Night";
        prefs.DisableTranslucency = false;
        prefs.WidgetRadius = 20;
        ApplyTranslucency();
        ApplyColourway();
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        const string recent = "Recently played window";
        Require(AutomationProperties.GetHelpText(Picker(recent)) == "Current value 2 weeks" &&
            PreferenceMenu(Picker(recent)).Items.OfType<MenuItem>().Select(item => item.Header)
                .SequenceEqual(["7 days", "2 weeks", "1 month", "3 months", "6 months", "1 year"]), "Wrong recent windows.");
        await ShowPicker(recent, "recent.png");
        await ChoosePreference(Picker(recent), "7 days");
        Require(_store.Load().Preferences.RecentlyPlayedWindow == (7, 0), "Seven days was not saved.");
        await ChoosePreference(Picker(recent), "2 weeks");
        Require(_store.Load().Preferences.RecentlyPlayedWindow == (14, 0), "The default was not restored.");
        Classes.Add("lg-motion");
        using var fixture = new CommunityFixture(620);
        using var client = new SocialAccountsClient(new Uri("https://community.fixture/"), fixture);
        _socialAccounts = client;
        SetSocialSession(new SocialSession { AccessToken = new string('a', 64), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) }, remember: false);
        SetSocialProfile(new SocialProfile("Fixture", "", "794835217", new EntityTagHeaderValue("\"fixture\"")), null);
        UpdateLayout();
        OpenSocialMenu();
        var account = (FrostedContextMenu)SocialProfileButton.ContextMenu!;
        await WaitFor(() => account.IsOpen && account.RevealProgress == 1, "Account menu failed to open.");
        var items = account.Items.OfType<MenuItem>().ToArray();
        VerifyMenuInsets(account, items, 5);
        var face = items[0].GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_LayoutRoot");
        var viewport = account.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "MenuViewport");
        Require(viewport.CornerRadius == new CornerRadius(15) &&
            face.CornerRadius == new CornerRadius(Math.Min(20, face.Bounds.Height / 2)) &&
            face.Transitions?.OfType<BrushTransition>().Any() == true,
            $"The menu did not adopt the configured radius and fade. Radius {face.CornerRadius}, transitions {face.Transitions?.Count}.");
        account.SelectedItem = items[0];
        await Task.Delay(210);
        CaptureControl(account, Path.Combine(folder, "account-top.png"));
        account.SelectedItem = items[^1];
        await Task.Delay(45);
        CaptureControl(account, Path.Combine(folder, "account-fade.png"));
        await Task.Delay(180);
        CaptureControl(account, Path.Combine(folder, "account-bottom.png"));
        account.Close();
        await WaitFor(() => !account.IsOpen, "Account menu failed to close.");
        SetSocialSession(null, remember: false);
        _socialAccounts = null;
        var sidebar = LibraryGames.GetVisualDescendants().OfType<ListBoxItem>().First();
        var presenter = sidebar.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
        Require(presenter.Transitions?.OfType<BrushTransition>().Any() == true, "Sidebar fade missing.");
        LibraryGames.SelectedIndex = 0;
        await Task.Delay(200);
        Require(presenter.Background is ISolidColorBrush { Color.A: 255 }, "Sidebar selection did not finish fading in.");
        LibraryGames.SelectedIndex = 1;
        await Task.Delay(45);
        CaptureControl(LibraryGames, Path.Combine(folder, "sidebar-fade.png"));
        await Task.Delay(180);
        prefs.ReduceMotion = true;
        ApplyMotionPreference();
        Require(presenter.Transitions?.OfType<BrushTransition>().Any() != true, "Reduced motion retained row transitions.");
    }

    private async Task VerifyColourwaysAndWidgets(string preview)
    {
        var folder = Path.GetDirectoryName(preview)!;
        var previousSize = (Width, Height);
        Navigate(Page.Appearance);
        UpdateLayout();
        var picker = Setting<Button>("Colourway");
        foreach (var palette in Colourways.DistinctBy(item => item.Family).Skip(1))
        {
            await ChoosePreference(picker, palette.Family);
            Require(this.FindResource("LG.Canvas") is ISolidColorBrush background && background.Color == Color.Parse(palette.Canvas) &&
                MainArea.Background is ISolidColorBrush canvas && (palette.Fluent || canvas.Color == background.Color) &&
                this.FindResource("LG.ArtworkFallback") is ISolidColorBrush &&
                ((ISolidColorBrush)this.FindResource("LG.AccentFill")!).Color == (DefaultAccentColour ?? BuiltInAccentColour) &&
                _store.Load().Preferences.Colourway == palette.Name, $"Changing to {palette.Name} did not apply and save its surface palette.");
            Capture(Path.Combine(folder, $"colourway-{palette.Name.Replace(" / ", "-").Replace(' ', '-').ToLowerInvariant()}.png"));
        }
        Navigate(Page.Widgets);
        UpdateLayout();
        Require(AutomationProperties.GetHelpText(Setting<Button>("Corner radius")) == "Current value 4 px" &&
            AutomationProperties.GetHelpText(Setting<Button>("Shadow strength")) == "Current value 100%",
            "Widget Customisation did not show the default radius and shadow strength.");
        await ChoosePreference(Setting<Button>("Corner radius"), "8 px");
        await ChoosePreference(Setting<Button>("Shadow strength"), "Off");
        Require(this.FindResource("LG.PanelRadius") is CornerRadius radius && radius == new CornerRadius(8) &&
            this.FindResource("LG.ModalShadow") is BoxShadows shadow && shadow.Equals(default(BoxShadows)) &&
            _store.Load().Preferences.WidgetRadius == 8 && _store.Load().Preferences.WidgetShadowStrength == 0,
            "Widget preferences did not apply to shared resources or persist.");
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(85);
            Capture(Path.Combine(folder, $"widget-customisation-{size.Item1}.png"));
        }
        (Width, Height) = previousSize;
        await ChoosePreference(Setting<Button>("Corner radius"), "Theme radii");
        Require(Equals(this.FindResource("LG.PanelRadius"), new CornerRadius(12)) &&
            _store.Load().Preferences.WidgetRadius == -1, "The original per-widget radii did not apply and persist.");
        await ChoosePreference(Setting<Button>("Corner radius"), "4 px");
        await ChoosePreference(Setting<Button>("Shadow strength"), "100%");
        Navigate(Page.Appearance);
        UpdateLayout();
        await ChoosePreference(Setting<Button>("Colourway"), "Classic");
        Require(MainArea.Background is RadialGradientBrush &&
            this.FindResource("LG.ArtworkFallback") is LinearGradientBrush && _store.Load().Preferences.Colourway == "Classic",
            "Classic did not restore or save its directional lighting.");
        Capture(Path.Combine(folder, "colourway-classic.png"));
        await ChoosePreference(Setting<Button>("Colourway"), "Tokyo Night");

        T Setting<T>(string name) where T : Control => PageBody.GetVisualDescendants().OfType<T>()
            .Single(control => AutomationProperties.GetName(control) == name);
    }

    private async Task VerifyArtworkAccent(string preview)
    {
        var folder = Path.GetDirectoryName(preview)!;
        var cool = SampleGame("Teal artwork", new SKColor(16, 136, 119));
        var warm = SampleGame("Gold artwork", new SKColor(199, 118, 23));
        var dark = SampleGame("Blue artwork", new SKColor(32, 70, 161));
        var red = SampleGame("Red artwork", new SKColor(191, 38, 31), colouredDetail: false);
        var neutral = SampleGame("Greyscale artwork", new SKColor(100, 100, 100), colouredDetail: false);
        var missing = new Game { Title = "No artwork", Path = Path.Combine(Program.DataDirectory, "missing-artwork.exe") };
        var fixtures = new[] { cool, warm, dark, red, neutral, missing };
        _library.Games.AddRange(fixtures);
        var windowSize = (Width, Height);
        try
        {
            var defaultAccent = Accent();
            Require(ReadToggle().IsChecked == true, "A profile without the artwork-accent setting did not default to enabled.");
            foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
            {
                Width = size.Width;
                Height = size.Height;
                await Task.Delay(40);
                Capture(Path.Combine(folder, $"appearance-artwork-accent-{size.Width}.png"));
            }

            var teal = await Open(cool);
            Require(teal != defaultAccent && teal.G > teal.R && teal.B > teal.R &&
                PlayGame.Background is ISolidColorBrush fill && fill.Color == teal,
                "The primary button did not use the game's dominant artwork colour.");
            CheckTextContrast(teal, Colors.Black);
            foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
            {
                Width = size.Width;
                Height = size.Height;
                await Task.Delay(40);
                Capture(Path.Combine(folder, $"game-artwork-accent-{size.Width}.png"));
            }

            var gold = await Open(warm);
            Require(gold != teal && gold.R > gold.G && gold.G > gold.B, "A second game's artwork did not replace the previous accent.");
            Require(ArtworkAccent.Contrast(SidebarSelection(), ((ISolidColorBrush)this.FindResource("LG.Text")!).Color) >= 4.5,
                "The selected library row lost text contrast on warm artwork.");
            var blue = await Open(dark);
            Require(blue.B > blue.R && blue.B > blue.G, "Dark blue artwork did not supply a blue accent.");
            CheckTextContrast(blue, Colors.White);
            Capture(Path.Combine(folder, "game-artwork-accent-light-text.png"));
            await VerifyAccentTransition(teal, blue);
            SelectGame(red);
            Require(Accent() != defaultAccent && (_detailsRequest == null || Accent() == blue),
                "The temporary artwork gap flashed the default accent while changing games.");
            await WaitFor(() => _detailsRequest == null, "The red artwork fixture did not finish loading.");
            foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
            {
                Width = size.Width;
                Height = size.Height;
                await Task.Delay(40);
                CheckRedSidebar();
                Capture(Path.Combine(folder, $"sidebar-red-accent-{size.Width}.png"));
            }
            var previousTranslucency = _library.Preferences.DisableTranslucency;
            try
            {
                _library.Preferences.DisableTranslucency = true;
                ApplyTranslucency();
                CheckRedSidebar();
                Capture(Path.Combine(folder, "sidebar-red-accent-opaque.png"));
            }
            finally
            {
                _library.Preferences.DisableTranslucency = previousTranslucency;
                ApplyTranslucency();
            }
            Require(await Open(neutral) == defaultAccent && await Open(missing) == defaultAccent,
                "Neutral or missing artwork did not restore the default accent.");
            await Open(warm);
            SelectGame(red);
            Navigate(Page.Home);
            Require(Accent() == defaultAccent, "Leaving game details did not restore the default accent immediately.");
            await WaitFor(() => _detailsRequest == null, "The abandoned artwork request did not finish cancelling.");
            Require(Accent() == defaultAccent, "Navigating away allowed an artwork request to tint the Home view.");

            Navigate(Page.Appearance);
            ReadToggle().IsChecked = false;
            Require(_store.Load().Preferences.DisableArtworkAccent && await Open(cool) == defaultAccent,
                "Disabling the artwork accent did not persist and restore the default accent on game details.");
            Navigate(Page.Appearance);
            Require(Accent() == defaultAccent && ReadToggle().IsChecked == false, "Appearance did not restore the default accent and saved toggle.");
            ReadToggle().IsChecked = true;
            Require(!_store.Load().Preferences.DisableArtworkAccent && await Open(cool) == teal, "Re-enabling the artwork accent did not restore the game colour.");
            await VerifyDefaultAccentColour(defaultAccent, teal);
        }
        finally
        {
            foreach (var fixture in fixtures) _library.Games.Remove(fixture);
            (Width, Height) = windowSize;
            Navigate(Page.Appearance);
            Require(Save(), "Could not remove the artwork accent fixtures from the test profile.");
        }

        Color Accent() => ((ISolidColorBrush)this.FindResource("LG.AccentFill")!).Color;

        async Task VerifyDefaultAccentColour(Color defaultAccent, Color teal)
        {
            Navigate(Page.Appearance);
            var defaultForeground = ((ISolidColorBrush)this.FindResource("LG.OnAccent")!).Color;
            var defaultSelection = ((ISolidColorBrush)this.FindResource("LG.Selection")!).Color;
            var defaultSwitchTrack = ((ISolidColorBrush)ArtworkSwitchTrack().Background!).Color;
            var picker = OpenAccentPicker();
            foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
            {
                Width = size.Width;
                Height = size.Height;
                await Task.Delay(40);
                var defaultPreset = picker.GetVisualDescendants().OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == "Default");
                var swatch = picker.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "HexColourPreview");
                Require(defaultPreset.Content is Border && swatch.Bounds.Height > 0 &&
                    Math.Abs(swatch.Bounds.Width - picker.HexField.Bounds.Height) < 1 &&
                    Math.Abs(swatch.Bounds.Height - picker.HexField.Bounds.Height) < 1,
                    "The default preset did not match other swatches or the hex preview did not fit the field.");
                Capture(Path.Combine(folder, $"default-accent-picker-{size.Width}.png"));
            }

            picker.HexField.Text = "#123";
            PressDialogButton("Apply");
            Require(DialogHost.HasModal && Accent() == defaultAccent && _store.Load().Preferences.DefaultAccentColour == null &&
                !picker.GetVisualDescendants().OfType<Button>().Any(button => button.Classes.Contains("selected")),
                "Invalid hex input kept a selected preset, changed the default accent, or dismissed the picker.");
            Capture(Path.Combine(folder, "default-accent-picker-invalid.png"));
            picker.HexField.Text = "#123456";
            PressDialogButton("Cancel");
            Require(!DialogHost.HasModal && Accent() == defaultAccent && _store.Load().Preferences.DefaultAccentColour == null,
                "Cancelling the colour picker changed the default accent.");

            picker = OpenAccentPicker();
            picker.HexField.Text = "31415d";
            PressDialogButton("Apply");
            var custom = Color.FromRgb(49, 65, 93);
            Require(!DialogHost.HasModal && Accent() == custom && _store.Load().Preferences.DefaultAccentColour == "#31415D",
                "Applying a custom colour did not update and persist the palette.");
            var track = ((ISolidColorBrush)ArtworkSwitchTrack().Background!).Color;
            var knob = (ISolidColorBrush)ReadToggle().GetVisualDescendants().OfType<Ellipse>().Single(part => part.Name == "SwitchKnobOn").Fill!;
            Require(track != defaultSwitchTrack && track.B > track.R && ArtworkAccent.Contrast(track, knob.Color) >= 4.5,
                "Enabled switches did not adopt a legible custom accent.");
            Capture(Path.Combine(folder, "appearance-custom-accent.png"));
            var splash = CreateSplash();
            try
            {
                splash.Show();
                splash.ShowProgress(60, "Loading library");
                Require(splash.FindControl<ProgressBar>("SplashProgress")?.Foreground is ISolidColorBrush indicator &&
                    indicator.Color == ArtworkAccent.ForDarkSurface(custom), "The splash did not use the custom accent.");
                CaptureControl(splash, Path.Combine(folder, "splash-custom-accent.png"));
            }
            finally
            {
                splash.Close();
            }
            Navigate(Page.Home);
            Require(Accent() == custom,
                "The default accent was not applied outside Appearance.");
            Require(await Open(cool) == teal && await Open(neutral) == custom && await Open(missing) == custom,
                "Artwork colours did not override the custom default only when artwork supplied a usable colour.");
            CheckTextContrast(custom, Colors.White);
            await Open(cool);
            Navigate(Page.Home);
            Require(Accent() == custom, "Leaving game details did not immediately restore the custom default colour.");

            Navigate(Page.Appearance);
            ReadToggle().IsChecked = false;
            Require(await Open(cool) == custom, "A disabled artwork accent overrode the custom default colour.");
            Navigate(Page.Appearance);
            ReadToggle().IsChecked = true;
            picker = OpenAccentPicker();
            Require(picker.HexField.Text == "#31415D" && picker.HexField.SelectionBrush is ISolidColorBrush selectedText &&
                selectedText.Color == ((ISolidColorBrush)this.FindResource("LG.Selection")!).Color,
                "Reopening the colour picker did not restore the selected colour and tint text selection.");
            Capture(Path.Combine(folder, "default-accent-picker-custom.png"));
            PressDialogButton("Default");
            Require(picker.HexField.Text == "#7BA2F1", "The default preset did not select the built-in blue.");
            PressDialogButton("Apply");
            Require(Accent() == defaultAccent && _store.Load().Preferences.DefaultAccentColour == null &&
                ((ISolidColorBrush)this.FindResource("LG.OnAccent")!).Color == defaultForeground &&
                ((ISolidColorBrush)this.FindResource("LG.Selection")!).Color == defaultSelection &&
                ((ISolidColorBrush)ArtworkSwitchTrack().Background!).Color == defaultSwitchTrack,
                "Resetting the accent did not restore the exact built-in palette.");

            Border ArtworkSwitchTrack() => ReadToggle().GetVisualDescendants().OfType<Border>()
                .Single(part => part.Name == "SwitchKnobBounds");

            ColourPicker OpenAccentPicker()
            {
                UpdateLayout();
                var trigger = PageBody.GetVisualDescendants().OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == "Default accent colour");
                trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                UpdateLayout();
                return DialogHost.GetVisualDescendants().OfType<ColourPicker>().Single();
            }

            void PressDialogButton(string name)
            {
                var button = DialogHost.GetVisualDescendants().OfType<Button>()
                    .Single(item => AutomationProperties.GetName(item) == name || Equals(item.Content, name));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                UpdateLayout();
            }
        }

        async Task VerifyAccentTransition(Color start, Color end)
        {
            var previousMotion = _motion;
            try
            {
                foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
                {
                    Width = size.Width;
                    Height = size.Height;
                    _motion = false;
                    Require(await Open(cool) == start, "The starting palette did not apply immediately with motion disabled.");
                    var brush = (SolidColorBrush)PlayGame.Background!;
                    var samples = new List<(Color Fill, Color Text)>();
                    var captured = false;
                    brush.PropertyChanged += Observe;
                    try
                    {
                        _motion = true;
                        SelectGame(dark);
                        await WaitFor(() => _detailsRequest == null && Accent() == end, "The artwork accent transition did not settle.");
                    }
                    finally { brush.PropertyChanged -= Observe; }

                    Require(captured && samples[^1].Fill == end && samples.All(sample =>
                        sample.Text == ArtworkAccent.TextOn(sample.Fill) && ArtworkAccent.Contrast(sample.Fill, sample.Text) >= 4.5),
                        "The accent fill and foreground did not animate together with readable text.");

                    void Observe(object? sender, AvaloniaPropertyChangedEventArgs args)
                    {
                        if (args.Property != SolidColorBrush.ColorProperty) return;
                        samples.Add((brush.Color, ((ISolidColorBrush)PlayGame.Foreground!).Color));
                        if (captured || brush.Color == start || brush.Color == end) return;
                        captured = true;
                        Capture(Path.Combine(folder, $"artwork-accent-transition-{size.Width}.png"));
                    }
                }
            }
            finally { _motion = previousMotion; }
        }

        Color SidebarSelection()
        {
            UpdateLayout();
            var item = LibraryGames.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.IsSelected);
            var presenter = item.GetVisualDescendants().OfType<ContentPresenter>().Single(part => part.Name == "PART_ContentPresenter");
            Require(presenter.Background is ISolidColorBrush { Opacity: 1, Color.A: 255 }, "The selected library row lost its solid tint.");
            return ((ISolidColorBrush)presenter.Background!).Color;
        }

        void CheckRedSidebar()
        {
            var selection = SidebarSelection();
            var text = ((ISolidColorBrush)this.FindResource("LG.Text")!).Color;
            Require(selection.R >= selection.G * 1.7 && selection.R >= selection.B * 1.7 &&
                ArtworkAccent.Contrast(selection, text) >= 4.5,
                "The selected library row lost the red artwork hue or text contrast.");
        }

        void CheckTextContrast(Color fill, Color expected)
        {
            Require(PlayGame.Foreground is ISolidColorBrush text && text.Color == expected &&
                ArtworkAccent.Contrast(fill, text.Color) >= 4.5,
                "The Play button did not pick a readable foreground for the artwork accent.");
        }
        ToggleSwitch ReadToggle()
        {
            UpdateLayout();
            return PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => AutomationProperties.GetName(toggle) == "Artwork accent colour");
        }

        async Task<Color> Open(Game game)
        {
            SelectGame(game);
            await WaitFor(() => _detailsRequest == null, "The accent fixture artwork did not finish loading.");
            UpdateLayout();
            return Accent();
        }

        Game SampleGame(string title, SKColor colour, bool colouredDetail = true)
        {
            var game = new Game { Title = title, Path = Path.Combine(Program.DataDirectory, $"{title}.exe"), CustomArtworkId = Guid.NewGuid().ToString("N") };
            var path = _store.CustomArtworkPath(game.CustomArtworkId);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var bitmap = new SKBitmap(480, 270);
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(colour);
            if (colouredDetail)
            {
                using var detail = new SKPaint { Color = new SKColor(238, 36, 79) };
                canvas.DrawRect(new SKRect(310, 35, 450, 110), detail);
            }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, png.ToArray());
            return game;
        }
    }

    private static FrostedContextMenu PreferenceMenu(Button picker) => picker.ContextMenu as FrostedContextMenu
        ?? throw new InvalidOperationException("The preference picker did not use the shared frosted context menu.");

    private static async Task ChoosePreference(Button picker, string label)
    {
        await SelectPreferenceOption(picker, label);
        await WaitFor(() => picker.ContextMenu is { IsOpen: false } && AutomationProperties.GetHelpText(picker) == $"Current value {label}",
            "The preference selection did not apply when the menu closed.");
    }

    private static async Task SelectPreferenceOption(Button picker, string label)
    {
        var menu = PreferenceMenu(picker);
        picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => menu.IsOpen && menu.RevealProgress == 1, "The preference menu did not open.");
        menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    private async Task VerifyCustomInterfaceScale(Button picker, string preview)
    {
        await SelectPreferenceOption(picker, "Custom…");
        await WaitFor(() => DialogHost.HasModal, "Choosing Custom did not open the interface scale editor.");
        UpdateLayout();
        var dialog = DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single();
        var field = ScaleField(dialog);
        var apply = dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Apply"));
        Require(field.Text == "100", "The scale editor did not start with the current percentage.");
        foreach (var size in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
        {
            Width = size.Width;
            Height = size.Height;
            await Task.Delay(85);
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"appearance-custom-scale-{size.Width}.png"));
        }
        foreach (var invalid in new[] { "74", "201", "137.5" })
        {
            field.Text = invalid;
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(DialogHost.HasModal && _store.Load().Preferences.InterfaceScalePercent == 100,
                $"The scale editor accepted an invalid percentage ({invalid}).");
        }
        Require(dialog.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsVisible && label.Text == "Enter a whole number from 75 to 200."),
            "The scale editor did not explain how to correct an invalid percentage.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "appearance-custom-scale-invalid.png"));
        field.Text = "137";
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !DialogHost.HasModal && AutomationProperties.GetHelpText(picker) == "Current value 137%",
            "The custom scale did not update the picker.");
        Require(_store.Load().Preferences.InterfaceScalePercent == 137 &&
            InterfaceRoot.LayoutTransform?.Value is { M11: 1.37, M22: 1.37 } &&
            PreferenceMenu(picker).Items.OfType<MenuItem>().Single(item => item.IsChecked).Header is "Custom…",
            "The custom scale did not apply, persist, and select Custom in the menu.");
        await SelectPreferenceOption(picker, "Custom…");
        await WaitFor(() => DialogHost.HasModal, "The custom scale editor could not be reopened.");
        UpdateLayout();
        field = ScaleField(DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single());
        Require(field.Text == "137", "The scale editor did not reopen with the saved custom percentage.");
        field.Text = "160";
        DialogHost.DismissTop();
        Require(_store.Load().Preferences.InterfaceScalePercent == 137, "Cancelling the editor changed the custom scale.");

        static TextBox ScaleField(ModalDialog dialog) => dialog.GetVisualDescendants().OfType<TextBox>()
            .Single(field => AutomationProperties.GetName(field) == "Interface scale percentage");
    }

    private async Task VerifyPreferencePickers(Button family, Button fontSize, Button scale, string preview)
    {
        var windowSize = new Size(Width, Height);
        var windowPosition = Position;
        var reports = Path.GetDirectoryName(preview)!;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        try
        {
            // Keep the trigger within the display so native popup clamping cannot mask menu placement.
            if (screen != null) Position = new PixelPoint(screen.WorkingArea.X + 16, screen.WorkingArea.Y + 16);
            var sizes = new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) }
                .Select(size => FitVerificationWindow(size.Width, size.Height)).Distinct();
            foreach (var size in sizes)
            {
                Width = size.Width;
                Height = size.Height;
                await Task.Delay(85);
                Capture(Path.Combine(reports, $"appearance-pickers-{size.Width}.png"));
                foreach (var (picker, name) in new[] { (family, "font-family"), (fontSize, "font-size"), (scale, "interface-scale") })
                {
                    var menu = PreferenceMenu(picker);
                    picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitFor(() => menu.IsOpen && menu.RevealProgress == 1, "The shared preference menu did not open.");
                    var backdrop = menu.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "FrostedBackdrop");
                    var viewport = menu.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "MenuViewport");
                    Require(backdrop.Background is ImageBrush && menu.Padding == new Thickness(4) && viewport.Margin == menu.Padding &&
                        viewport.ClipToBounds && viewport.Child is ScrollViewer { Margin: var margin } && margin == default &&
                        menu.Items.OfType<MenuItem>().Count(item => item.IsChecked) == 1,
                        "The preference menu lacked the context menu's frosted backdrop, uniform padding, or checked option.");
                    if (picker == scale)
                    {
                        Require(menu.Items.OfType<MenuItem>().Single(item => item.IsChecked).Header is "100%" &&
                            AutomationProperties.GetHelpText(scale) == "Current value 100%",
                            "The picker reverted its label or checked option after cancelling Custom and selecting 100%.");
                    }
                    CaptureControl(menu, Path.Combine(reports, $"picker-{name}-{size.Width}.png"));
                    menu.Close();
                    await WaitFor(() => !menu.IsOpen, "The preference menu remained open.");
                }
            }

            var fontMenu = PreferenceMenu(family);
            var fontLeft = family.TranslatePoint(default, this) ?? throw new InvalidOperationException("The font picker was not in the window.");
            fontMenu.Width = ClientSize.Width - fontLeft.X + 24;
            family.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Down });
            await WaitFor(() => fontMenu.IsOpen && fontMenu.RevealProgress == 1, "Down Arrow did not open the font picker.");
            var menuRight = fontMenu.PointToScreen(new Point(fontMenu.Bounds.Width, 0)).X;
            var pickerRight = family.PointToScreen(new Point(family.Bounds.Width, 0)).X;
            Require(Math.Abs(menuRight - pickerRight) <= 1,
                $"The font menu extended past the launcher instead of aligning to the right edge of its button ({menuRight} vs {pickerRight}).");
            fontMenu.RaiseEvent(new TextInputEventArgs { RoutedEvent = TextInputEvent, Text = "System default" });
            Require(fontMenu.SelectedItem is MenuItem { Header: "System default" } && _library.Preferences.InterfaceFont == "Segoe UI",
                "Typing in the font menu did not move to the matching option without committing it.");
            fontMenu.Close();
            await WaitFor(() => !fontMenu.IsOpen, "The font picker remained open.");
            fontMenu.ClearValue(WidthProperty);

            var scaleMenu = PreferenceMenu(scale);
            Classes.Add("lg-motion");
            scale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => scaleMenu.RevealProgress is > 0 and < 1, "The preference menu did not animate open.");
            await WaitFor(() => scaleMenu.RevealProgress == 1, "The preference menu reveal did not finish.");
            scaleMenu.Close();
            await WaitFor(() => scaleMenu.IsOpen && scaleMenu.RevealProgress is > 0 and < 1, "The preference menu did not animate closed.");
            await WaitFor(() => !scaleMenu.IsOpen, "The preference menu dismissal did not finish.");

            Classes.Remove("lg-motion");
            var translucency = AppearanceToggle("Translucency");
            var menus = AppearanceToggle("Context menu translucency");
            Require(translucency.IsChecked == true && menus.IsChecked == true && menus.IsEffectivelyEnabled,
                "Context menu translucency did not start enabled with global translucency.");

            menus.IsChecked = false;
            Require(translucency.IsChecked == true && !_store.Load().Preferences.DisableTranslucency &&
                _store.Load().Preferences.DisableContextMenuTranslucency,
                "Turning off context menu translucency also changed global translucency or failed to save.");
            VerifyMenuBackdrop(scaleMenu, false, "picker-opaque.png");

            translucency.IsChecked = false;
            translucency.IsChecked = true;
            Require(menus.IsChecked == false && menus.IsEffectivelyEnabled,
                "Restoring global translucency discarded the context menu opt-out.");
            menus.IsChecked = true;
            VerifyMenuBackdrop(scaleMenu, true, "picker-frosted.png");

            translucency.IsChecked = false;
            Require(!menus.IsEffectivelyEnabled && menus.IsChecked == false &&
                !_store.Load().Preferences.DisableContextMenuTranslucency,
                "Global translucency did not lock and turn off menu glass while preserving its saved choice.");
            VerifyMenuBackdrop(scaleMenu, false, "picker-global-opaque.png");
            Capture(Path.Combine(reports, "appearance-translucency-disabled.png"));
            translucency.IsChecked = true;
            Require(menus.IsEffectivelyEnabled && menus.IsChecked == true,
                "The context menu setting did not restore its saved choice.");
            VerifyMenuBackdrop(scaleMenu, true, "picker-frosted-restored.png");
        }
        finally
        {
            Classes.Remove("lg-motion");
            AppearanceToggle("Translucency").IsChecked = true;
            Width = windowSize.Width;
            Height = windowSize.Height;
            Position = windowPosition;
            UpdateLayout();
        }

        ToggleSwitch AppearanceToggle(string name) => PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == name);

        void VerifyMenuBackdrop(FrostedContextMenu menu, bool frosted, string capture)
        {
            scale.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var backdrop = menu.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "FrostedBackdrop");
            Require(menu.IsOpen && menu.RevealProgress == 1 && (backdrop.Background is ImageBrush) == frosted,
                "The preference menu backdrop did not match the active translucency settings.");
            CaptureControl(menu, Path.Combine(reports, capture));
            menu.Close();
            Require(!menu.IsOpen, "The preference menu did not dismiss immediately with motion disabled.");
        }
    }

    private sealed class InstalledReleaseFixture(string tag, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var currentTag = UpdateFeed.ReleaseTag(UpdateFeed.CurrentVersion);
            Require(request.Method == HttpMethod.Get &&
                request.RequestUri?.AbsoluteUri == $"https://api.github.com/repos/H4RL33/lg_launcher/releases/tags/{currentTag}",
                "About requested notes for a different version or repository.");
            const string markdown = """
                ### Library and game details

                - **Refresh from Steam** retries metadata and artwork while preserving custom artwork and saved framing.
                - Review available genres and tags from a game's details.

                ### Windows download

                Run the portable executable directly or use Windows Setup to add a Start menu shortcut. Windows x64 requires the .NET 10 Runtime.
                """;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = tag,
                    prerelease = tag.Contains("-next.", StringComparison.Ordinal) || tag.Contains("-hotfix.", StringComparison.Ordinal),
                    body = markdown
                }))
            });
        }
    }
}
