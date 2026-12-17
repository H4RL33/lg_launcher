using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using LGLauncher.Components;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyMigration(string preview, bool legacyFixture)
    {
        UpdateLayout();
        Require(WindowTitle.Text == $"Loosey Launcher {UpdateFeed.ReleaseTag(UpdateFeed.CurrentVersion)}" && WindowTitle.Text == Title,
            "The title bar did not show the running launcher version.");
        if (OperatingSystem.IsWindows())
            Require(WindowsDesktop.HasNativeCaption(this) &&
                this.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == Title && text.IsVisible) == 1,
                "The main window lost its native caption style or drew more than one title.");
        Require(LibraryGames.ItemCount == _library.Games.Count(game => game.Archive == null) &&
            ArchivedGames.ItemCount == _library.Games.Count(game => game.Archive != null), "The sidebar did not load all games.");
        if (_library.Preferences.InterfaceFont is { } savedFont)
            Require(FontFamily.Name == savedFont, "The persisted interface font was not applied.");
        if (legacyFixture && OperatingSystem.IsWindows()) await VerifyTitleAudioLayout(preview);
        if (!legacyFixture)
        {
            var softwareRendering = OperatingSystem.IsWindows() && _library.Preferences.DisableHardwareRendering;
            if (softwareRendering)
            {
                var compositor = Compositor.TryGetDefaultCompositor()
                    ?? throw new InvalidOperationException("The Windows launcher did not start a compositor.");
                Require(await compositor.TryGetCompositionGpuInterop() == null,
                    "Restarting with hardware rendering disabled still exposed GPU rendering.");
            }
            StartWatcher();
            Require(_store.Load().Folder == _library.Folder &&
                (_watcher != null) == Directory.Exists(_library.Folder),
                "The existing library directory setting did not survive startup.");
            if (_library.Games.FirstOrDefault() is { } existing)
            {
                SelectGame(existing);
                await WaitFor(() => _detailsRequest == null, "The existing game's artwork did not finish loading.");
                VerifyDetail(existing);
                if (File.Exists(_store.CustomArtworkPath(existing.CustomArtworkId)) ||
                    File.Exists(_steam.CachedArtwork(existing.SteamId)) ||
                    File.Exists(Path.Combine(_store.ArtworkDirectory, "backdrops", existing.SteamId.ToString(CultureInfo.InvariantCulture) + ".jpg")))
                    Require(_artwork.Picture != null, "The existing cached artwork was not rendered.");
            }
            if (softwareRendering)
            {
                Navigate(Page.Behaviour);
                UpdateLayout();
                Require(PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                    .Single(toggle => AutomationProperties.GetName(toggle) == "Hardware rendering").IsChecked == false,
                    "App Behaviour did not restore the saved rendering preference.");
            }
            if (Program.VerificationMode == "--verify-setup")
            {
                await VerifySetupUpdates(preview);
                if (Environment.GetEnvironmentVariable("LG_LAUNCHER_VERIFY_WINDOWS_NOTIFICATIONS") == "1")
                    await VerifyNotificationHistory(preview);
            }
            Capture(preview);
            return;
        }

        Require(ActiveColourway.Name == "Tokyo Night" &&
            this.FindResource("LG.AccentFill") is ISolidColorBrush { Color: var accent } && accent == Color.Parse("#7BA2F1") &&
            Equals(this.FindResource("LG.ControlRadius"), new CornerRadius(4)) &&
            Equals(this.FindResource("LG.PanelRadius"), new CornerRadius(4)) &&
            Equals(this.FindResource("LG.ArtworkInsetRadius"), new CornerRadius(4)) &&
            Equals(this.FindResource("LG.PopupShadow"), BoxShadows.Parse("0 7 20 #55000000")) &&
            !_library.Preferences.DisableTranslucency && !_library.Preferences.DisableArtworkAccent,
            "A profile without saved appearance choices did not use the Tokyo Night defaults.");

        await VerifyUnifiedSidebar(preview);
        await VerifyStorage(preview);
        var game = _library.Games.Single(entry => entry.Id == "manual");
        var older = _library.Games.Single(entry => entry.Id == "prezoom");
        var dynamicCollection = _library.Collections.Single(collection => collection.Id == "racing");
        Require(_library.UsageNoticeAccepted && _library.Preferences.InterfaceFont == "Segoe UI", "Legacy settings did not load.");
        Require(_library.Folder == Program.DataDirectory && _library.IgnoredPaths.Count == 1, "Folder settings did not load.");
        Require(_library.Collections.Single(collection => collection.Id == "retro").Includes(game), "Manual collection membership did not load.");
        Require(dynamicCollection.IsDynamic && dynamicCollection.Includes(game) && !dynamicCollection.Includes(older), "Dynamic collection membership is incorrect.");
        var multiple = new GameCollection { GenreFilters = ["racing", "Puzzle"] };
        Require(!multiple.Includes(game), "An all-genres collection included a partial match.");
        multiple.MatchAnyGenre = true;
        Require(multiple.Includes(game), "An any-genre collection ignored a matching genre.");
        Require(game.ManualGenres && game.Genres.SequenceEqual(["Racing", "Simulation"]) &&
            _library.Preferences.StartMinimised && _library.Preferences.CloseToTray &&
            _library.Preferences.CloseWhenGameLaunched, "Saved genre or app behaviour options did not load.");
        Require(game.Arguments == "--windowed" && game.SteamId == 2380050 && game.PlaySeconds == 4199 &&
            game.LastPlayedUtc is { } launched && Math.Abs((DateTime.UtcNow.AddDays(-7) - launched).TotalMinutes) < 10,
            "Game details did not load.");
        Require(older.ArtworkPosition.X == .67 && older.ArtworkPosition.Y == .29 && older.ArtworkPosition.Zoom == 1,
            "Framing saved before zoom support changed.");
        Require(game.ArtworkPosition.X == .71 && game.ArtworkPosition.Y == .39 && game.ArtworkPosition.Zoom == 2.4,
            "The manual crop was not loaded.");
        await VerifyGameTileLayout(game, preview);
        await VerifyCollectionTileLayout(preview);
        UpdateLayout();
        var homeViews = PageBody.GetVisualDescendants().OfType<Control>().ToArray();
        Require(PageBody.Children.Select(child => child is TextBlock text ? text : (child as Grid)?.Children.FirstOrDefault() as TextBlock)
            .OfType<TextBlock>().Select(heading => heading.Text)
            .SequenceEqual(["Recently played", "Collections", "Library"]), "Home did not show all three sections in order.");
        var recentRow = homeViews.OfType<ScrollViewer>().Single(view => view.Name == "RecentlyPlayedRow");
        var collectionRow = homeViews.OfType<ScrollViewer>().Single(view => view.Name == "HomeCollectionsRow");
        var homeLibrary = homeViews.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
        Require(recentRow.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden &&
            collectionRow.HorizontalScrollBarVisibility == ScrollBarVisibility.Hidden &&
            collectionRow.GetVisualDescendants().OfType<CollectionCard>().Count() == _library.Collections.Count &&
            homeLibrary.Items.Cast<Game[]>().SelectMany(row => row).SequenceEqual(new[] { older, game }),
            "Home did not show scrollable shelves and a title-sorted full library.");
        var recentCard = recentRow.GetVisualDescendants().OfType<LandscapeGameCard>().Single();
        await WaitFor(() => recentCard.Artwork != null, "The recent game's custom landscape artwork did not load.");
        ToolTip.SetPlacement(recentCard, PlacementMode.Bottom);
        ToolTip.SetIsOpen(recentCard, true);
        var gameTip = OpenedPopups.Where(popup => popup.PlacementTarget == recentCard)
            .Select(popup => popup.Child).OfType<ToolTip>().Single();
        await WaitFor(() => gameTip.Opacity == 1, "The game tooltip did not open.");
        var styledGameTip = Equals(gameTip.CornerRadius, this.FindResource("LG.ControlRadius")) && gameTip.BorderThickness == new Thickness(1) &&
            Equals(gameTip.Background, this.FindResource("LG.SurfaceRaised")) && Equals(gameTip.Foreground, this.FindResource("LG.Text")) &&
            gameTip.FontFamily.Name == FontFamily.Name && gameTip.Content is string tipText && tipText.Contains(game.Title);
        var tipDescription = $"{gameTip.Background}, {gameTip.Foreground}, {gameTip.CornerRadius}, {gameTip.BorderThickness}, {gameTip.FontFamily.Name} (expected {FontFamily.Name})";
        CaptureControl(gameTip, Path.Combine(Path.GetDirectoryName(preview)!, "game-tooltip.png"));
        ToolTip.SetIsOpen(recentCard, false);
        ToolTip.SetPlacement(recentCard, PlacementMode.Pointer);
        var landscape = recentCard.GetVisualDescendants().OfType<Grid>().Single(frame => frame.Name == "LandscapeFrame");
        var fallbackTitle = recentCard.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "LandscapeTitle");
        Require(Math.Abs(recentCard.Bounds.Height / recentCard.Bounds.Width - 9d / 16) < .01 &&
            landscape.Children[0].Classes.Contains("lg-artwork-clip") && landscape.Children[1].Classes.Contains("lg-artwork-outline") &&
            recentCard.Artwork is Bitmap artwork && artwork.PixelSize.Width <= RecentlyPlayedArtworkWidth &&
            artwork.PixelSize.Height <= RecentlyPlayedArtworkHeight && fallbackTitle.IsVisible &&
            Math.Abs(fallbackTitle.Bounds.Center.Y - ((Visual)fallbackTitle.Parent!).Bounds.Height / 2) <= 1,
            "Recently played did not show bounded landscape artwork and a centre-left title.");
        Require(recentCard.Command != null && AutomationProperties.GetName(recentCard) == game.Title &&
            PageBody.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "RecentlyPlayedRowNext" && !button.IsEffectivelyVisible),
            "The single recent card lost its accessible action or showed overflow arrows.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "recently-played-single.png"));
        Require(recentCard.ContextMenu?.Items.Count == 0 &&
            homeViews.OfType<GameCard>().All(card => card.ContextMenu?.Items.Count == 0),
            "Home built game actions before a card menu was requested.");
        recentCard.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = ContextRequestedEvent });
        Require(recentCard.ContextMenu is { IsOpen: true }, "The landscape card did not open its game context menu.");
        var collectionAction = recentCard.ContextMenu!.Items.OfType<MenuItem>()
            .Single(item => Equals(item.Header, "Add to collection"));
        recentCard.ContextMenu.Close();
        await WaitFor(() => !recentCard.ContextMenu.IsOpen, "The game menu did not close before opening its dialog.");
        collectionAction.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await WaitFor(() => DialogHost.HasModal, "The game menu did not open its collection picker.");
        UpdateLayout();
        var collectionSearch = DialogHost.GetVisualDescendants().OfType<TextBox>().Single();
        var pickerGrid = DialogHost.GetVisualDescendants().OfType<UniformGrid>().Single();
        var retro = pickerGrid.Children.OfType<CollectionCard>().Single();
        Require(retro.Title == "Retro" && retro.Classes.Contains("selected"), "The picker included dynamic collections or lost existing membership.");
        collectionSearch.Text = "zzzzz";
        await WaitFor(() => pickerGrid.Children.Count == 0, "The collection picker did not filter unmatched names.");
        collectionSearch.Text = "rto";
        await WaitFor(() => pickerGrid.Children.Count == 1 && pickerGrid.Children[0] == retro, "The picker did not match a fuzzy search.");
        collectionSearch.Text = "retor";
        await WaitFor(() => CollectionSearchScore("Retro", ["retor"]) == 2 && pickerGrid.Children.Count == 1,
            "The picker did not match a transposed letter.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "add-to-collection.png"));
        retro.Command!.Execute(null);
        Require(game.CollectionIds.Contains("retro"), "Toggling a collection changed membership before saving.");
        DialogHost.DismissTop();
        Require(game.CollectionIds.Contains("retro"), "Cancelling the picker changed the saved collection.");
        foreach (var shouldBeMember in new[] { false, true })
        {
            var change = ShowCollectionPicker(game);
            UpdateLayout();
            DialogHost.GetVisualDescendants().OfType<CollectionCard>().Single().Command!.Execute(null);
            var submit = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save changes"));
            Require(submit.IsEnabled, "Toggling a manual collection did not enable saving.");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await change;
            Require(_store.Load().Games.Single(item => item.Id == game.Id).CollectionIds.Contains("retro") == shouldBeMember,
                "The collection picker did not save the new membership.");
        }
        await VerifyHomeOverflow(game, preview);
        await VerifyReadyToPlayFilter(preview);
        await VerifyMixedLibraryScrolling(game, preview);
        Require(styledGameTip, $"The game tooltip did not use the launcher theme and selected font. Actual: {tipDescription}.");
        Require(SearchBox.VerticalContentAlignment == VerticalAlignment.Center, "The search field did not center its content.");
        SearchBox.Focus();
        SearchBox.Text = "racing";
        await WaitFor(() => SearchDropdown.IsVisible, "Typing did not open the search dropdown.");
        Require(LibraryGames.ItemCount + ArchivedGames.ItemCount == _library.Games.Count && PageTitle.Text == "Home" &&
            SearchResults.ItemCount == 1 && SearchResults.Items[0] is LibraryEntry result && result.Game == game,
            "Genre search did not show the matching game independently of the sidebar and page.");
        SearchBox.Text = "legacy   racing";
        ShowSearchResults();
        Require(SearchResults.ItemCount == 1 && SearchResults.Items[0] is LibraryEntry combined && combined.Game == game,
            "A multi-term search did not match a title and a genre together.");
        Require(HandleSearchKey(Key.Escape) && !SearchDropdown.IsVisible, "Escape did not dismiss the dropdown.");
        await VerifySearchMotion();
        SearchBox.Focus();
        SearchBox.Text = "no such game";
        await WaitFor(() => SearchDropdown.IsVisible && SearchEmpty.IsVisible, "Search did not show its empty state.");
        SearchBox.Text = "legacy";
        Require(HandleSearchKey(Key.Down) && SearchResults.SelectedItem is LibraryEntry selected && selected.Game == game &&
            HandleSearchKey(Key.Enter) && _page == Page.Game && _game == game && !SearchDropdown.IsVisible,
            "Keyboard search did not select and open the matching game.");
        await VerifyCollectionCards(dynamicCollection, preview);
        await VerifyCollectionIcons(dynamicCollection, preview);
        VerifyNavigationHistory(game, older, dynamicCollection);
        VerifySteamGenreBatch();
        await VerifySidebarCollections(dynamicCollection, preview);
        var collectionGame = PageBody.Children.OfType<UniformGrid>().Single().GetVisualDescendants().OfType<GameCard>().Single();
        Require(collectionGame.Title == game.Title, "The dynamic collection page did not show its matching game.");
        UpdateLayout();
        var frame = collectionGame.GetVisualDescendants().OfType<Grid>().Single(control => control.Name == "PortraitFrame");
        var pill = collectionGame.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "PlaytimePill");
        Require(pill.IsVisible && Math.Abs(frame.Bounds.Bottom - pill.Bounds.Center.Y) < 1 &&
            Math.Abs(frame.Bounds.Center.X - pill.Bounds.Center.X) < 1 &&
            pill.Child is TextBlock pillLabel && pillLabel.Text == $"{game.PlaySeconds / 3600d:0.#} hr" &&
            pillLabel.FontWeight == FontWeight.Light && pillLabel.FontFamily == FontFamily && pill.CornerRadius.TopLeft < pill.Bounds.Height / 2,
            "The collection portrait lost its centered playtime pill or changed its style.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "portrait-collection.png"));
        var previousGenres = game.Genres;
        game.Genres = ["Puzzle"];
        Render();
        Require(!PageBody.Children.OfType<UniformGrid>().Any(), "Dynamic collection did not react to a genre change.");
        game.Genres = previousGenres;

        var fakeGenres = SteamCatalog.ParseGenres(10, """{"10":{"success":true,"data":{"genres":[{"description":"Action"},{"description":"action"},{"description":"Adventure"},{"description":"Racing"},{"description":"Simulation"}]}}}""");
        Require(fakeGenres.SequenceEqual(["Action", "Adventure", "Racing", "Simulation"]), "Steam genres were not deduplicated and retained.");
        Require(!UpdateFeed.Read("""{"tag_name":"v2.0.0","prerelease":true}""", new Version(1, 1, 0)).UpdateAvailable &&
            !UpdateFeed.Read("""{"tag_name":"v2.0.0","draft":true}""", new Version(1, 1, 0)).UpdateAvailable &&
            !UpdateFeed.Read("""{"tag_name":"v1.1.0"}""", new Version(1, 1, 0, 0)).UpdateAvailable &&
            !UpdateFeed.Read("""{"version":"2.0.0","downloadUrl":"https://example.net/launcher.exe"}""", new Version(1, 1, 0)).UpdateAvailable,
            "A draft, pre-release, installed version, or custom manifest was advertised as an update.");
        Require(!UpdateFeed.Read("""{"tag_name":"v1.2.2"}""", new Version(0, 1, 6)).UpdateAvailable &&
            UpdateFeed.Read("""{"tag_name":"v0.1.7"}""", new Version(0, 1, 6)).UpdateAvailable,
            "The version reset offered a historical build or blocked a newer 0.1.x release.");
        const string asset = """{"tag_name":"v99.2.0","assets":[{"name":"LG-Launcher.exe","state":"uploaded","size":123,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","browser_download_url":"https://github.com/H4RL33/lg_launcher/releases/download/v99.2.0/LG-Launcher.exe"}]}""";
        Require(UpdateFeed.Read(asset, new Version(1, 1)).Installer?.Length == 123 &&
            UpdateFeed.Read(asset.Replace("H4RL33/lg_launcher", "other/lg_launcher"), new Version(1, 1)).Installer == null &&
            UpdateFeed.Read(asset.Replace("sha256:", "md5:"), new Version(1, 1)).Installer == null,
            "The installer accepted an unverified package or rejected the official asset.");
        const string previewAsset = """
            {"tag_name":"v99.2.0-next.10","prerelease":true,"assets":[
              {"name":"LG-Launcher.exe","state":"uploaded","size":123,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","browser_download_url":"https://github.com/H4RL33/lg_launcher/releases/download/v99.2.0-next.10/LG-Launcher.exe"},
              {"name":"LG-Launcher-Setup-99.2.0.10.exe","state":"uploaded","size":456,"digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef","browser_download_url":"https://github.com/H4RL33/lg_launcher/releases/download/v99.2.0-next.10/LG-Launcher-Setup-99.2.0.10.exe"}
            ]}
            """;
        const string otherReleases = """
            {"tag_name":"v99.2.0-next.9","prerelease":true},
            {"tag_name":"v99.3.0-next.1","prerelease":true,"draft":true},
            {"tag_name":"v99.4.0-beta.1","prerelease":true},
            {"tag_name":"v99.5.0-next.1","prerelease":false},
            {"tag_name":"v99.6.0-next.65535","prerelease":true}
            """;
        var previewFeed = $"[{previewAsset},{otherReleases}]";
        var previewResult = UpdateFeed.Read(previewFeed, new Version(99, 2, 0, 9), channel: ReleaseChannel.Next);
        Require(!UpdateFeed.Read(previewAsset, new Version(99, 1, 0)).UpdateAvailable &&
            previewResult.AvailableRelease?.Version == new Version(99, 2, 0, 10) &&
            previewResult.Installer?.Length == 123 && previewResult.SetupInstaller?.Length == 456 &&
            !UpdateFeed.Read(previewFeed, new Version(99, 2, 0), channel: ReleaseChannel.Next).UpdateAvailable &&
            UpdateFeed.Read($"[{previewAsset},{asset}]", new Version(99, 2, 0, 10), channel: ReleaseChannel.Next).AvailableRelease?.Version == new Version(99, 2, 0) &&
            UpdateFeed.Read(asset, new Version(99, 2, 0, 10)).UpdateAvailable &&
            !UpdateFeed.Read(asset, new Version(99, 2, 1, 1)).UpdateAvailable,
            "The release channel accepted the wrong tags or packages, or did not preserve forward-only updates.");
        var firstHotfix = new Version(99, 2, 0, 32768);
        Require(UpdateFeed.ReleaseTag(firstHotfix) == "v99.2.0-hotfix.1" &&
            UpdateFeed.Compare(firstHotfix, new Version(99, 2, 0)) > 0 &&
            UpdateFeed.Compare(new Version(99, 2, 1), firstHotfix) > 0,
            "Hotfix builds must supersede the Stable build of the same version and yield to a newer Stable build.");
        var hotfixAsset = previewAsset.Replace("-next.10", "-hotfix.1").Replace("99.2.0.10.exe", "99.2.0.32768.exe");
        var secondHotfix = hotfixAsset.Replace("-hotfix.1", "-hotfix.2").Replace("99.2.0.32768.exe", "99.2.0.32769.exe");
        var hotfixFeed = $"[{previewAsset},{asset},{hotfixAsset},{secondHotfix}]";
        Require(UpdateFeed.Read(hotfixFeed, new Version(99, 2, 0), ReleaseChannel.Hotfix).SetupInstaller?.Version ==
                new Version(99, 2, 0, 32769) &&
            UpdateFeed.Read($"[{hotfixAsset}]", new Version(99, 2, 0), ReleaseChannel.Hotfix).SetupInstaller?.Version == firstHotfix &&
            !UpdateFeed.Read($"[{hotfixAsset}]", new Version(99, 2, 0), ReleaseChannel.Next).UpdateAvailable &&
            !UpdateFeed.Read(hotfixAsset, new Version(99, 2, 0)).UpdateAvailable &&
            !UpdateFeed.Read(hotfixFeed, new Version(99, 2, 0, 32769), ReleaseChannel.Hotfix).UpdateAvailable,
            "The Hotfix channel selected the wrong package or leaked into another channel.");
        var laterStable = asset.Replace("v99.2.0", "v99.2.1");
        Require(UpdateFeed.Read($"[{hotfixAsset},{laterStable}]", firstHotfix, ReleaseChannel.Hotfix).AvailableRelease?.Version ==
                new Version(99, 2, 1) &&
            !UpdateFeed.Read($"[{previewAsset.Replace("99.2.0", "99.3.0")}]", firstHotfix, ReleaseChannel.Hotfix).UpdateAvailable &&
            !UpdateFeed.Read($"[{hotfixAsset.Replace("-hotfix.1", "-hotfix.32768")}]", firstHotfix, ReleaseChannel.Hotfix).UpdateAvailable &&
            !UpdateFeed.Read($"[{hotfixAsset.Replace("\"prerelease\":true", "\"prerelease\":false")}]", new Version(99, 2, 0),
                ReleaseChannel.Hotfix).UpdateAvailable,
            "Hotfix did not yield to a newer Stable build or accepted an invalid or preview tag.");
        var brandedPreviewAsset = previewAsset.Replace("LG-Launcher", "Loosey-Launcher");
        var combinedPreviewAsset = previewAsset.Replace("]}", "," + brandedPreviewAsset.Split('[', 2)[1]);
        var brandedResult = UpdateFeed.Read($"[{combinedPreviewAsset}]", new Version(99, 2, 0, 9), channel: ReleaseChannel.Next);
        Require(brandedResult.Installer?.Url.Segments[^1] == "Loosey-Launcher.exe" &&
            brandedResult.SetupInstaller?.Url.Segments[^1] == "Loosey-Launcher-Setup-99.2.0.10.exe",
            "The updater did not prefer the new portable and Setup asset names when legacy aliases were listed first.");
        var invalidBrandedAsset = combinedPreviewAsset.Replace(
            "releases/download/v99.2.0-next.10/Loosey-Launcher", "releases/download/v99.2.0-next.9/Loosey-Launcher");
        var fallbackResult = UpdateFeed.Read($"[{invalidBrandedAsset}]", new Version(99, 2, 0, 9), channel: ReleaseChannel.Next);
        Require(fallbackResult.Installer?.Url.Segments[^1] == "LG-Launcher.exe" &&
            fallbackResult.SetupInstaller?.Url.Segments[^1] == "LG-Launcher-Setup-99.2.0.10.exe",
            "The updater did not fall back to valid legacy assets when the branded URLs were invalid.");
        const string setupOnlyPreview = """
            [{"tag_name":"v99.2.0-next.10","prerelease":true,"assets":[{
                "name":"Loosey-Launcher-Setup-99.2.0.10.exe","state":"uploaded","size":456,
                "digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                "browser_download_url":"https://github.com/H4RL33/lg_launcher/releases/download/v99.2.0-next.10/Loosey-Launcher-Setup-99.2.0.10.exe"
            }]}]
            """;
        var setupOnlyResult = UpdateFeed.Read(setupOnlyPreview, new Version(99, 2, 0, 9), channel: ReleaseChannel.Next);
        Require(setupOnlyResult.UpdateAvailable && setupOnlyResult.SetupInstaller?.Length == 456 &&
            setupOnlyResult.Installer == null, "The installer-only preview was not offered to installed launchers.");
        using (var client = new HttpClient(new ReleaseFixture()))
        {
            var check = await UpdateFeed.Check(CancellationToken.None, client);
            Require(check.UpdateAvailable && check.ReleasePage?.AbsoluteUri == "https://github.com/H4RL33/lg_launcher/releases/tag/v99.2.0",
                "The official update check did not link to the expected GitHub release.");
        }
        using (var client = new HttpClient(new ReleaseFixture(ReleaseChannel.Next)))
        {
            var check = await UpdateFeed.Check(CancellationToken.None, client, channel: ReleaseChannel.Next);
            Require(check.UpdateAvailable && check.ReleasePage?.AbsoluteUri == "https://github.com/H4RL33/lg_launcher/releases/tag/v99.2.0-next.10",
                "The Next update check did not link to the expected prerelease.");
        }

        using (var client = new HttpClient(new HotfixReleaseFixture()))
        {
            var check = await UpdateFeed.Check(CancellationToken.None, client, channel: ReleaseChannel.Hotfix);
            Require(check.AvailableRelease?.Version == firstHotfix,
                "The Hotfix check missed a published revision or accepted a newer unpublished tag.");
        }
        using (var client = new HttpClient(new HotfixReleaseFixture(failReferences: true)))
        {
            var check = await UpdateFeed.Check(CancellationToken.None, client, channel: ReleaseChannel.Hotfix);
            Require(check.AvailableRelease?.Version == new Version(99, 2, 0),
                "The Hotfix check discarded the available Stable update when the references endpoint failed.");
        }

        Require(_watcher != null, "The existing watched folder did not start.");
        Require(_discoveries.Single().Path == Path.Combine(Program.DataDirectory, "New Discovery.exe"),
            "The scan lost the saved ignored path.");
        Require(Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop &&
            _startupComplete && desktop.MainWindow == this && !desktop.Windows.OfType<StartupWindow>().Any() &&
            AutomationProperties.GetName(OpenReviews) == "1 item for review" &&
            Grid.GetColumn(OpenReviews) == 0 && Grid.GetColumn(OpenReviews) < Grid.GetColumn(GameCount),
            "Startup did not complete or the status line is out of order.");
        await VerifyLibraryScanOperations(Path.GetDirectoryName(preview)!);

        SelectGame(game);
        await WaitFor(() => _detailsRequest == null, "The custom artwork did not finish loading.");
        VerifyDetail(game);
        Require(_artwork.Picture != null, "Legacy replacement artwork was not decoded.");
        UpdateLayout();
        Require(_chromeArtwork.IsVisible && _chromeArtwork.Picture == _searchArtwork.Picture &&
            Equals(DragBar.Background, this.FindResource("LG.ArtworkGlass")) &&
            Equals(LibrarySurface.Background, DragBar.Background) && Equals(StatusSurface.Background, DragBar.Background),
            "The window chrome did not share the game's frosted artwork.");
        await VerifyArtworkParallax();
        VerifyArtworkDepth(Path.GetDirectoryName(preview)!);
        Require(GenreChips.Children.Count == 2, "The detail view did not show the genres.");
        _motion = true;
        SendArtworkPointer(LibrarySurface, new Point(30, 100));
        await WaitFor(() => ArtworkHost.RenderTransform?.Value.M31 > 4,
            "Moving the pointer over the sidebar did not shift the artwork.");
        Classes.Add("lg-motion");
        GameMenu(GameOptions, game);
        Require(GameOptions.ContextMenu?.Items.OfType<MenuItem>().Any(item => item.Header as string == "Open Folder" && item.Icon is SymbolIcon) == true,
            "The game menu did not include the Open Folder action.");
        var gameMenu = (FrostedContextMenu)GameOptions.ContextMenu!;
        Require(gameMenu.RevealProgress < 1, "The game menu did not start its top-down reveal.");
        var openBounds = gameMenu.Bounds;
        var revealSurface = gameMenu.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "RevealSurface");
        var openingClip = revealSurface.Clip;
        RectangleGeometry? intermediateClip = null;
        var revealPreview = Path.Combine(Path.GetDirectoryName(preview)!, "game-menu-reveal.png");
        var capturedReveal = false;
        var previousProgress = gameMenu.RevealProgress;
        var revealWentBackwards = false;
        void ObserveReveal(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property != FrostedContextMenu.RevealProgressProperty) return;
            var progress = gameMenu.RevealProgress;
            revealWentBackwards |= progress < previousProgress;
            previousProgress = progress;
            if (progress is <= 0 or >= 1) return;
            intermediateClip ??= revealSurface.Clip as RectangleGeometry;
            if (capturedReveal || progress is < .4 or > .85) return;
            CaptureControl(gameMenu, revealPreview);
            capturedReveal = true;
        }

        gameMenu.PropertyChanged += ObserveReveal;
        await WaitFor(() => gameMenu.RevealProgress == 1, "The game menu reveal did not finish.");
        var menuHost = TopLevel.GetTopLevel(gameMenu)!;
        var settled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        menuHost.RequestAnimationFrame(_ => menuHost.RequestAnimationFrame(_ => settled.SetResult()));
        await settled.Task.WaitAsync(TimeSpan.FromSeconds(2));
        gameMenu.PropertyChanged -= ObserveReveal;
        Require(intermediateClip != null && !ReferenceEquals(openingClip, intermediateClip) &&
            intermediateClip.Rect.Height > 0 && intermediateClip.Rect.Height < openBounds.Height,
            "The menu did not publish an intermediate clip to the renderer.");
        Require(!revealWentBackwards && gameMenu.RevealProgress == 1 && revealSurface.Clip == null,
            "The menu flickered backwards before settling in its fully open state.");
        Require(gameMenu.Bounds == openBounds, "The menu moved or resized as its content was revealed.");
        Require(ArtworkHost.RenderTransform?.Value.M11 > 1, "Opening the menu reset the artwork shift.");
        var selectedItem = gameMenu.Items.OfType<MenuItem>().First();
        gameMenu.SelectedItem = selectedItem;
        var selectedFace = selectedItem.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_LayoutRoot");
        await WaitFor(() => Equals(selectedFace.Background, this.FindResource("LG.Selection")),
            "The game menu selection did not finish fading in.");
        VerifyMenuTheme(gameMenu, Path.Combine(Path.GetDirectoryName(preview)!, "game-menu.png"));
        SendArtworkPointer(gameMenu, new Point(gameMenu.Bounds.Width - 5, gameMenu.Bounds.Height - 5));
        await WaitFor(() => ArtworkHost.RenderTransform?.Value is { M31: < 4, M32: < -3 },
            "Artwork parallax stopped when the pointer moved inside the context menu.");
        var collapseFrames = new List<double> { 1 };
        void ObserveCollapse(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == FrostedContextMenu.RevealProgressProperty && gameMenu.IsOpen)
                collapseFrames.Add(gameMenu.RevealProgress);
        }
        gameMenu.PropertyChanged += ObserveCollapse;
        gameMenu.Close();
        Require(gameMenu.IsOpen, "The context menu closed before it could collapse.");
        gameMenu.Close();
        await WaitFor(() => !gameMenu.IsOpen, "The collapsed context menu remained open.");
        gameMenu.PropertyChanged -= ObserveCollapse;
        Require(collapseFrames.Any(progress => progress is > 0 and < 1) && collapseFrames[^1] == 0 &&
            collapseFrames.Zip(collapseFrames.Skip(1)).All(pair => pair.First >= pair.Second),
            "The menu did not collapse smoothly to the top before closing.");
        var upwardMenu = (FrostedContextMenu)BuildGameMenu(game, PlacementMode.Top);
        GameOptions.ContextMenu = upwardMenu;
        upwardMenu.Open(GameOptions);
        var upwardSurface = upwardMenu.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "RevealSurface");
        await WaitFor(() => upwardSurface.Clip is RectangleGeometry { Rect.Height: > 0, Rect.Y: > 0 },
            "The menu placed above the options button did not reveal from its bottom edge.");
        CaptureControl(upwardMenu, Path.Combine(Path.GetDirectoryName(preview)!, "game-menu-reveal-upwards.png"));
        await WaitFor(() => upwardMenu.RevealProgress == 1, "The upward menu did not finish opening.");
        upwardMenu.Close();
        await WaitFor(() => !upwardMenu.IsOpen, "The upward menu did not finish closing.");
        await VerifyTextFieldHover(SearchBox, Path.Combine(Path.GetDirectoryName(preview)!, "library-search-hover.png"));
        _motion = false;
        ResetArtworkParallax(immediate: true);
        Classes.Remove("lg-motion");
        var artworkMenu = (FrostedContextMenu)Details.ContextMenu!;
        artworkMenu.Placement = PlacementMode.Center;
        var originalWindowSize = (Width, Height);
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(65);
            using var artworkPointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var backdropPoint = Details.TranslatePoint(new Point(Details.Bounds.Width * .45, 80), this)!.Value;
            var rightClick = new PointerReleasedEventArgs(Details, artworkPointer, this, backdropPoint, 0,
                new PointerPointProperties(), KeyModifiers.None, MouseButton.Right);
            Details.RaiseEvent(new ContextRequestedEventArgs(rightClick) { RoutedEvent = ContextRequestedEvent });
            Require(artworkMenu.IsOpen, "Right-clicking the backdrop did not open the artwork menu.");
            Require(artworkMenu.RevealProgress == 1, "The artwork menu animated with motion disabled.");
            var captures = Path.GetDirectoryName(preview)!;
            VerifyMenuTheme(artworkMenu, Path.Combine(captures, $"artwork-menu-{size.Item1}.png"));
            Require(artworkMenu.Items.OfType<MenuItem>().Count(item => item.Icon is SymbolIcon) == 3,
                "The artwork menu did not show an icon for each action.");
            var more = artworkMenu.Items.OfType<MenuItem>().SingleOrDefault(item => Equals(item.Header, "More"));
            Require(more != null && artworkMenu.Items[^2] is Separator && ReferenceEquals(artworkMenu.Items[^1], more) &&
                more.Items.OfType<MenuItem>().Select(item => item.Header)
                    .SequenceEqual(gameMenu.Items.OfType<MenuItem>().Select(item => item.Header)),
                "The artwork menu did not offer the same game actions as the three-dot menu.");
            more!.IsSubMenuOpen = true;
            await WaitFor(() => more.GetVisualDescendants().OfType<Popup>().Any(popup =>
                popup.IsOpen && popup.Child is { Bounds.Width: > 0 }), "The artwork submenu did not open.");
            var submenuPopup = more.GetVisualDescendants().OfType<Popup>().Single(popup => popup.IsOpen);
            CaptureControl(submenuPopup.Child!, Path.Combine(captures, $"artwork-submenu-{size.Item1}.png"));
            VerifyMenuInsets(submenuPopup.Child!, more.Items.OfType<MenuItem>().ToArray(), artworkMenu.Padding.Left + 1);
            artworkMenu.Close();
            Require(!artworkMenu.IsOpen && !more.IsSubMenuOpen, "The artwork menu or its submenu remained open.");
            await VerifyArtworkMenuMotion(artworkMenu, captures, size.Item1);
        }
        (Width, Height) = originalWindowSize;
        artworkMenu.Placement = PlacementMode.Pointer;
        await VerifyLauncherModals(game, preview);
        Capture(preview);
        SearchBox.Text = "genre: racing";
        ShowSearchResults();
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "search.png"));
        Require(SearchDropdown.IsVisible && _resultsArtwork.Picture == _chromeArtwork.Picture &&
            SearchDropdown.TranslatePoint(default, SearchBox) is { Y: var dropdownY } && dropdownY >= SearchBox.Bounds.Height,
            "The glass search results were not anchored below the search field.");
        var oldGlassCrop = _chromeArtwork.Crop;
        BeginArtworkMove();
        Require(_editingArtwork && !SearchSurface.IsVisible && !SearchDropdown.IsVisible &&
            ArtworkTools.ZoomLabel == 2.4.ToString("P0", CultureInfo.CurrentCulture),
            "The artwork toolbar did not show the current zoom or close search.");
        ZoomArtwork(1, _artwork.Bounds.Center);
        HandleArtworkKey(Avalonia.Input.Key.Left);
        Require(_chromeArtwork.Crop != oldGlassCrop, "The glass did not follow artwork panning and zoom.");
        var changed = _draftCenter;
        var zoom = _draftZoom;
        ArtworkTools.SaveCommand!.Execute(null);
        Require(!_editingArtwork, "The artwork toolbar did not save.");
        var saved = _store.Load();
        var savedGame = saved.Games.Single(entry => entry.Id == game.Id);
        Require(Math.Abs(savedGame.ArtworkPosition.X - changed.X) < 1e-9 && Math.Abs(savedGame.ArtworkPosition.Y - changed.Y) < 1e-9 &&
            Math.Abs(savedGame.ArtworkPosition.Zoom - zoom) < 1e-9 && savedGame.ArtworkPosition.Zoom > 2.4,
            "The updated position and zoom did not survive a save and reload.");
        Require(savedGame.CustomArtworkId == game.CustomArtworkId && savedGame.PlaySeconds == game.PlaySeconds &&
            savedGame.LastPlayedUtc == game.LastPlayedUtc && savedGame.CollectionIds.SequenceEqual(["retro"]) &&
            saved.Preferences.InterfaceFont == "Segoe UI" && saved.UsageNoticeAccepted,
            "Updating framing altered other saved library data.");
        VerifyDetail(game);
        BeginArtworkMove();
        ZoomArtwork(-2, _artwork.Bounds.Center);
        ArtworkTools.CancelCommand!.Execute(null);
        VerifyDetail(game);

        // The artwork editor just restored the search field. Exercise result navigation
        // independently of native focus timing, as the typing delay is covered above.
        UpdateLayout();
        SearchBox.Text = older.Title;
        ShowSearchResults();
        await WaitFor(() => SearchDropdown.IsVisible && SearchResults.ItemCount == 1 &&
            SearchResults.Items[0] is LibraryEntry match && match.Game == older, "The game's title did not open a search result.");
        UpdateLayout();
        var resultRow = (ListBoxItem)SearchResults.ContainerFromIndex(0)!;
        var pointer = new Pointer(0, PointerType.Mouse, true);
        var pointerAtRow = resultRow.TranslatePoint(resultRow.Bounds.Center - resultRow.Bounds.Position, this) ?? default;
        var released = new PointerReleasedEventArgs(resultRow, pointer, this, pointerAtRow, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left);
        resultRow.RaiseEvent(new TappedEventArgs(TappedEvent, released));
        Require(_page == Page.Game && _game == older && !SearchDropdown.IsVisible,
            "Clicking a result did not open the game and close the search dropdown.");
        await WaitFor(() => _detailsRequest == null, "The game without artwork did not finish loading.");
        Require(!_chromeArtwork.IsVisible && Equals(LibrarySurface.Background, this.FindResource("LG.Sidebar")),
            "The standard shell did not return for a game without artwork.");
        SelectGame(game);
        await WaitFor(() => _detailsRequest == null, "The previous artwork did not finish loading again.");
        Navigate(Page.Settings);
        UpdateLayout();
        Require(!_chromeArtwork.IsVisible && Equals(LibrarySurface.Background, this.FindResource("LG.Sidebar")),
            "Settings retained the game's frosted artwork.");
        Require(PageBody.Children.OfType<Button>().Select(Avalonia.Automation.AutomationProperties.GetName).SequenceEqual(
            ["Appearance", "App Behaviour", "Library", "Storage", "RSS", "Browser", "Transfer Manager", "File Viewer", "Social", "Mods", "About"]),
            "Settings did not show the expected sections.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "settings.png"));
        await VerifyMods(game, preview);
        await VerifyRss(preview);
        await VerifyNotificationHistory(preview);
        Navigate(Page.Appearance);
        UpdateLayout();
        Require(_viewMotion.Count == 0 && ContentScroll.Opacity == 1, "Navigation moved with animations disabled.");
        var fonts = _fontPicker!;
        Require(fonts.IsVisible && Avalonia.Automation.AutomationProperties.GetHelpText(fonts) == "Current value Segoe UI" &&
            PageBody.GetVisualDescendants().OfType<ListBox>().All(item => !item.IsVisible),
            "Appearance did not display the saved font in one dropdown.");
        await ChoosePreference(fonts, "System default");
        Require(_store.Load().Preferences.InterfaceFont == null && FontFamily == _defaultFont,
            "Choosing System default did not reset and save the font.");
        await ChoosePreference(fonts, "Segoe UI");
        Require(_store.Load().Preferences.InterfaceFont == "Segoe UI" && FontFamily.Name == "Segoe UI",
            "Choosing a font did not apply and save it immediately.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "appearance.png"));
        await VerifyPreferences(game, preview);
        await VerifyGameMetadata(preview);
        await VerifyCollectionEditor(dynamicCollection, preview);
        _motion = true;
        Navigate(Page.Behaviour);
        await WaitFor(() => ContentScroll.Opacity < .96 && ContentScroll.RenderTransform?.Value.M32 > .05,
            "The view did not animate both opacity and position.");
        Navigate(Page.Appearance);
        Navigate(Page.Behaviour);
        await WaitFor(() => _viewMotion.Count == 0, "The interrupted view transitions did not complete.");
        Require(ContentScroll.Opacity == 1 && Math.Abs(ContentScroll.RenderTransform?.Value.M32 ?? 0) < .01,
            "The new view retained an interrupted transform.");
        _motion = false;
        UpdateLayout();
        var switches = PageBody.GetVisualDescendants().OfType<ToggleSwitch>().ToArray();
        Require(switches.Any(toggle => AutomationProperties.GetName(toggle) == "Contribution reminders" && toggle.IsChecked == true),
            "App Behaviour did not enable contribution reminders by default.");
        Require(switches.Any(toggle => AutomationProperties.GetName(toggle) == "Always open Magnet links" && toggle.IsChecked == false),
            "App Behaviour did not default to confirming Magnet links.");
        var overlayOptionCount = WindowsGameCapture.IsAvailable ? 2 : 0;
        var count = (OperatingSystem.IsWindows() ? 9 : 7) + overlayOptionCount;
        var uncheckedCount = (OperatingSystem.IsWindows() ? 4 : 3) + (WindowsGameCapture.IsAvailable ? 1 : 0);
        Require(switches.Length == count && switches.Count(toggle => toggle.IsChecked != true) == uncheckedCount && !_library.Preferences.AutomaticUpdates,
            "App Behaviour did not display its persisted options or enable updates by opt-in.");
        Require(PageBody.GetVisualDescendants().OfType<Button>().All(button => button.Content as string != "Check for new updates"),
            "The manual update check was still in App Behaviour.");
        var automatic = switches.Single(toggle => Avalonia.Automation.AutomationProperties.GetName(toggle) == "Automatic updates");
        automatic.IsChecked = true;
        Require(_store.Load().Preferences.AutomaticUpdates, "The automatic update setting was not saved.");
        automatic.IsChecked = false;
        Require(!_store.Load().Preferences.AutomaticUpdates, "The automatic update setting could not be disabled.");
        if (OperatingSystem.IsWindows()) await VerifyRenderingPreference(preview);
        await VerifyFirstUsageReset(automatic, preview);
        var tool = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        if (OperatingSystem.IsWindows() && File.Exists(tool))
        {
            Require(WindowsDesktop.LauncherStartupCommand() == "\"" + Environment.ProcessPath + "\"",
                "The Windows startup command did not quote the executable path.");
            var closeToTray = _library.Preferences.CloseToTray;
            var hideWhilePlaying = _library.Preferences.CloseWhenGameLaunched;
            var testGame = new Game { Title = "Process test", Path = tool, Arguments = "/d /c ping -n 3 127.0.0.1 >nul" };
            var reminders = switches.Single(toggle => AutomationProperties.GetName(toggle) == "Contribution reminders");
            _library.Games.Add(testGame);
            try
            {
                Require(_store.Load().GameReturns == 0 && !DialogHost.HasModal, "Opening the launcher counted as a return from play.");
                var editing = ShowGameEditor(testGame, false, (_, _) => Task.FromResult<List<string>?>(null));
                UpdateLayout();
                var editor = DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single();
                editor.GetVisualDescendants().OfType<TextBox>().Single(field => AutomationProperties.GetName(field) == "Total playtime hours").Text = "2";
                editor.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await editing;
                Require(testGame.PlaySeconds == 7200, "The editor did not save the changed playtime before launch.");
                _library.Preferences.CloseToTray = false;
                Launch(testGame);
                Require(!IsVisible && _tray?.IsVisible == true, "Launching with Close when Game Launched did not hide the window to the tray.");
                await WaitFor(() => !_playing.Contains(testGame.Id) && IsVisible && _tray?.IsVisible == false,
                    "The launcher did not restore itself from the tray after the process exited.");
                var firstReturn = _store.Load();
                Require(firstReturn.GameReturns == 1 && firstReturn.Games.Single(entry => entry.Id == testGame.Id).PlaySeconds >= 7201,
                    "A tracked session did not add to the edited total or record the return from play.");
                testGame.Arguments = "/d /c exit 0";
                var firstReminder = ContributionReminder();
                await VerifyContributionReminderLayout(firstReminder, reminders, preview);
                CloseReminder(firstReminder);

                _library.Preferences.CloseWhenGameLaunched = false;
                _library.GameReturns = 48;
                Require(Save(), "Could not seed the return count near the reminder interval.");
                _library.GameReturns = _store.Load().GameReturns;
                Launch(testGame);
                Require(WindowState == WindowState.Minimized, "Launching a game did not minimize the visible window.");
                await WaitFor(() => !_playing.Contains(testGame.Id) && WindowState == WindowState.Normal && IsVisible,
                    "The launcher did not restore itself from the taskbar after the process exited.");
                var savedAfterReturn = _store.Load();
                Require(savedAfterReturn.Games.Single(entry => entry.Id == testGame.Id).LastPlayedUtc.HasValue, "The launch date did not persist.");
                Require(savedAfterReturn.GameReturns == 49 && !DialogHost.HasModal, "An ordinary game return opened a reminder or was not saved.");

                var notice = Notice("Fixture notice", "The reminder should wait for this notice to close.");
                Launch(testGame);
                await WaitFor(() => !_playing.Contains(testGame.Id), "The fiftieth game process did not finish.");
                Require(_store.Load().GameReturns == 50 && DialogHost.Children.OfType<ModalDialog>().Count() == 1,
                    "The fiftieth return was not saved or the reminder interrupted the active notice.");
                DialogHost.DismissTop();
                await notice;
                await WaitFor(() => DialogHost.HasModal, "The contribution reminder was not shown after the notice closed.");
                var recurringReminder = ContributionReminder();
                Require(recurringReminder.Body.Children.OfType<TextBlock>().Select(label => label.Text)
                    .SequenceEqual(firstReminder.Body.Children.OfType<TextBlock>().Select(label => label.Text)),
                    "The recurring reminder used different copy from the first prompt.");
                CloseReminder(recurringReminder);

                reminders.IsChecked = false;
                Require(_store.Load().Preferences.DisableContributionReminders, "The contribution reminder opt-out was not saved.");
                _library.GameReturns = 99;
                Launch(testGame);
                await WaitFor(() => !_playing.Contains(testGame.Id), "The opted-out game process did not finish.");
                Require(_store.Load().GameReturns == 100 && !DialogHost.HasModal, "Turning reminders off did not suppress the next prompt.");
                reminders.IsChecked = true;
                Require(!_store.Load().Preferences.DisableContributionReminders && !DialogHost.HasModal,
                    "Re-enabling reminders prompted for a return that had already been skipped.");
            }
            finally
            {
                _library.Preferences.CloseToTray = closeToTray;
                _library.Preferences.CloseWhenGameLaunched = hideWhilePlaying;
                _library.Games.Remove(testGame);
                Require(Save(), "Could not remove the Windows process fixture.");
            }
        }

        ModalDialog ContributionReminder() => DialogHost.Children.OfType<ModalDialog>()
            .Single(dialog => AutomationProperties.GetName(dialog) == "Thanks for using Loosey Launcher");

        static void CloseReminder(ModalDialog dialog) =>
            dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Close"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private async Task VerifyContributionReminderLayout(ModalDialog dialog, ToggleSwitch setting, string preview)
    {
        UpdateLayout();
        var links = dialog.Body.GetVisualDescendants().OfType<Button>().Select(AutomationProperties.GetName);
        Require(links.SequenceEqual(["View on GitHub", "Visit Ko-fi"]) && dialog.InitialFocus is Button { Content: "Close" },
            "The contribution reminder did not have the expected links or initial focus.");
        var section = setting.GetVisualAncestors().OfType<HeaderedContentControl>()
            .Single(control => Equals(control.Header, "Miscellaneous"));

        var windowSize = (Width, Height);
        var previews = Path.GetDirectoryName(preview)!;
        try
        {
            foreach (var size in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
            {
                (Width, Height) = (size.Width, size.Height);
                await Task.Delay(45);
                setting.BringIntoView();
                UpdateLayout();
                Capture(Path.Combine(previews, $"contribution-reminder-{size.Width}.png"));
                CaptureControl(section, Path.Combine(previews, $"contribution-setting-{size.Width}.png"));
            }
        }
        finally { (Width, Height) = windowSize; }
    }

    private void VerifyDetail(Game game)
    {
        UpdateLayout();
        Require(Details.IsVisible && GameTitle.Text == game.Title && LastPlayed.Text == FormatDate(game.LastPlayedUtc),
            "The selected game's details did not render.");
        if (game.ArtworkPosition is not { } position || _artwork.Picture is not { } picture) return;
        var crop = ArtworkFraming.CenteredViewbox(picture.Size.AspectRatio, _artwork.Bounds.Size, new Point(position.X, position.Y), position.Zoom);
        Require(_artwork.Crop == crop && _artwork.Bounds.Width > 0, "The details view did not apply its saved crop.");
    }

    private async Task VerifyArtworkParallax()
    {
        var crop = _artwork.Crop;
        var glass = _chromeArtwork.Crop;
        _motion = true;
        try
        {
            SendArtworkPointer(LibrarySurface, new Point(5, LibrarySurface.Bounds.Height - 5));
            await WaitFor(() => ArtworkHost.RenderTransform?.Value is { M31: > 1, M32: < -1 },
                "Mouse parallax did not shift the artwork on both axes.");
            var transform = ArtworkHost.RenderTransform!.Value;
            Require(Math.Abs(transform.M12) < 1e-9 && Math.Abs(transform.M21) < 1e-9 &&
                Math.Abs(transform.M11 - transform.M22) < 1e-9,
                "Mouse parallax changed the artwork's proportions.");
            Require(_artwork.Crop == crop && _chromeArtwork.Crop != glass, "Parallax did not shift the glass with the artwork or changed the saved crop.");
            using var backdrop = new SKBitmap(64, 64);
            backdrop.Erase(SKColors.SteelBlue);
            _artwork.SetDepth(new ArtworkDepthFrame(backdrop, [255, 0], new SKSizeI(2, 1)));
            Require(ArtworkHost.RenderTransform!.Value == transform && _artwork.Crop == crop,
                "Loading depth reset the current artwork zoom or pointer position.");
            ResetArtworkParallax();
            await WaitFor(() => ArtworkHost.RenderTransform?.Value.IsIdentity == true,
                "The artwork did not return to its neutral position.");
            Require(_chromeArtwork.Crop == glass, "The glass did not return to its neutral position.");
            _artwork.SetDepth(null);
            _motion = false;
            MoveArtworkParallax(new Point(0, ArtworkHost.Bounds.Height));
            Require(ArtworkHost.RenderTransform?.Value.IsIdentity == true, "Parallax ran with motion disabled.");
        }
        finally
        {
            _motion = false;
            ResetArtworkParallax(immediate: true);
        }
    }

    private static void VerifyArtworkDepth(string captures)
    {
        Require(ArtworkDepth.InputDimensions(3840, 2160) == new SKSizeI(924, 518) &&
            ArtworkDepth.InputDimensions(7680, 2160) == new SKSizeI(1022, 294),
            "Depth estimation did not preserve widescreen proportions within its input limit.");
        using var artwork = new SKBitmap(64, 64);
        for (var y = 0; y < artwork.Height; y++)
        {
            for (var x = 0; x < artwork.Width; x++)
            {
                artwork.SetPixel(x, y, new SKColor((byte)(x * 4), 0, 0));
            }
        }
        using var depth = new ArtworkDepthFrame(artwork, [255, 255, 0, 0], new SKSizeI(2, 2));
        using var result = new SKBitmap(64, 64);
        using var canvas = new SKCanvas(result);
        using var shader = depth.CreateParallaxShader(new Rect(0, 0, 64, 64), new Rect(0, 0, 1, 1), new Vector(8, 0));
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, 64, 64, paint);
        Require(result.GetPixel(32, 8).Red < result.GetPixel(32, 56).Red - 12,
            "The foreground and background did not move by different amounts.");

        foreach (var width in new[] { 730, 1230, 1600 })
        {
            VerifyDepthSilhouette(width, captures, archived: false);
            VerifyDepthSilhouette(width, captures, archived: true);
        }
        VerifyDepthSilhouette(320, captures, archived: false, offset: 1);
        VerifyDepthSilhouette(320, captures, archived: false, offset: -1);
        VerifyDepthSilhouette(320, captures, archived: false, offset: 1, reconstruct: true);
        VerifyDepthSilhouette(320, captures, archived: true, offset: -1, reconstruct: true);
        VerifyReconstructedOutline();
        VerifyTextureMatching();
    }

    private static void VerifyTextureMatching()
    {
        const int width = 128;
        const int height = 96;
        var map = new byte[width * height];
        var distance = new byte[map.Length];
        using var plate = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                map[i] = x >= 64 ? byte.MaxValue : (byte)0;
                distance[i] = (byte)(x >= 64 ? x - 63 : 64 - x);
                plate.SetPixel(x, y, x >= 64 ? SKColors.Magenta : SKColors.Teal);
            }
        }
        var original = plate.GetPixelSpan().ToArray();
        ArtworkTextureFill.Apply(plate, map, distance, CancellationToken.None);
        Require(plate.GetPixelSpan().SequenceEqual(original), "A flat region lost its neighbour fill.");
        for (var y = 0; y < height; y++)
        {
            var stripe = y % 12 < 6 ? SKColors.Black : SKColors.White;
            for (var x = 0; x < 64; x++) plate.SetPixel(x, y, stripe);
        }
        ArtworkTextureFill.Apply(plate, map, distance, CancellationToken.None);
        Require(plate.GetPixel(66, 49).Red < 20 && plate.GetPixel(66, 55).Green > 235 &&
            plate.GetPixel(90, 49) == SKColors.Magenta, "Texture matching did not respect the pattern or fill radius.");
    }

    private static void VerifyReconstructedOutline()
    {
        const int width = 96;
        const int height = 48;
        using var artwork = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var scene = new SKCanvas(artwork);
        using var paint = new SKPaint();
        for (var x = 0; x < width; x++)
        {
            paint.Color = new SKColor(40, 90, (byte)(x * 2));
            scene.DrawRect(x, 0, 1, height, paint);
        }
        // The depth estimate misses a thin projection on the subject's left edge.
        paint.Color = SKColors.Orange;
        scene.DrawRect(40, 0, 56, height, paint);
        scene.DrawRect(36, 22, 4, 4, paint);
        var map = new byte[width * height];
        for (var y = 0; y < height; y++)
        {
            Array.Fill(map, byte.MaxValue, y * width + 40, 56);
        }
        using var frame = new ArtworkDepthFrame(artwork, map, new SKSizeI(width, height), reconstruct: true);
        using var result = new SKBitmap(width, height);
        using var canvas = new SKCanvas(result);
        foreach (var shift in new[] { -8, 8 })
        {
            using var shader = frame.CreateParallaxShader(new Rect(0, 0, width, height),
                new Rect(0, 0, 1, 1), new Vector(shift, 0));
            using var brush = new SKPaint { Shader = shader };
            canvas.DrawPaint(brush);
            Require(result.GetPixel(36, 23) == SKColors.Orange, "Reconstruction clipped a thin outline.");
            Require(result.GetPixel(35, 23).Red == 40, "The fill copied subject colour into the background.");
            if (shift < 0)
                Require(Math.Abs(result.GetPixel(39, 10).Blue - 65) <= 1,
                    "The foreground dragged the adjacent background along with it.");
        }
    }

    private static void VerifyDepthSilhouette(int width, string captures, bool archived, int offset = 0,
        bool reconstruct = false)
    {
        const int height = 64;
        var left = width / 4 * 2 - 32;
        var right = left + 64;
        using var artwork = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        artwork.Erase(new SKColor(25, 85, 120));
        using (var scene = new SKCanvas(artwork))
        using (var paint = new SKPaint { Color = new SKColor(55, 145, 170) })
        {
            for (var x = 0; x < width; x += 8)
            {
                scene.DrawRect(x, 0, 2, height, paint);
            }
            paint.Color = new SKColor(240, 155, 70);
            scene.DrawRect(left, 0, right - left, height, paint);
        }
        var map = new byte[width / 2];
        Array.Fill(map, byte.MaxValue, left / 2 + offset, (right - left) / 2);
        using var depth = new ArtworkDepthFrame(artwork, map, new SKSizeI(map.Length, 1), archived,
            reconstruct: reconstruct);
        using var result = new SKBitmap(width, height);
        using var canvas = new SKCanvas(result);
        foreach (var shift in new[] { -8, 0, 8 })
        {
            using var shader = depth.CreateParallaxShader(new Rect(0, 0, width, height),
                new Rect(0, 0, 1, 1), new Vector(shift, shift * 0.75));
            using var paint = new SKPaint { Shader = shader };
            canvas.Save();
            canvas.Translate(shift, shift * 0.75f);
            canvas.DrawRect(-shift, -shift * 0.75f, width, height, paint);
            canvas.Restore();
            using var png = result.Encode(SKEncodedImageFormat.Png, 100);
            var name = archived ? "depth-archived" : "depth";
            if (reconstruct) name += "-reconstructed";
            if (offset != 0) name += $"-offset-{offset}";
            File.WriteAllBytes(Path.Combine(captures, $"{name}-{width}-{shift}.png"), png.ToArray());
            var center = result.GetPixel(width / 2, height / 2);
            Require(center == (archived ? new SKColor(120, 120, 120) : new SKColor(240, 155, 70)),
                "Depth rendering changed the archive treatment.");
            if (shift == 0)
            {
                Require(result.GetPixelSpan().SequenceEqual(artwork.GetPixelSpan()),
                    "Parallax changed stationary artwork.");
            }
            for (var x = left - 16; x < right + 16; x++)
            {
                var foreground = x >= left + shift && x < right + shift;
                Require((result.GetPixel(x, height / 2).Red > 100) == foreground,
                    $"Depth silhouette distorted at x={x} with width {width} and shift {shift}.");
            }
        }
    }

    private void SendArtworkPointer(Control source, Point position)
    {
        var root = TopLevel.GetTopLevel(source)!;
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        source.RaiseEvent(new PointerEventArgs(PointerMovedEvent, source, pointer, root,
            source.TranslatePoint(position, root)!.Value, 0, new PointerPointProperties(), KeyModifiers.None));
    }

    private void VerifyMenuTheme(ContextMenu menu, string preview)
    {
        menu.UpdateLayout();
        var items = menu.Items.OfType<MenuItem>().ToArray();
        Require(menu.IsOpen && menu.Classes.Contains("lg-menu") && Equals(menu.CornerRadius, this.FindResource("LG.ControlRadius")) &&
            Equals(menu.Background, this.FindResource("LG.Surface")) &&
            items.All(item => item.Classes.Contains("lg-menu-item") && item.CornerRadius == menu.CornerRadius &&
                item.FontFamily == FontFamily),
            "A launcher context menu did not use the shared theme.");
        var backdrop = menu.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "FrostedBackdrop");
        Require(backdrop.Background is ImageBrush { Source: not null } && backdrop.Effect is BlurEffect,
            "The menu did not sample and blur the content underneath it.");
        items[0].IsSelected = true;
        var first = items[0].GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_LayoutRoot");
        Require(Equals(first.Background, this.FindResource("LG.Selection")),
            "The selected item did not display the launcher highlight.");
        VerifyMenuInsets(menu, items, menu.Padding.Left + menu.BorderThickness.Left);
        CaptureControl(menu, preview);
    }

    private static void VerifyMenuInsets(Control menu, MenuItem[] items, double inset)
    {
        var first = items[0].GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_LayoutRoot");
        var last = items[^1].GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_LayoutRoot");
        var topLeft = first.TranslatePoint(default, menu)!.Value;
        var bottomRight = last.TranslatePoint(new Point(last.Bounds.Width, last.Bounds.Height), menu)!.Value;
        var gaps = new[] { topLeft.X, topLeft.Y, menu.Bounds.Width - bottomRight.X, menu.Bounds.Height - bottomRight.Y };
        Require(gaps.All(gap => Math.Abs(gap - inset) < 1),
            $"The menu insets were not uniform. Expected {inset}, measured {string.Join(", ", gaps)}.");
    }

    private async Task VerifyArtworkMenuMotion(FrostedContextMenu menu, string captures, int width)
    {
        Classes.Add("lg-motion");
        menu.Placement = PlacementMode.Pointer;
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        var point = Details.TranslatePoint(new Point(Details.Bounds.Width * .45, Details.Bounds.Height - 10), this)!.Value;
        var click = new PointerReleasedEventArgs(Details, pointer, this, point, 0,
            new PointerPointProperties(), KeyModifiers.None, MouseButton.Right);
        Details.RaiseEvent(new ContextRequestedEventArgs(click) { RoutedEvent = ContextRequestedEvent });
        var surface = menu.GetVisualDescendants().OfType<Panel>().Single(panel => panel.Name == "RevealSurface");
        await WaitFor(() => surface.Clip is RectangleGeometry { Rect.Height: > 0, Rect.Y: > 0 },
            "The artwork menu near the lower window edge did not reveal upwards.");
        CaptureControl(menu, Path.Combine(captures, $"artwork-upwards-{width}.png"));
        await WaitFor(() => menu.RevealProgress == 1, "The artwork menu did not finish opening.");
        Require(surface.PointToScreen(new Point(0, surface.Bounds.Height)).Y <= this.PointToScreen(point).Y + 1,
            "The artwork menu overflowed the pointer anchor.");
        var more = menu.Items.OfType<FrostedSubmenuItem>().Single();
        more.IsSubMenuOpen = true;
        var popup = more.GetVisualDescendants().OfType<Popup>().Single();
        await WaitFor(() => popup.Child?.Clip is RectangleGeometry { Rect.Height: > 0, Rect.Y: > 0 },
            "More did not reveal upwards at the bottom of the window.");
        CaptureControl(popup.Child!, Path.Combine(captures, $"artwork-more-reveal-{width}.png"));
        await WaitFor(() => popup.Child?.Clip == null, "More did not finish opening.");
        Require(popup.Child!.PointToScreen(new Point(0, popup.Child.Bounds.Height)).Y <=
            this.PointToScreen(new Point(0, ClientSize.Height)).Y + 1, "More overflowed the bottom of the window.");
        Capture(Path.Combine(captures, $"artwork-open-{width}.png"));
        menu.Close();
        await WaitFor(() => !menu.IsOpen && !more.IsSubMenuOpen, "The animated artwork menu did not close.");
        menu.Placement = PlacementMode.Center;
        Classes.Remove("lg-motion");
    }

    private async Task VerifyReadyToPlayFilter(string preview)
    {
        var archived = new Game { Title = "Archived filter fixture", Archive = new GameArchiveRecord() };
        var downloading = new Game { Title = "Downloading filter fixture", SetupTransferId = "ready-filter-fixture" };
        var originalSize = (Width, Height);
        var originalMotion = _motion;
        var originalSort = _librarySort;
        _library.Games.AddRange([archived, downloading]);
        try
        {
            _librarySort = 0;
            Navigate(Page.Home);
            var header = PageBody.Children.OfType<Grid>().Single(grid => grid.Name == "HomeLibraryHeader");
            var toggle = header.Children.OfType<ToggleSwitch>().Single();
            var library = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
            IEnumerable<Game> Cards() => library.Items.Cast<Game[]>().SelectMany(row => row);
            Require(Cards().Contains(archived) && Cards().Contains(downloading), "Home filtered games with Ready to play off.");
            header.BringIntoView();
            UpdateLayout();
            _motion = true;
            toggle.IsChecked = true;
            Require(Cards().All(game => game.Archive == null && game.SetupTransferId == null) &&
                _store.Load().Preferences.HomeReadyToPlayOnly, "Ready to play did not filter or save.");
            await VerifyHomeLibraryMotion(library);
            toggle.IsChecked = false;
            await VerifyHomeLibraryMotion(library);
            toggle.IsChecked = true;
            await VerifyHomeLibraryMotion(library);
            _motion = false;
            CancelMotion();
            var reports = Path.GetDirectoryName(preview)!;
            foreach (var (width, height) in new[] { (730, 510), (1230, 805), (1600, 900) })
            {
                var fitted = FitVerificationWindow(width, height);
                (Width, Height) = fitted;
                await WaitFor(() => Math.Abs(ClientSize.Width - fitted.Width) < 3, "Ready to play did not resize.");
                header.BringIntoView();
                UpdateLayout();
                Require(toggle.Bounds.Width > 0 && toggle.Bounds.Right <= header.Bounds.Width + 1,
                    "Ready to play overflowed the Library header.");
                Capture(Path.Combine(reports, $"home-ready-to-play-{width}.png"));
            }
            toggle.IsChecked = false;
            Require(Cards().Contains(archived) && Cards().Contains(downloading), "Turning off Ready to play did not show all games.");
            Require(HomeLibraryTiles(library).All(tile => !_viewMotion.ContainsKey(tile)),
                "Ready to play animated cards with motion disabled.");
        }
        finally
        {
            _library.Games.Remove(archived);
            _library.Games.Remove(downloading);
            _library.Preferences.HomeReadyToPlayOnly = false;
            _librarySort = originalSort;
            _motion = originalMotion;
            Save();
            (Width, Height) = originalSize;
            Render();
        }
    }

    private async Task VerifyHomeLibraryMotion(ItemsControl library)
    {
        var tile = HomeLibraryTiles(library).FirstOrDefault(_viewMotion.ContainsKey);
        Require(tile?.RenderTransform is TranslateTransform, "The library movement did not use an independent translation.");
        var moving = tile!;
        var distance = Distance();
        Require(distance > 1, "The library movement began at its final position.");
        var intermediateFrames = 0;
        var finished = new TaskCompletionSource();
        RequestAnimationFrame(Sample);
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Require(intermediateFrames >= 2 && moving.RenderTransform == null && HomeLibraryTiles(library).Contains(moving),
            $"The library movement snapped before reaching its final position ({intermediateFrames} intermediate frames).");

        double Distance() => moving.RenderTransform is TranslateTransform offset
            ? new Vector(offset.X, offset.Y).Length : 0;

        void Sample(TimeSpan _)
        {
            if (!_viewMotion.ContainsKey(moving))
            {
                finished.TrySetResult();
                return;
            }
            var remaining = Distance();
            if (remaining > .25 && remaining < distance - .25)
            {
                intermediateFrames++;
                distance = remaining;
            }
            RequestAnimationFrame(Sample);
        }
    }

    private async Task VerifyMixedLibraryScrolling(Game sample, string preview)
    {
        var originalSize = (Width, Height);
        var originalColumns = _library.Preferences.TileColumns;
        var originalSort = _librarySort;
        var reportDirectory = Path.GetDirectoryName(preview)!;
        var queue = WebTransferQueue;
        var downloadPath = queue.ReserveBrowserPath("home-library-scroll-fixture.zip", reportDirectory);
        var transferState = WebDownloadState.Active;
        queue.TrackBrowserDownload(downloadPath, () => new(42, 100, transferState),
            () => transferState = WebDownloadState.Cancelled);
        var transfer = queue.Items.Single(item => item.Stage == Path.GetDirectoryName(downloadPath));
        queue.PollBrowserDownloads();
        var games = Enumerable.Range(1, 19 - _library.Games.Count).Select(index => new Game
        {
            Title = $"A scroll fixture {index:00}", SteamId = sample.SteamId, CustomPortraitId = sample.CustomPortraitId,
            Archive = index is 1 or 3 or 7 ? new GameArchiveRecord() : null,
            SetupTransferId = index == 2 ? transfer.Id : null
        }).ToArray();
        _library.Games.AddRange(games);
        try
        {
            (Width, Height) = FitVerificationWindow(730, 510);
            _library.Preferences.TileColumns = 2;
            _librarySort = 0;
            Render();
            var header = PageBody.Children.OfType<Grid>().Single(grid => grid.Name == "HomeLibraryHeader");
            var library = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
            await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(UpdateLayout, Avalonia.Threading.DispatcherPriority.Background);
            var viewport = ContentScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var headerPosition = header.TranslatePoint(default, viewport) ??
                throw new InvalidOperationException("The mixed library heading had no scroll position.");
            ContentScroll.Offset = new Vector(0, ContentScroll.Offset.Y + headerPosition.Y);
            UpdateLayout();
            var top = ContentScroll.Offset.Y;
            try
            {
                await WaitFor(() => Card(games[0])?.Artwork != null &&
                    Card(games[1]) is { MonochromeArtwork: not null, DownloadProgress: 42 },
                    "The mixed library did not show archived artwork and the in-progress download.");
            }
            catch (InvalidOperationException error)
            {
                var archiveCard = Card(games[0]);
                var downloadCard = Card(games[1]);
                throw new InvalidOperationException($"{error.Message} Offset {top:0}, extent {ContentScroll.Extent.Height:0}. " +
                    $"Archived card {archiveCard != null}, artwork {archiveCard?.Artwork != null}. Download card {downloadCard != null}, " +
                    $"monochrome {downloadCard?.MonochromeArtwork != null}, progress {downloadCard?.DownloadProgress?.ToString() ?? "missing"}, " +
                    $"transfer {GetEntry(games[1]).TransferStatus}.", error);
            }
            var archived = Card(games[0])!;
            var downloading = Card(games[1])!;
            var archivedPicture = archived.Artwork;
            var monochrome = downloading.MonochromeArtwork;
            Capture(Path.Combine(reportDirectory, "home-library-mixed-scroll.png"));

            foreach (var fraction in new[] { .4, .7, 1d })
            {
                var bottom = ContentScroll.ScrollBarMaximum.Y;
                ContentScroll.Offset = new Vector(0, top + (bottom - top) * fraction);
                UpdateLayout();
            }
            await WaitFor(() => Card(games[0]) == null && Card(games[1]) == null,
                "Distant archived and downloading cards stayed realized after scrolling.");
            ContentScroll.Offset = new Vector(0, top);
            UpdateLayout();
            await WaitFor(() => Card(games[0])?.Artwork != null && Card(games[1])?.MonochromeArtwork != null,
                "The mixed library cards did not load after scrolling back.");
            Require(!ReferenceEquals(Card(games[0]), archived) && !ReferenceEquals(Card(games[1]), downloading) &&
                ReferenceEquals(Card(games[0])!.Artwork, archivedPicture) &&
                ReferenceEquals(Card(games[1])!.MonochromeArtwork, monochrome),
                "Recreated cards did not reuse their archived or downloading portrait.");
            Require(Card(games[1])!.DownloadProgress == 42, "Recreating the download card dropped its progress.");

            GameCard? Card(Game item) => HomeLibraryTiles(library).FirstOrDefault(tile => tile.Tag == item)?.Child as GameCard;
        }
        finally
        {
            _library.Games.RemoveAll(games.Contains);
            (Width, Height) = originalSize;
            _library.Preferences.TileColumns = originalColumns;
            _librarySort = originalSort;
            Render();
            await queue.RemoveAsync(transfer, deleteFiles: true);
        }
    }

    private async Task VerifyHomeOverflow(Game game, string preview)
    {
        var originalSize = (Width, Height);
        var originalSort = _librarySort;
        var originalColumns = _library.Preferences.TileColumns;
        var originalWindow = _library.Preferences.RecentlyPlayedMonths;
        var originalDate = game.LastPlayedUtc;
        var logoId = Guid.NewGuid().ToString("N");
        var logoPath = _store.CustomArtworkPath(logoId);
        var brightId = Guid.NewGuid().ToString("N");
        var brightPath = _store.CustomArtworkPath(brightId);
        var now = DateTime.UtcNow;
        var reports = Path.GetDirectoryName(preview)!;
        var extraGames = Enumerable.Range(1, 32).Select(index => new Game
        {
            Title = $"Sample game {index:00}",
            LastPlayedUtc = index <= 8 ? now.AddDays(-2).AddHours(-index) : index == 9 ? now.AddMonths(-4) : null,
            CustomArtworkId = index == 2 ? brightId : index <= 8 ? game.CustomArtworkId : null,
            CustomLogoId = index == 1 ? logoId : null,
            SteamId = 1_900_000_000 + index,
            PlaySeconds = index == 32 ? 60 : index == 31 ? 59 : 0
        }).ToArray();
        var extraCollections = Enumerable.Range(1, 5).Select(index => new GameCollection { Name = $"Sample collection {index}" }).ToArray();
        var portraits = Directory.CreateDirectory(Path.Combine(_store.ArtworkDirectory, "portraits"));
        var portraitPaths = extraGames.Select(sample => Path.Combine(portraits.FullName, $"{sample.SteamId}.jpg")).ToArray();
        try
        {
            game.LastPlayedUtc = now.AddMonths(-6);
            Render();
            UpdateLayout();
            Require(PageBody.Children.OfType<TextBlock>().Any(label => label.Text == "No games played in this period.") &&
                !PageBody.Children.OfType<ScrollViewer>().Any(view => view.Name == "RecentlyPlayedRow"),
                "An out-of-window game kept the recent shelf populated.");
            Capture(Path.Combine(reports, "recently-played-empty.png"));
            game.LastPlayedUtc = originalDate;
            _library.Games.AddRange(extraGames);
            _library.Collections.AddRange(extraCollections);
            using (var bitmap = new SKBitmap(440, 110))
            using (var canvas = new SKCanvas(bitmap))
            using (var font = new SKFont(SKTypeface.Default, 56))
            using (var paint = new SKPaint { Color = SKColors.White, IsAntialias = true })
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawText("Sample game 01", 0, 72, SKTextAlign.Left, font, paint);
                using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                using var logo = File.Create(logoPath!);
                png.SaveTo(logo);
            }
            using (var bright = new SKBitmap(640, 360))
            {
                bright.Erase(SKColors.White);
                using var png = bright.Encode(SKEncodedImageFormat.Png, 100);
                using var backdrop = File.Create(brightPath!);
                png.SaveTo(backdrop);
            }
            var portraitSample = _steam.CachedPortrait(game.SteamId) ?? brightPath!;
            foreach (var path in portraitPaths)
            {
                File.Copy(portraitSample, path);
            }

            Width = MinWidth;
            _library.Preferences.TileColumns = 2;
            Render();
            var overflowShelves = PageBody.Children.OfType<ScrollViewer>().ToArray();
            await WaitFor(() => overflowShelves.All(view => view.Extent.Width > view.Viewport.Width),
                "The recent shelf or the collection shelf did not overflow.");
            await VerifySmoothHomeScrolling(overflowShelves, preview);

            _library.Preferences.TileColumns = originalColumns;
            Render();
            var library = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
            var shelves = PageBody.Children.OfType<ScrollViewer>().ToArray();
            await WaitFor(() => library.Items.Cast<Game[]>().SelectMany(row => row).Count() == _library.Games.Count &&
                library.GetVisualDescendants().OfType<GameCard>().Any(card => card.Bounds.Width > 0),
                "The narrow Home layout clipped rows or omitted library games.");
            var recentShelf = shelves.Single(shelf => shelf.Name == "RecentlyPlayedRow");
            var recentCards = ((Panel)recentShelf.Content!).Children.OfType<LandscapeGameCard>().ToArray();
            Require(recentCards.Select(card => card.Title).SequenceEqual(extraGames.Take(8).Append(game).Select(entry => entry.Title)),
                "Recently played was capped, out of order, or included a game outside the window.");
            await WaitFor(() => recentCards[0].Logo is Bitmap && recentCards[0].Artwork is Bitmap, "Recent card media did not load.");
            var artworkView = recentCards[0].GetVisualDescendants().OfType<Image>()
                .Single(image => image.Source == recentCards[0].Artwork);
            Require(artworkView.GetVisualParent() is Panel artworkLayers &&
                !artworkLayers.Children.OfType<Border>().Any(border => border.Background is LinearGradientBrush),
                "The Recently played artwork still had a horizontal gradient over it.");
            var logoView = recentCards[0].GetVisualDescendants().OfType<Image>().Single(image => image.Name == "LandscapeLogo");
            Point? LogoCenter() => logoView.TranslatePoint(new Point(logoView.Bounds.Width / 2, logoView.Bounds.Height / 2), recentCards[0]);
            Require(recentCards[0].Logo is Bitmap logoBitmap && logoBitmap.PixelSize.Width <= RecentlyPlayedLogoWidth &&
                logoBitmap.PixelSize.Height <= RecentlyPlayedLogoHeight && LogoCenter() is { } center &&
                center.X < recentCards[0].Bounds.Width / 2 && Math.Abs(center.Y - recentCards[0].Bounds.Height / 2) <= 1 &&
                !recentCards[0].GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "LandscapeTitle").IsEffectivelyVisible,
                $"The bounded game logo did not sit at the centre-left or hide the title. Logo centre {LogoCenter()}, card {recentCards[0].Bounds.Size}.");
            recentCards[0].LogoVerticalPosition = 25;
            UpdateLayout();
            Require(LogoCenter() is { } raised && raised.Y - logoView.Bounds.Height / 2 >= 0 &&
                raised.Y < recentCards[0].Bounds.Height / 2 - 4,
                "Adjusting a Recently played logo did not raise it within the artwork.");
            await WaitFor(() => recentCards[1].Artwork is Bitmap, "The bright Recently played fixture artwork did not load.");
            var fallback = recentCards[1].GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "LandscapeTitle");
            Require(fallback.GetVisualParent() is Border { Background: ISolidColorBrush brush } &&
                brush.Color is { A: >= 185, R: <= 32, G: <= 32, B: <= 48 } && fallback.IsEffectivelyVisible,
                "The fallback title had no local contrast on bright Recently played artwork.");
            foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
            {
                (Width, Height) = size;
                await Task.Delay(85);
                UpdateLayout();
                await WaitFor(() => TilesFitViewport(library),
                    $"Home did not fit its library tiles to the viewport at {size.Item1}px.");
                Require(recentCards.All(card => Math.Abs(card.Bounds.Width - RecentlyPlayedCardWidth) <= 1) &&
                    recentShelf.Viewport.Width > recentCards[0].Bounds.Width &&
                    recentShelf.Extent.Width > recentShelf.Viewport.Width &&
                    PageBody.GetVisualDescendants().OfType<Button>()
                        .Any(button => button.Name == "RecentlyPlayedRowNext" && button is { IsEffectivelyVisible: true, IsEnabled: true }),
                    "Recently played cards changed with the portrait layout or lost navigation.");
                Capture(Path.Combine(reports, size.Item1 == 730 ? "home-sections.png" : $"home-sections-{size.Item1}.png"));
            }
            await VerifyHomePortraitBuffer(library, reports);
            await VerifyHomeLibraryRightEdge(library, reports);
            Width = originalSize.Width;
            ContentScroll.Offset = new Vector(0, ContentScroll.Extent.Height);
            await WaitFor(() => library.GetVisualDescendants().OfType<GameCard>().Any(card => card.Title == extraGames[^1].Title),
                "The last games could not be reached by scrolling down the Library.");
            var lastCard = library.GetVisualDescendants().OfType<GameCard>().Single(card => card.Title == extraGames[^1].Title);
            Require(lastCard.GetVisualDescendants().OfType<Border>().Any(border => border.Name == "PlaytimePill" && border.IsVisible),
                "The Home library lost its playtime pills.");
            var shortSession = library.GetVisualDescendants().OfType<GameCard>().Single(card => card.Title == extraGames[^2].Title);
            Require(shortSession.GetVisualDescendants().OfType<Border>().Any(border => border.Name == "PlaytimePill" && !border.IsVisible),
                "The Home library showed a playtime pill for a session under one minute.");
            Require(library.GetVisualDescendants().OfType<GameCard>().Count() < _library.Games.Count,
                "The scrollable Library realized every portrait at once.");

            var sort = HomeSortPicker();
            foreach (var width in new[] { 730, 1230, 1600 })
            {
                Width = width;
                await Task.Delay(40);
                sort.BringIntoView();
                UpdateLayout();
                var menu = PreferenceMenu(sort);
                sort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => menu.IsOpen && menu.RevealProgress == 1, "The Home Library sort menu did not open.");
                Require(menu.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(GameSortChoices().Select(index => GameSortLabels[index])),
                    "The Home Library did not offer the configured library sort options.");
                Capture(Path.Combine(reports, $"home-library-sort-{width}.png"));
                CaptureControl(menu, Path.Combine(reports, $"home-library-sort-menu-{width}.png"));
                menu.Close();
                await WaitFor(() => !menu.IsOpen, "The Home Library sort menu did not close.");
            }
            sort.Focus(NavigationMethod.Pointer);
            UpdateLayout();
            var homeScroll = ContentScroll.Offset.Y;
            Require(homeScroll > 0, "The Home sort fixture did not reach the Library heading.");
            await ChoosePreference(sort, "Title Z–A");
            UpdateLayout();
            Require(library.Items.Cast<Game[]>().SelectMany(row => row).SequenceEqual(SortedGames(_library.Games, 3)) &&
                _shownEntries.Select(entry => entry.Game).SequenceEqual(SortedGames(_library.Games.Where(game => game.Archive == null), 3)) &&
                shelves.All(PageBody.Children.Contains), "Sorting Home did not update the library and sidebar together.");
            Require(Math.Abs(ContentScroll.Offset.Y - homeScroll) < 1,
                $"Sorting from Home moved the page from {homeScroll} to {ContentScroll.Offset.Y}.");

            _library.Preferences.TileColumns = 1;
            Render();
            library = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
            UpdateLayout();
            ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y * .985);
            UpdateLayout();
            var sidebarScroll = ContentScroll.Offset.Y;
            Require(sidebarScroll > homeScroll, "The sidebar sort fixture did not scroll into the Library grid.");
            var sidebarSort = ((Grid)LibrarySectionHeader.Content!).Children.OfType<Button>().Last();
            sidebarSort.Focus(NavigationMethod.Pointer);
            await ChoosePreference(sidebarSort, "Title A–Z");
            UpdateLayout();
            Require(AutomationProperties.GetHelpText(HomeSortPicker()) == "Current value Title A–Z" &&
                library.Items.Cast<Game[]>().SelectMany(row => row).SequenceEqual(SortedGames(_library.Games, 0)),
                "Changing the sidebar sort did not update Home's sort picker and library rows.");
            Require(Math.Abs(ContentScroll.Offset.Y - sidebarScroll) < 1,
                $"Sorting from the sidebar moved Home from {sidebarScroll} to {ContentScroll.Offset.Y}.");
            Capture(Path.Combine(reports, "home-library-sorted-scroll.png"));

            _library.Preferences.RecentlyPlayedMonths = 12;
            Render();
            var expandedShelf = PageBody.Children.OfType<ScrollViewer>().Single(shelf => shelf.Name == "RecentlyPlayedRow");
            var expanded = ((Panel)expandedShelf.Content!).Children.OfType<LandscapeGameCard>().ToArray();
            Require(expanded.Length == recentCards.Length + 1 && expanded[^1].Title == extraGames[8].Title,
                "Home did not include the older game in the expanded Recently played window.");
        }
        finally
        {
            (Width, Height) = originalSize;
            _librarySort = originalSort;
            _library.Preferences.TileColumns = originalColumns;
            _library.Preferences.RecentlyPlayedMonths = originalWindow;
            game.LastPlayedUtc = originalDate;
            _library.Games.RemoveAll(extraGames.Contains);
            _library.Collections.RemoveAll(extraCollections.Contains);
            Render();
            File.Delete(logoPath!);
            File.Delete(brightPath!);
            foreach (var path in portraitPaths)
            {
                File.Delete(path);
            }
            PreferencesChanged?.Invoke();
            ContentScroll.Offset = default;
        }

        Button HomeSortPicker() => PageBody.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Sort library");

        bool TilesFitViewport(ItemsControl library)
        {
            if (library.Bounds.Width <= 0 || library.Items[0] is not Game[] firstRow) return false;
            return firstRow.Length == ExpectedColumns(library.Bounds.Width);

            int ExpectedColumns(double availableWidth) => Enumerable.Range(1, GameTileColumns).Last(columns =>
                columns == 1 || columns * GameTileMinimumWidth + (columns - 1) * GameTileColumnSpacing <= availableWidth);
        }
    }

    private void InstallFixturePortrait(string preview, int appId)
    {
        var source = Path.Combine(Path.GetDirectoryName(preview)!, "portrait-samples", $"{appId}.jpg");
        var target = Path.Combine(_store.ArtworkDirectory, "portraits", $"{appId}.jpg");
        File.Copy(source, target, overwrite: true);
        File.SetLastWriteTimeUtc(target, DateTime.UtcNow);
    }

    internal async Task VerifyHomeFirstRow(string preview)
    {
        InstallFixturePortrait(preview, 620);
        _library.Games.AddRange(Enumerable.Range(1, 32).Select(index => new Game
        {
            Title = $"Fixture {index:00}", LastPlayedUtc = DateTime.UtcNow, SteamId = 620
        }));
        Navigate(Page.Home);
        foreach (var scale in new[] { 137, 100, 75 })
        {
            _library.Preferences.InterfaceScalePercent = scale;
            ApplyInterfaceScale();
            (Width, Height) = (1120 * scale / 100d, 510 * scale / 100d);
            Render();
            await Task.Delay(400);
            var library = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
            var viewport = ContentScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            double Depth() => viewport.Bounds.Height - library.TranslatePoint(default, viewport)!.Value.Y;
            foreach (var depth in new[] { -20, 34, 140, 34 })
            {
                ContentScroll.Offset = new Vector(0, ContentScroll.Offset.Y + depth - Depth());
                UpdateLayout();
                Require(Math.Abs(Depth() - depth) < 2, $"Failed to position the grid at {scale}% ({Depth()}).");
                var row = library.ContainerFromIndex(0);
                Require(row is { Bounds.Height: > 0 } && library.ContainerFromIndex(library.ItemCount - 1) == null,
                    $"First row missing or entire grid realized at {scale}% with {Depth()} DIPs exposed.");
            }
            await WaitFor(() => HomeLibraryTiles(library).Any(tile => tile.Child is GameCard { Artwork: Bitmap }),
                "The approaching Library did not load any portraits.");
            Capture(scale == 137 ? preview : Path.Combine(Path.GetDirectoryName(preview)!, $"home-first-row-{scale}.png"));
            ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y);
            UpdateLayout();
            Require(library.ContainerFromIndex(0) == null && library.ContainerFromIndex(library.ItemCount - 1) != null,
                "Scrolling to the end did not release the first row or show the final row.");
        }
    }

    private async Task VerifyHomePortraitBuffer(ItemsControl library, string previews)
    {
        (Width, Height) = (730, 510);
        UpdateLayout();
        var viewport = ContentScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        var rows = library.Items.Cast<Game[]>().ToArray();
        var extent = ContentScroll.Extent.Height;
        foreach (var position in new[] { .45, .65, .45 })
        {
            ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y * position);
            UpdateLayout();
            var realized = library.GetVisualDescendants().OfType<HomeLibraryRow>()
                .ToDictionary(row => Array.FindIndex(rows, games => ReferenceEquals(games[0], row.Children[0].Tag)));
            var visible = realized.Where(entry => entry.Value.TranslatePoint(default, viewport) is { } origin &&
                origin.Y < viewport.Bounds.Height && origin.Y + entry.Value.Bounds.Height > 0).Select(entry => entry.Key).ToArray();
            Require(visible.Length > 0 && visible.Min() > 0 && visible.Max() < rows.Length - 1,
                "The Home buffer fixture did not reach the middle of the Library.");
            Require(realized.TryGetValue(visible.Min() - 1, out var above) && realized.TryGetValue(visible.Max() + 1, out _) &&
                realized.Count < rows.Length, "Home did not realize the adjacent rows on both sides of the viewport.");
            var below = realized[visible.Max() + 1];
            await WaitFor(() => above!.Children.Concat(below.Children).OfType<Border>()
                .All(tile => tile.Child is GameCard { Artwork: Bitmap }),
                "An off-screen Home row did not preload its portraits.");
            Require(Math.Abs(ContentScroll.Extent.Height - extent) < 1, "Realizing Home rows moved the scroll extent.");
        }
        Capture(Path.Combine(previews, "home-library-buffer.png"));
        await VerifyHomeMenuDismissal(library, viewport, previews);
        library.ScrollIntoView(rows.Length - 1);
        await WaitFor(() => library.ContainerFromIndex(rows.Length - 1) is { } last &&
            last.TranslatePoint(default, viewport) is { } origin && origin.Y >= -1 &&
            origin.Y + last.Bounds.Height <= viewport.Bounds.Height + 1,
            "A request to bring the last virtualized Home row into view did not reach that row.");
    }

    private async Task VerifyHomeMenuDismissal(ItemsControl library, ScrollContentPresenter viewport, string previews)
    {
        var header = PageBody.Children.OfType<Grid>().Single(grid => grid.Name == "HomeLibraryHeader");
        var sortButton = header.GetVisualDescendants().OfType<Button>().First(button => button.Focusable);
        Require(sortButton.Focus(NavigationMethod.Tab), "The Home sort button did not take focus before scrolling.");
        ContentScroll.Offset = new Vector(0, ContentScroll.ScrollBarMaximum.Y * .65);
        UpdateLayout();
        var offset = ContentScroll.Offset.Y;
        var tile = HomeLibraryTiles(library).First(item =>
            item.TranslatePoint(new Point(item.Bounds.Width / 2, item.Bounds.Height / 2), viewport) is { Y: > 25 } point &&
            point.Y < viewport.Bounds.Height - 25);
        var card = (GameCard)tile.Child!;
        var click = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), this)!.Value;
        var away = viewport.TranslatePoint(new Point(4, viewport.Bounds.Height * .6), this)!.Value;
        var menu = (FrostedContextMenu)card.ContextMenu!;
        var focusTrace = new List<string>();
        using var mouse = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        AddHandler(GotFocusEvent, TraceFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(RequestBringIntoViewEvent, TraceReveal, RoutingStrategies.Bubble, handledEventsToo: true);
        try
        {
            var rightClick = new PointerReleasedEventArgs(card, mouse, this, click, 0,
                new PointerPointProperties(), KeyModifiers.None, MouseButton.Right);
            card.RaiseEvent(new ContextRequestedEventArgs(rightClick) { RoutedEvent = ContextRequestedEvent });
            await WaitFor(() => menu.IsOpen && menu.RevealProgress == 1,
                "Right-clicking a scrolled Home tile did not open its menu.");
            var overlay = this.GetVisualDescendants().OfType<Control>()
                .Single(layer => layer.IsVisible && layer.GetType().Name == "LightDismissOverlayLayer");
            overlay.RaiseEvent(new PointerPressedEventArgs(overlay, mouse, this, away, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            await WaitFor(() => !menu.IsOpen, "Clicking outside the Home tile menu did not dismiss it.");
            UpdateLayout();
            Require(Math.Abs(ContentScroll.Offset.Y - offset) < 1,
                $"Dismissing a Home tile menu moved the page from {offset:0} to {ContentScroll.Offset.Y:0}. {String.Join("; ", focusTrace)}");
            Require(sortButton.IsFocused && ContentScroll.BringIntoViewOnFocusChange,
                "The Home tile menu did not restore focus or normal keyboard scrolling.");
            Capture(Path.Combine(previews, "home-library-menu-dismissed.png"));

            var tileButton = card.GetVisualDescendants().OfType<Button>().First();
            Require(tileButton.Focus(NavigationMethod.Tab), "A Home tile did not accept keyboard focus.");
            card.RaiseEvent(new ContextRequestedEventArgs { RoutedEvent = ContextRequestedEvent });
            await WaitFor(() => menu.IsOpen, "The focused Home tile did not open its keyboard context menu.");
            Require(ContentScroll.BringIntoViewOnFocusChange, "A keyboard-invoked Home tile menu disabled keyboard scrolling.");
            menu.Close();
            await WaitFor(() => !menu.IsOpen, "The Home keyboard context menu did not close.");
        }
        finally
        {
            RemoveHandler(GotFocusEvent, TraceFocus);
            RemoveHandler(RequestBringIntoViewEvent, TraceReveal);
            if (menu.IsOpen) menu.Close();
        }

        void TraceFocus(object? sender, FocusChangedEventArgs args)
        {
            if (args.Source is Control control)
                focusTrace.Add($"focus {control.GetType().Name} {AutomationProperties.GetName(control)} ({args.NavigationMethod}, {ContentScroll.Offset.Y:0})");
        }

        void TraceReveal(object? sender, RequestBringIntoViewEventArgs args)
        {
            if (args.Source is Control control)
                focusTrace.Add($"reveal {control.GetType().Name} {AutomationProperties.GetName(control)} ({ContentScroll.Offset.Y:0})");
        }
    }

    private async Task VerifyHomeLibraryRightEdge(ItemsControl library, string previews)
    {
        var originalSize = (Width, Height);
        var originalScale = _library.Preferences.InterfaceScalePercent;
        var viewport = ContentScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        try
        {
            foreach (var scale in new[] { 100, 125 })
            {
                _library.Preferences.InterfaceScalePercent = scale;
                ApplyInterfaceScale();
                var threshold = 205 + 54 + 4 * GameTileMinimumWidth + 3 * GameTileColumnSpacing;
                foreach (var widthOffset in new[] { -3, -1, 0, 1, 2, 3, 5, 7 })
                {
                    Width = Math.Max(MinWidth, threshold * scale / 100d + widthOffset);
                    PageBody.Children.OfType<Grid>().Single(grid => grid.Name == "HomeLibraryHeader").BringIntoView();
                    await Task.Delay(25);
                    UpdateLayout();
                    var columns = Enumerable.Range(1, GameTileColumns).Last(count =>
                        count == 1 || count * GameTileMinimumWidth + (count - 1) * GameTileColumnSpacing <= library.Bounds.Width);
                    Require(library.Items[0] is Game[] firstRow && firstRow.Length == columns,
                        $"Home did not use the largest column count that fit at {Width:0.##} DIP and {scale}% scale.");
                    var row = library.GetVisualDescendants().OfType<HomeLibraryRow>().First(grid =>
                        grid.Children.Count == columns);
                    var lastCard = row.Children[^1];
                    var portrait = (GameCard)((Border)lastCard).Child!;
                    var withinCacheLimit = portrait.Bounds.Width * EffectiveInterfaceScale * RenderScaling <= PortraitBitmapWidth;
                    Require(withinCacheLimit ? portrait.CacheMode is BitmapCache cache && cache.RenderAtScale == EffectiveInterfaceScale
                        : portrait.CacheMode == null,
                        "The buffered portrait cache did not follow the interface scale.");
                    var lastRight = lastCard.TranslatePoint(new Point(lastCard.Bounds.Width, 0), row)!.Value.X;
                    var viewportRight = lastCard.TranslatePoint(new Point(lastCard.Bounds.Width, 0), viewport)!.Value.X;
                    Require(lastRight <= row.Bounds.Width + .01 && viewportRight <= viewport.Bounds.Width + .01,
                        $"The Library's last card extended past its row at {Width:0.##} DIP and {scale}% scale. " +
                        $"Row {row.Bounds.Width:0.##}, card edge {lastRight:0.##}, viewport {viewport.Bounds.Width:0.##}, " +
                        $"card edge in viewport {viewportRight:0.##}.");
                }
                var firstRealizedRow = library.GetVisualDescendants().OfType<HomeLibraryRow>().First();
                firstRealizedRow.BringIntoView();
                UpdateLayout();
                Capture(Path.Combine(previews, $"home-library-right-edge-{scale}.png"));
            }
        }
        finally
        {
            _library.Preferences.InterfaceScalePercent = originalScale;
            ApplyInterfaceScale();
            (Width, Height) = originalSize;
        }
    }

    private async Task VerifySmoothHomeScrolling(ScrollViewer[] shelves, string preview)
    {
        Classes.Add("lg-motion");
        try
        {
            foreach (var shelf in shelves)
            {
                var arrows = PageBody.GetVisualDescendants().OfType<Button>().ToArray();
                var previous = arrows.SingleOrDefault(button => button.Name == shelf.Name + "Previous");
                var next = arrows.SingleOrDefault(button => button.Name == shelf.Name + "Next");
                Require(previous is { IsEffectivelyVisible: true, IsEnabled: false } &&
                    next is { IsEffectivelyVisible: true, IsEnabled: true }, "An overflowing shelf did not show its arrow controls.");
                next!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var maximum = shelf.Extent.Width - shelf.Viewport.Width;
                await WaitFor(() => shelf.Offset.X > 0 && shelf.Offset.X < maximum,
                    "The shelf arrow did not animate through intermediate offsets.");
                await WaitFor(() => previous!.IsEnabled, "The previous arrow did not enable after scrolling.");
                previous!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => shelf.Offset.X == 0 && !previous.IsEnabled, "The shelf did not scroll back to the start.");

                if (shelf.Name != "RecentlyPlayedRow") continue;
                var recentCards = ((Panel)shelf.Content!).Children.OfType<LandscapeGameCard>().ToArray();
                await WaitFor(() => recentCards[0].Artwork != null, "The first Recently played card had no artwork before scrolling.");
                for (var index = 0; index < recentCards.Length && next.IsEnabled; index++)
                {
                    var offset = shelf.Offset.X;
                    next.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitFor(() => shelf.Offset.X > offset, "The Recently played arrow did not advance the shelf.");
                }
                await WaitFor(() => !next.IsEnabled && Math.Abs(shelf.Offset.X - maximum) <= 1 && recentCards[0].Artwork == null,
                    "The last recently played game could not be reached, or off-screen artwork was retained.");
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, "recently-played-end.png"));
                shelf.Offset = default;
            }

            ContentScroll.Offset = default;
            UpdateLayout();
            var initial = ContentScroll.Offset.Y;
            var target = Math.Min(initial + 2 * WheelStep(ContentScroll), ContentScroll.ScrollBarMaximum.Y);
            var offsets = new List<double> { initial };
            void ObserveOffset(object? sender, AvaloniaPropertyChangedEventArgs args)
            {
                if (args.Property == ScrollViewer.OffsetProperty) offsets.Add(ContentScroll.Offset.Y);
            }
            ContentScroll.PropertyChanged += ObserveOffset;
            var source = shelves[0].GetVisualDescendants().OfType<LandscapeGameCard>().First();
            using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            void Wheel(Control element, Vector? delta = null) => element.RaiseEvent(new PointerWheelEventArgs(
                element, pointer, this, default, 0, new PointerPointProperties(), KeyModifiers.None, delta ?? new Vector(0, -1)));
            try
            {
                Wheel(source);
                Wheel(source);
                if (target > initial)
                    await WaitFor(() => ContentScroll.Offset.Y > initial && ContentScroll.Offset.Y < target,
                        "Mouse wheel input did not animate the vertical page.");
                await ScanLibrary();
                Require(source.IsAttachedToVisualTree(), "A background rescan rebuilt Home while it was scrolling.");
                await WaitFor(() => Math.Abs(ContentScroll.Offset.Y - target) < .01,
                    "Consecutive wheel inputs did not accumulate according to the OS scroll setting.");
            }
            catch (InvalidOperationException error)
            {
                throw new InvalidOperationException($"{error.Message} Target {target}, offsets [{string.Join(", ", offsets)}].", error);
            }
            finally { ContentScroll.PropertyChanged -= ObserveOffset; }
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, "home-scroll-controls.png"));

            if (SmoothScroll.GetSystemWheelUnits(horizontal: true) != null)
            {
                foreach (var shelf in shelves)
                {
                    var horizontalTarget = Math.Min(WheelStep(shelf, horizontal: true) / 2, shelf.ScrollBarMaximum.X);
                    Wheel(((Panel)shelf.Content!).Children[0], new Vector(-.5, 0));
                    await WaitFor(() => Math.Abs(shelf.Offset.X - horizontalTarget) < .01,
                        $"A fractional horizontal wheel delta did not scroll {shelf.Name} as configured in Windows.");
                    shelf.Offset = default;
                }
            }

            var modal = new ModalDialog("Scroll verification", 400);
            var tallContent = new Border { Height = 1200 };
            modal.Body.Children.Add(tallContent);
            var dismissed = ShowModal(modal);
            UpdateLayout();
            try
            {
                var modalScroll = tallContent.GetVisualAncestors().OfType<ScrollViewer>().Single();
                var modalTarget = Math.Min(WheelStep(modalScroll), modalScroll.ScrollBarMaximum.Y);
                Wheel(tallContent);
                if (modalTarget > 0)
                    await WaitFor(() => modalScroll.Offset.Y > 0 && modalScroll.Offset.Y < modalTarget,
                        "Overflowing modal content did not scroll smoothly.");
                await WaitFor(() => Math.Abs(modalScroll.Offset.Y - modalTarget) < .01, "The modal wheel animation did not settle.");
                Classes.Remove("lg-motion");
                modalScroll.Offset = default;
                Wheel(tallContent);
                Require(Math.Abs(modalScroll.Offset.Y - modalTarget) < .01,
                    "Reduce Motion changed the wheel distance or animated the scroll.");
                Require(Math.Abs(ContentScroll.Offset.Y - target) < .01, "Scrolling the modal moved the underlying page.");
            }
            finally { modal.Close(); }
            await dismissed;
        }
        finally
        {
            Classes.Remove("lg-motion");
            ContentScroll.Offset = default;
        }

        static double WheelStep(ScrollViewer viewer, bool horizontal = false) =>
            SmoothScroll.GetSystemWheelUnits(horizontal) is { } units
                ? Math.Min(horizontal ? viewer.LargeChange.Width : viewer.LargeChange.Height,
                    units * (horizontal ? viewer.SmallChange.Width : viewer.SmallChange.Height))
                : 50;
    }

    private async Task VerifyCollectionCards(GameCollection dynamicCollection, string preview)
    {
        var manual = _library.Collections.Single(collection => !collection.IsDynamic);
        var sampleCollections = Enumerable.Range(1, 6).Select(index => new GameCollection
        {
            Name = $"Collection fixture {index}",
        }).ToArray();
        var extra = new[] { 620, 1623730, 3489700 }.Select(app => new Game
        {
            Title = $"Preview {app}", SteamId = app, CollectionIds = [manual.Id, .. sampleCollections.Select(collection => collection.Id)]
        }).ToArray();
        var windowSize = (Width, Height);
        _library.Collections.AddRange(sampleCollections);
        _library.Games.AddRange(extra);
        foreach (var game in extra) InstallFixturePortrait(preview, game.SteamId);
        try
        {
            Navigate(Page.Collections);
            UpdateLayout();
            var grid = PageBody.Children.OfType<UniformGrid>().Single();
            var tiles = grid.Children.OfType<Border>()
                .Select(host => host.Child).OfType<CollectionCard>().ToArray();
            var manualTile = tiles.Single(tile => tile.Title == manual.Name);
            var dynamicTile = tiles.Single(tile => tile.Title == dynamicCollection.Name);
            var mosaic = (Grid)manualTile.Content!;
            var pictures = mosaic.Children.OfType<Panel>().SelectMany(cell => cell.Children.OfType<Image>()).ToArray();
            Require(tiles.Length == _library.Collections.Count && manualTile.GameCount == "4 games" && pictures.Length == 4 &&
                mosaic.RowDefinitions.Count == 2 && mosaic.ColumnDefinitions.Count == 2,
                "The collections overview did not use a two-by-two artwork mosaic for a multi-game collection.");
            await WaitFor(() => pictures.All(picture => picture.Source != null), "Cached collection mosaic artwork did not load.");
            Require(dynamicTile.IsDynamic && dynamicTile.GameCount == "1 game" &&
                dynamicTile.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "DynamicBadge").IsVisible &&
                !manualTile.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "DynamicBadge").IsVisible &&
                !dynamicTile.GetVisualDescendants().OfType<Button>().Any(),
                "The collection badges were incorrect or the collection card included a separate button.");
            var captures = Path.GetDirectoryName(preview)!;
            Capture(Path.Combine(captures, "collection-mosaic.png"));
            var sizes = new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) }
                .Select(size => FitVerificationWindow(size.Width, size.Height)).Distinct();
            foreach (var size in sizes)
            {
                (Width, Height) = size;
                await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3,
                    $"The Collections fixture window did not reach {size.Width} DIP.");
                var layout = "";
                try
                {
                    await WaitFor(() =>
                    {
                        var last = tiles[Math.Min(grid.Columns, tiles.Length) - 1];
                        var rightEdge = last.TranslatePoint(default, grid)?.X + last.Bounds.Width;
                        layout = $"client {ClientSize}, page {PageBody.Bounds.Width}, grid {grid.Bounds}, columns {grid.Columns}, " +
                            $"first card {tiles[0].Bounds.Size}, full row edge {rightEdge}";
                        return grid.Bounds.Width > 0 && Math.Abs(grid.Bounds.Width - PageBody.Bounds.Width) <= 1 &&
                            tiles.All(card => card.Bounds.Width > 0 && Math.Abs(card.Bounds.Width / card.Bounds.Height - 5d / 4) < .01) &&
                            rightEdge is { } edge && Math.Abs(edge - grid.Bounds.Width) <= 1;
                    }, $"Collections did not preserve its card ratio and fill the row at {size.Width} DIP.");
                }
                catch (InvalidOperationException error)
                {
                    throw new InvalidOperationException($"{error.Message} Layout was {layout}.", error);
                }
                Capture(Path.Combine(captures, $"collection-aspect-{size.Width}.png"));
                var shortBounds = await CaptureTip("IXION", "short", size.Width);
                var multilineBounds = await CaptureTip("IXION\nLast launched 30/11/2026\nArchived", "multiline", size.Width);
                var longBounds = await CaptureTip(String.Concat(Enumerable.Repeat("A long tooltip needs enough room to wrap. ", 8)),
                    "wrapped", size.Width);
                Require(shortBounds.Width < multilineBounds.Width && multilineBounds.Height > shortBounds.Height &&
                    longBounds.Width > 350 && longBounds.Width <= 481 && longBounds.Height > multilineBounds.Height,
                    $"Tooltips did not size to their content at {size.Width} DIP.");
            }
            dynamicTile.Command!.Execute(null);
            Require(_collection == dynamicCollection, "The full collection card did not open the matching collection.");

            async Task<Size> CaptureTip(string text, string description, int width)
            {
                var anchor = tiles[0];
                var original = ToolTip.GetTip(anchor);
                ToolTip.SetTip(anchor, text);
                ToolTip.SetPlacement(anchor, PlacementMode.Bottom);
                ToolTip.SetIsOpen(anchor, true);
                try
                {
                    var tip = OpenedPopups.Where(popup => popup.PlacementTarget == anchor)
                        .Select(popup => popup.Child).OfType<ToolTip>().Single();
                    await WaitFor(() => tip.Opacity == 1 && tip.Bounds.Width > 0, "The collection tooltip did not open.");
                    var label = tip.GetVisualDescendants().OfType<TextBlock>().Single(content => content.Text == text);
                    var lastLine = label.TextLayout.TextLines[^1];
                    Require(label.Bounds.Height + 1 >= label.TextLayout.Height &&
                        lastLine.FirstTextSourceIndex + lastLine.Length >= text.Length,
                        $"The {description} tooltip clipped its text at {width} DIP.");
                    CaptureControl(tip, Path.Combine(captures, $"collection-tooltip-{description}-{width}.png"));
                    return tip.Bounds.Size;
                }
                finally
                {
                    ToolTip.SetIsOpen(anchor, false);
                    ToolTip.SetPlacement(anchor, PlacementMode.Pointer);
                    ToolTip.SetTip(anchor, original);
                }
            }
        }
        finally
        {
            (Width, Height) = windowSize;
            _library.Collections.RemoveAll(sampleCollections.Contains);
            _library.Games.RemoveAll(extra.Contains);
        }
    }

    private void VerifyNavigationHistory(Game game, Game other, GameCollection collection)
    {
        ReleaseHistoryButton(forward: false);
        Require(_page == Page.Collections && _collection == null, "Mouse Back did not reopen the Collections overview.");
        ReleaseHistoryButton(forward: true);
        Require(_page == Page.Collections && _collection == collection, "Mouse Forward did not reopen the same collection.");

        SelectGame(game);
        SelectGame(other);
        ReleaseHistoryButton(forward: false);
        Require(_page == Page.Game && _game == game, "Mouse Back did not restore the previous game's details.");
        ReleaseHistoryButton(forward: true);
        Require(_page == Page.Game && _game == other, "Mouse Forward did not restore the next game's details.");
        ReleaseHistoryButton(forward: false);
        Navigate(Page.Settings);
        ReleaseHistoryButton(forward: true);
        Require(_page == Page.Settings, "Opening a new view did not discard the abandoned forward path.");

        Navigate(Page.Appearance);
        ReleaseHistoryButton(forward: false);
        Require(_page == Page.Settings, "Mouse Back did not leave Appearance.");
        ReleaseHistoryButton(forward: true);
        Require(_page == Page.Appearance, "Mouse Forward did not reopen Appearance.");

        var paged = new GameCollection { Name = "Paged collection" };
        var extras = Enumerable.Range(1, 30).Select(number =>
            new Game { Title = $"Game {number}", CollectionIds = [paged.Id] }).ToArray();
        _library.Collections.Add(paged);
        _library.Games.AddRange(extras);
        try
        {
            Navigate(Page.Collections, paged);
            UpdateLayout();
            ContentScroll.Offset = new Vector(0, 120);
            var scroll = ContentScroll.Offset;
            Require(scroll.Y > 0, "The pagination fixture could not scroll.");
            var next = PageBody.Children.OfType<WrapPanel>().SelectMany(panel => panel.Children).OfType<Button>()
                .Single(button => button.Content as string == "Next");
            next.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Require(_offset == 24, "The collection did not open its next page.");
            ReleaseHistoryButton(forward: false);
            Require(_collection == paged && _offset == 0 && ContentScroll.Offset == scroll,
                "Mouse Back did not restore the prior collection page and scroll position.");
            ReleaseHistoryButton(forward: true);
            Require(_collection == paged && _offset == 24, "Mouse Forward did not restore the next page.");
            Navigate(Page.Settings);
            _library.Collections.Remove(paged);
            ReleaseHistoryButton(forward: false);
            Require(_page == Page.Appearance, "Mouse Back tried to reopen a removed collection.");
        }
        finally
        {
            _library.Collections.Remove(paged);
            _library.Games.RemoveAll(extras.Contains);
        }
        Navigate(Page.Collections, collection);
        var savedHistory = _history.ToArray();
        var savedIndex = _historyIndex;
        try
        {
            _history.Clear();
            _history.AddRange(Enumerable.Range(0, 64).Select(offset => new HistoryEntry(new ViewLocation(Page.Home), offset)));
            _historyIndex = _history.Count - 1;
            Navigate(Page.Settings);
            Require(_history.Count == 64 && _historyIndex == 63 && _history[0].Offset == 1,
                "Adding a route at the history limit did not discard the oldest view.");
            ReleaseHistoryButton(forward: false);
            Require(_page == Page.Home, "Mouse Back failed after evicting the oldest history entry.");
            ReleaseHistoryButton(forward: true);
            Require(_page == Page.Settings, "Mouse Forward failed after evicting the oldest history entry.");
        }
        finally
        {
            _history.Clear();
            _history.AddRange(savedHistory);
            _historyIndex = savedIndex;
            ShowHistoryEntry(_history[_historyIndex], animate: false);
        }
    }

    private void VerifySteamGenreBatch()
    {
        const int firstId = Int32.MaxValue - 20;
        const int secondId = firstId + 1;
        var first = new Game { Title = "First genre fixture", SteamId = firstId };
        var same = new Game { Title = "Shared App ID genre fixture", SteamId = firstId };
        var second = new Game { Title = "Second genre fixture", SteamId = secondId };
        var manual = new Game { Title = "Manual genre fixture", SteamId = firstId, ManualGenres = true, Genres = ["Manual"] };
        var rematched = new Game { Title = "Rematched genre fixture", SteamId = secondId + 1 };
        Game[] games = [first, same, second, manual, rematched];
        _library.Games.AddRange(games);
        try
        {
            _pendingSteamGenres.Add(firstId, ["Adventure"]);
            _pendingSteamGenres.Add(secondId, ["Simulation"]);
            Require(FlushPendingSteamGenres(), "The Steam genre batch could not be saved.");
            var saved = _store.Load().Games.ToDictionary(game => game.Id);
            Require(new[] { first, same }.All(game => saved[game.Id] is { SteamGenresComplete: true, GenreSteamId: firstId } savedGame &&
                    savedGame.GenreNames.SequenceEqual(["Adventure"])) &&
                saved[second.Id].GenreSteamId == secondId && saved[second.Id].GenreNames.SequenceEqual(["Simulation"]) &&
                saved[manual.Id].GenreNames.SequenceEqual(["Manual"]) && saved[rematched.Id].Genres == null,
                "The Steam genre batch omitted eligible games or overrode a manual or rematched game.");
        }
        finally
        {
            _pendingSteamGenres.Clear();
            _library.Games.RemoveAll(games.Contains);
            Require(Save(), "The genre batch fixture could not restore the isolated library.");
        }
    }

    private async Task VerifyUnifiedSidebar(string preview)
    {
        var games = Enumerable.Range(1, 36).Select(index => new Game { Title = $"ZZ Fixture game {index:00}" }).ToArray();
        var transferGame = games[11];
        transferGame.SetupTransferId = "sidebar-fixture";
        const string transferStatus = "Waiting for the linked transfer to finish before starting setup";
        GetEntry(transferGame).SetTransferStatus(transferStatus);
        var collections = Enumerable.Range(1, 30).Select(index => new GameCollection { Name = $"ZZ Fixture collection {index:00}" }).ToArray();
        var archives = Enumerable.Range(1, 3).Select(index => new Game
        {
            Title = $"ZZ Fixture archive {index:00}",
            Archive = new GameArchiveRecord()
        }).ToArray();
        var previousSize = (Width, Height);
        var previousMotion = _motion;
        var previews = Path.GetDirectoryName(preview)!;
        _library.Games.AddRange(games);
        _library.Games.AddRange(archives);
        _library.Collections.AddRange(collections);
        try
        {
            _motion = false;
            RenderSidebar();
            UpdateLayout();
            var scrolls = LibrarySurface.GetVisualDescendants().OfType<ScrollViewer>().ToArray();
            Require(scrolls.Length == 1, $"The sidebar should have one scroll area, but has {scrolls.Length}.");
            var scroll = scrolls[0];
            var peer = new ScrollViewerAutomationPeer(scroll);
            var viewport = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().Single();
            var libraryToggle = ((Grid)LibrarySectionHeader.Content!).Children.OfType<Button>().First();
            var collectionsToggle = ((Grid)CollectionsSectionHeader.Content!).Children.OfType<Button>().First();
            foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
            {
                (Width, Height) = size;
                HomeNav.Focus();
                scroll.Offset = default;
                await WaitFor(() => scroll.Viewport.Height > 0 && InsideViewport(HomeNav) &&
                    !InsideViewport(CollectionsSectionHeader), "The expanded Library did not extend beyond the top of the sidebar.");
                var standardRowHeight = (double)this.FindResource("LG.SidebarRowHeight")!;
                await WaitFor(() => LibraryGames.GetRealizedContainers().OfType<ListBoxItem>().Any(row =>
                    InsideViewport(row) && Math.Abs(row.Bounds.Height - standardRowHeight) < 1),
                    "The sidebar did not display a game at the standard row height.");
                Require(scroll.Extent.Width <= scroll.Viewport.Width + 1 &&
                    LibraryGames.GetRealizedContainers().Count() < games.Length,
                    "The sidebar scrolled horizontally or realized offscreen games.");
                Capture(Path.Combine(previews, $"sidebar-overflow-top-{size.Item1}.png"));

                scroll.Offset = new Vector(0, 231);
                UpdateLayout();
                var transferRow = LibraryGames.GetRealizedContainers().OfType<ListBoxItem>()
                    .Single(row => row.Content is LibraryEntry entry && entry.Game == transferGame);
                Require(transferRow.Bounds.Height > 32 && transferRow.GetVisualDescendants().OfType<TextBlock>()
                    .Any(text => text.IsVisible && text.Text == transferStatus),
                    "The sidebar clipped the linked transfer status to a standard-height game row.");
                for (var step = 0; step < 5; step++)
                {
                    scroll.Offset = new Vector(0, 231 + 19 * step);
                    UpdateLayout();
                    VerifyGameRowBuffer();
                }
                Capture(Path.Combine(previews, $"sidebar-overflow-middle-{size.Item1}.png"));

                var rowNavigation = LibraryGames.GetVisualDescendants().OfType<ItemsPresenter>().Single().Panel as INavigableContainer;
                Require(rowNavigation?.GetControl(NavigationDirection.Last, null, false) is ListBoxItem lastRow &&
                    LibraryGames.IndexFromContainer(lastRow) == LibraryGames.ItemCount - 1 && InsideViewport(lastRow),
                    "Game row navigation could not bring the last game into the shared viewport.");

                AddGame.BringIntoView();
                await WaitFor(() => InsideViewport(AddGame) && !InsideViewport(HomeNav),
                    "Bringing Add new game into view did not scroll the entire sidebar.");
                Require(LibraryGames.GetRealizedContainers().OfType<ListBoxItem>().Any(row =>
                    row.Content is LibraryEntry entry && entry.Game == games[^1] && InsideViewport(row)),
                    "The last game was clipped out of the expanded Library.");

                var collectionsTop = LibraryCollections.TranslatePoint(default, viewport)!.Value.Y + scroll.Offset.Y;
                scroll.Offset = new Vector(0, collectionsTop - viewport.Bounds.Height - 16);
                UpdateLayout();
                var approachingCollections = LibraryCollections.GetRealizedContainers().OfType<ListBoxItem>().ToArray();
                Require(approachingCollections.Length == 2 && approachingCollections.All(row =>
                    row.TranslatePoint(default, viewport) is { } position && position.Y >= viewport.Bounds.Height &&
                    row.Content is SidebarCollection { Icon: { } icon } && row.ContextMenu != null &&
                    row.GetVisualDescendants().OfType<SymbolIcon>().Any(symbol => Equals(symbol.Data, icon)) &&
                    ControlAutomationPeer.CreatePeerForElement(row).IsOffscreen()),
                    $"The sidebar did not prepare the first two collection rows and icons below the viewport. Realized {approachingCollections.Length} rows.");
                var collectionPoint = approachingCollections[0].TranslatePoint(new Point(12, 2), this)!.Value;
                Require((this.InputHitTest(collectionPoint) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != approachingCollections[0],
                    "A buffered collection row received pointer input below the sidebar viewport.");
                Capture(Path.Combine(previews, $"sidebar-overflow-before-collections-{size.Item1}.png"));

                scroll.Offset += new Vector(0, 50);
                UpdateLayout();
                Require(InsideViewport(approachingCollections[0]) &&
                    approachingCollections[1].TranslatePoint(default, viewport) is { } secondCollection &&
                    secondCollection.Y < viewport.Bounds.Height &&
                    approachingCollections.All(row => !ControlAutomationPeer.CreatePeerForElement(row).IsOffscreen()),
                    "The next wheel step did not reveal the already prepared collection rows.");
                Capture(Path.Combine(previews, $"sidebar-overflow-entering-collections-{size.Item1}.png"));

                var archiveTop = ArchivedGames.TranslatePoint(default, viewport)!.Value.Y + scroll.Offset.Y;
                scroll.Offset = new Vector(0, archiveTop - viewport.Bounds.Height - 16);
                UpdateLayout();
                var approachingArchives = ArchivedGames.GetRealizedContainers().OfType<ListBoxItem>().ToArray();
                var archiveDetails = approachingArchives.Select(row =>
                    $"{ArchivedGames.IndexFromContainer(row)} at {row.TranslatePoint(default, viewport)?.Y:0.##}, " +
                    $"requested {row.Content is LibraryEntry { Requested: true }}, " +
                    $"clipped {row.ClipToBounds}, offscreen {ControlAutomationPeer.CreatePeerForElement(row).IsOffscreen()}");
                Require(approachingArchives.Length == 2 && approachingArchives.All(row =>
                    row.TranslatePoint(default, viewport) is { } position && position.Y >= viewport.Bounds.Height &&
                    row.Content is LibraryEntry { Requested: true } && ControlAutomationPeer.CreatePeerForElement(row).IsOffscreen()),
                    "The sidebar did not prepare the approaching Archived rows and their icons outside the viewport. " +
                    $"Viewport {viewport.Bounds.Height}, offset {scroll.Offset.Y}, archive top {archiveTop}, " +
                    $"realized {approachingArchives.Length}: {string.Join("; ", archiveDetails)}.");
                var offscreenPoint = approachingArchives[0].TranslatePoint(new Point(12, 2), this)!.Value;
                Require((this.InputHitTest(offscreenPoint) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != approachingArchives[0],
                    "A buffered Archived row received pointer input below the sidebar viewport.");
                Capture(Path.Combine(previews, $"sidebar-overflow-before-archived-{size.Item1}.png"));

                scroll.Offset += new Vector(0, 50);
                UpdateLayout();
                Require(InsideViewport(approachingArchives[0]) &&
                    approachingArchives[1].TranslatePoint(default, viewport) is { } secondArchive && secondArchive.Y < viewport.Bounds.Height &&
                    approachingArchives.All(row => !ControlAutomationPeer.CreatePeerForElement(row).IsOffscreen()),
                    "The next wheel step did not reveal the already prepared Archived rows.");

                Require(SettingsNav.Focus(NavigationMethod.Tab), "Keyboard focus could not reach Settings.");
                await WaitFor(() => InsideViewport(SettingsNav) && InsideViewport(AddCollection) && !InsideViewport(HomeNav),
                    "Keyboard focus did not scroll the sidebar to the Collections footer and Settings.");
                Require(LibraryCollections.GetRealizedContainers().OfType<ListBoxItem>().Any(row =>
                    row.Content is SidebarCollection entry && entry.Collection == collections[^1] && InsideViewport(row)),
                    "The last collection was clipped out of the expanded Collections list.");
                Require(ArchivedGames.GetRealizedContainers().OfType<ListBoxItem>().Any(row =>
                    row.Content is LibraryEntry entry && entry.Game == archives[^1] && InsideViewport(row)),
                    "The last archived game was clipped above Settings at the bottom of the sidebar.");
                Capture(Path.Combine(previews, $"sidebar-overflow-bottom-{size.Item1}.png"));
                Require(peer.IsControlElement() && peer.GetName() == "Launcher sidebar" &&
                    peer.VerticallyScrollable && !peer.HorizontallyScrollable,
                    "The launcher sidebar did not expose its shared scroll area to automation.");
                peer.SetScrollPercent(ScrollPatternIdentifiers.NoScroll, 0);
                await WaitFor(() => InsideViewport(HomeNav), "Automation did not scroll the sidebar back to the top.");

                var expandedExtent = scroll.Extent.Height;
                libraryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => !LibrarySection.IsVisible && CollectionsSection.IsVisible &&
                    InsideViewport(CollectionsSectionHeader) && scroll.Extent.Height < expandedExtent - 500,
                    "Collapsing Library did not remove its full height from the shared scroll area.");
                scroll.Offset = new Vector(0, 30);
                UpdateLayout();
                Require(scroll.Offset.Y > 0 && InsideViewport(libraryToggle), "The scrolled Library heading was outside the viewport.");
                libraryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                UpdateLayout();
                await WaitFor(() => InsideViewport(libraryToggle) && LibraryGames.GetRealizedContainers().OfType<ListBoxItem>()
                    .Any(row => LibraryGames.IndexFromContainer(row) == 0 && InsideViewport(row)),
                    "Expanding Library while scrolled did not keep the heading and first game in view.");
                libraryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                collectionsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => !CollectionsSection.IsVisible && InsideViewport(SettingsNav) &&
                    scroll.Extent.Height <= scroll.Viewport.Height + 1, "Collapsed sections still reserved sidebar scroll space.");
                Capture(Path.Combine(previews, $"sidebar-both-collapsed-{size.Item1}.png"));
                collectionsToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                libraryToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => LibrarySection.IsVisible && CollectionsSection.IsVisible &&
                    scroll.Extent.Height >= expandedExtent - 1, "Reopening the sections did not restore their full height.");
            }
            HomeNav.Focus();
            scroll.Offset = default;

            bool InsideViewport(Control control) =>
                control.TranslatePoint(default, viewport) is { } position && position.Y >= -1 &&
                position.Y + control.Bounds.Height <= viewport.Bounds.Height + 1 && control.Bounds.Height > 0;

            void VerifyGameRowBuffer()
            {
                var rows = LibraryGames.GetRealizedContainers().OfType<ListBoxItem>()
                    .ToDictionary(row => LibraryGames.IndexFromContainer(row));
                var visible = rows.Where(pair => pair.Value.TranslatePoint(default, viewport) is { } position &&
                        position.Y + pair.Value.Bounds.Height > 0 && position.Y < viewport.Bounds.Height)
                    .Select(pair => pair.Key).ToArray();
                Require(visible.Length > 0, "The scrolled sidebar had no visible game rows.");
                var first = visible.Min();
                var last = visible.Max();
                Require(first > 0 && rows.ContainsKey(first - 1) && last < LibraryGames.ItemCount - 1 && rows.ContainsKey(last + 1),
                    $"The sidebar did not preload a game row on each side of the viewport at offset {scroll.Offset.Y}. " +
                    $"Visible indexes {first}–{last}, realized indexes {string.Join(", ", rows.Keys)}.");
                Require(rows.Count <= visible.Length + 4, "The sidebar realized games beyond its row buffer.");
            }
        }
        finally
        {
            foreach (var game in games) _library.Games.Remove(game);
            foreach (var archive in archives) _library.Games.Remove(archive);
            foreach (var collection in collections) _library.Collections.Remove(collection);
            _motion = previousMotion;
            (Width, Height) = previousSize;
            RenderSidebar();
        }
    }

    private async Task VerifySidebarCollections(GameCollection dynamicCollection, string preview)
    {
        var manual = _library.Collections.Single(collection => !collection.IsDynamic);
        var windowSize = (Width, Height);
        var windowPosition = this.Position;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var motion = Classes.Contains("lg-motion");
        var motionEnabled = _motion;
        var sortMode = _sort;
        var archiveSort = _archivedSort;
        var played = new Game { Title = "ZZ Sidebar sample", PlaySeconds = 1000000, CollectionIds = [manual.Id], IsModded = true };
        var firstArchive = new Game { Title = "AAA Sidebar archive", Archive = new GameArchiveRecord() };
        var lastArchive = new Game { Title = "ZZZ Sidebar archive", Archive = new GameArchiveRecord() };
        _library.Games.Add(played);
        _library.Games.Add(firstArchive);
        _library.Games.Add(lastArchive);
        try
        {
            if (screen != null) this.Position = new PixelPoint(screen.WorkingArea.X + 16, screen.WorkingArea.Y + 16);
            _sort = 0;
            _motion = false;
            HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            var homeLibrary = PageBody.Children.OfType<ItemsControl>().Single(control => control.Name == "HomeLibraryGrid");
            Require(homeLibrary.Items.Cast<Game[]>().Sum(row => row.Length) == _library.Games.Count,
                "Home did not show all games in its Library section.");
            foreach (var button in new[] { AddGame, AddCollection })
                Require(button.Content is StackPanel { Children: [SymbolIcon plus, TextBlock { Text: "Add new" }] } &&
                    Equals(plus.Data, this.FindResource("LG.Icon.Plus")), "The Add new action did not put the plus before its text.");
            var libraryHeader = (Grid)LibrarySectionHeader.Content!;
            var collapse = libraryHeader.Children.OfType<Button>().First();
            collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!LibrarySection.IsVisible && CollectionsSection.IsVisible, "Collapsing Library hid the wrong sidebar section.");
            collapse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(LibrarySection.IsVisible, "The Library sidebar section could not be expanded again.");
            AddCollection.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ActiveModDialog is { } collectionType &&
                collectionType.Body.Children.OfType<Button>().Select(AutomationProperties.GetName)
                    .SequenceEqual(["Manual collection", "Dynamic collection"]), "Add new did not offer manual and dynamic collections.");
            DialogHost.DismissTop();
            var librarySort = PageBody.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Sort library");
            await ChoosePreference(librarySort, "Title Z–A");
            await WaitFor(() => _shownEntries[0].Game == played && PageBody.Children.OfType<ItemsControl>()
                .Single(control => control.Name == "HomeLibraryGrid").Items.Cast<Game[]>().SelectMany(row => row)
                .SequenceEqual(SortedGames(_library.Games, 3)),
                "The Library sort did not reorder both lists while keeping archived games on Home.");
            await ChoosePreference(PageBody.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Sort library"), "Title A–Z");
            var archivedSort = ((Grid)ArchivedSectionHeader.Content!).Children.OfType<Button>().Last();
            archivedSort.BringIntoView();
            await ChoosePreference(archivedSort, "Title Z–A");
            Require(_shownArchivedEntries.First().Game == lastArchive && _librarySort == 0 &&
                _shownEntries.All(entry => entry.Game != firstArchive && entry.Game != lastArchive),
                "The Archived sort did not reorder only the archived games.");
            Navigate(Page.Collections, manual);
            foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
            {
                (Width, Height) = FitVerificationWindow(size.Item1, size.Item2);
                await Task.Delay(40);
                UpdateLayout();
                var tile = _cardGrid!.Children.OfType<Border>().Single(host => host.Tag == played).Child as GameCard;
                Require(tile is { IsModded: true }, "The modded portrait did not show its indicator.");
                var badge = tile!.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "ModdedBadge");
                using var bright = MakePortrait(Brushes.White);
                using var dark = MakePortrait(Brushes.Black);
                tile.Artwork = dark;
                CaptureControl(tile, Path.Combine(Path.GetDirectoryName(preview)!, $"modded-portrait-dark-{size.Item1}.png"));
                tile.Artwork = bright;
                CaptureControl(tile, Path.Combine(Path.GetDirectoryName(preview)!, $"modded-portrait-light-{size.Item1}.png"));
                var wrench = (SymbolIcon)badge.Child!;
                Require(badge is
                {
                    IsVisible: true, IsHitTestVisible: false, Background: ISolidColorBrush { Color.A: 255 },
                    BorderBrush: not null, BorderThickness.Top: > 0
                } && wrench.Foreground is ISolidColorBrush { Color: var colour } && colour == Colors.White && wrench.Opacity == 1 &&
                    Math.Abs(badge.Bounds.Width - (tile.Bounds.Width < 64 ? 22 : 26)) <= 1,
                    $"The modded portrait did not show the bordered white wrench. Badge {badge.Bounds.Size}, " +
                    $"tile {tile.Bounds.Width:0.##}, fill {badge.Background}, border {badge.BorderBrush}, icon {wrench.Foreground}.");
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"modded-collection-{size.Item1}.png"));
                tile.Artwork = null;
            }
            Navigate(Page.Collections);
            LibraryCollections.SelectedItem = _shownCollections.Single(item => item.Collection == manual);
            Require(_collection == manual && PageTitle.Text == manual.Name && LibraryGames.SelectedItem == null,
                "Selecting a sidebar collection did not open it.");
            var previews = Path.GetDirectoryName(preview)!;
            foreach (var size in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
            {
                _motion = true;
                Classes.Add("lg-motion");
                (Width, Height) = FitVerificationWindow((int)size.Width, (int)size.Height);
                await Task.Delay(40);
                UpdateLayout();
                await VerifySidebarReveal(LibrarySectionHeader, LibrarySectionClip, LibrarySection, "library");
                await VerifySidebarReveal(CollectionsSectionHeader, CollectionsSectionClip, CollectionsSection, "collections");
                ArchivedSectionHeader.BringIntoView();
                await VerifySidebarReveal(ArchivedSectionHeader, ArchivedSectionClip, ArchivedSection, "archived");
                UpdateLayout();
                SidebarScroll.Offset = new Vector(0, Math.Max(0, SidebarScroll.Extent.Height - SidebarScroll.Viewport.Height));
                var standardRowHeight = (double)this.FindResource("LG.SidebarRowHeight")!;
                var selectedRows = 0;
                Require(LibraryGames.TranslatePoint(new Point(0, LibraryGames.Bounds.Height), SidebarLists)!.Value.Y <
                    LibraryCollections.TranslatePoint(default, SidebarLists)!.Value.Y,
                    "Collections did not follow the Library in the shared sidebar.");
                Require(CollectionsSection.TranslatePoint(new Point(0, CollectionsSection.Bounds.Height), SidebarLists)!.Value.Y <
                    ArchivedGames.TranslatePoint(default, SidebarLists)!.Value.Y,
                    "Archived did not follow Collections in the shared sidebar.");
                for (var index = 0; index < ArchivedGames.ItemCount; index++)
                {
                    await WaitFor(() => ArchivedGames.ContainerFromIndex(index) is ListBoxItem { Bounds.Height: > 0 },
                        $"The Archived list did not realize row {index} at {ClientSize} DIPs.");
                    var row = (ListBoxItem)ArchivedGames.ContainerFromIndex(index)!;
                    Require(Math.Abs(row.Bounds.Height - standardRowHeight) < 1,
                        $"The Archived row {index} measured {row.Bounds.Height} DIPs. Expected {standardRowHeight}.");
                }
                Capture(Path.Combine(previews, $"sidebar-archived-{size.Width}.png"));
                for (var index = 0; index < LibraryCollections.ItemCount; index++)
                {
                    LibraryCollections.ScrollIntoView(index);
                    await WaitFor(() => LibraryCollections.ContainerFromIndex(index) is ListBoxItem { Bounds.Height: > 0 },
                        $"The Collections list did not realize row {index} at width {size.Width}.");
                    var row = (ListBoxItem)LibraryCollections.ContainerFromIndex(index)!;
                    Require(Math.Abs(row.Bounds.Height - standardRowHeight) < 1,
                        $"The collection row {index} did not match the shared sidebar row height.");
                    if (row.IsSelected) selectedRows++;
                    var item = (SidebarCollection)row.Content!;
                    var icon = row.GetVisualDescendants().OfType<SymbolIcon>().Single();
                    var expected = item.Collection.IsDynamic
                        ? LucideIconCatalog.Find("flag-triangle-right")?.Geometry
                        : this.FindResource("LG.Icon.Library");
                    Require(Math.Abs(icon.Bounds.Width - 14) <= 1 && Math.Abs(icon.Bounds.Height - 14) <= 1 &&
                        Equals(icon.Data, expected), $"The {item.Title} sidebar icon did not match its collection type " +
                        $"(size {icon.Bounds.Size}, matching symbol {Equals(icon.Data, expected)}).");
                }
                Require(selectedRows == 1, "The sidebar did not select the open collection.");
                Capture(Path.Combine(previews, $"sidebar-collections-{size.Width}.png"));
                var picker = SortPicker();
                var menu = PreferenceMenu(picker);
                picker.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(menu.IsOpen && menu.RevealProgress < 1, "The collection sort menu did not start its reveal.");
                await WaitFor(() => menu.RevealProgress == 1, "The collection sort menu did not finish revealing.");
                VerifyMenuTheme(menu, Path.Combine(previews, $"collection-sort-menu-{size.Width}.png"));
                menu.Close();
                await WaitFor(() => !menu.IsOpen, "The collection sort menu did not collapse.");
                await VerifySortMotion(previews, size.Width);
            }
        }
        finally
        {
            _library.Games.Remove(played);
            _library.Games.Remove(firstArchive);
            _library.Games.Remove(lastArchive);
            _sort = sortMode;
            _archivedSort = archiveSort;
            PreferencesChanged?.Invoke();
            _motion = motionEnabled;
            Classes.Set("lg-motion", motion);
            (Width, Height) = windowSize;
            this.Position = windowPosition;
            Navigate(Page.Collections, dynamicCollection);
        }

        static RenderTargetBitmap MakePortrait(IBrush background)
        {
            var bitmap = new RenderTargetBitmap(new PixelSize(40, 60));
            using var drawing = bitmap.CreateDrawingContext();
            drawing.FillRectangle(background, new Rect(0, 0, 40, 60));
            return bitmap;
        }

        async Task VerifySidebarReveal(ContentControl header, Border clip, Grid section, string name)
        {
            var buttons = ((Grid)header.Content!).Children.OfType<Button>().ToArray();
            var heading = ((StackPanel)buttons[0].Content!).Children.OfType<TextBlock>().Single();
            var sort = (TextBlock)buttons[1].Content!;
            Require(heading.FontSize == (double)this.FindResource("LG.Font.12")! && heading.FontWeight == FontWeight.SemiBold &&
                sort.FontSize == (double)this.FindResource("LG.Font.11")! && sort.FontWeight == FontWeight.Light &&
                Math.Abs(heading.TranslatePoint(new Point(0, heading.Bounds.Height / 2), header)!.Value.Y -
                    sort.TranslatePoint(new Point(0, sort.Bounds.Height / 2), header)!.Value.Y) <= 1,
                "The sidebar section and sort labels did not share the prescribed sizing and centre alignment.");
            var expanded = clip.Bounds.Height;
            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => clip.Bounds.Height > 0 && clip.Bounds.Height < expanded,
                $"The {name} sidebar did not animate its collapse.");
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"sidebar-{name}-collapse-{Width:0}.png"));
            await WaitFor(() => !section.IsVisible && clip.Bounds.Height == 0, $"The {name} sidebar did not finish collapsing.");
            buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => clip.Bounds.Height > 0 && clip.Bounds.Height < expanded,
                $"The {name} sidebar did not animate its reveal.");
            await WaitFor(() => clip.Bounds.Height >= expanded && Double.IsNaN(section.Height),
                $"The {name} sidebar did not finish opening.");
        }
        async Task VerifySortMotion(string previews, double width)
        {
            var beforeSort = MemberCards();
            var originalPosition = Position(beforeSort.Single(card => card.Title == played.Title));
            var firstSlot = Position(beforeSort[0]);
            var remainingTravel = new List<double>();
            var sortPicker = SortPicker();
            PreferenceMenu(sortPicker).Closed += (_, _) =>
            {
                if (_cardGrid is not { Children.Count: > 0 } grid ||
                    grid.Children[0].RenderTransform is not TranslateTransform translation) return;

                RecordTravel();
                translation.PropertyChanged += (_, _) => RecordTravel();

                void RecordTravel() => remainingTravel.Add(new Vector(translation.X, translation.Y).Length);
            };
            await SelectPreferenceOption(sortPicker, "Playtime");
            await WaitFor(() => _sort == 2, "Selecting a sort option did not update the collection.");
            var mostPlayed = MemberCards()[0];
            Require(AutomationProperties.GetHelpText(SortPicker()) == "Current value Playtime" &&
                mostPlayed.Title == played.Title,
                "The shared sort picker did not apply or display the chosen collection order.");
            await WaitFor(() => PositionsBetween(Position(mostPlayed), originalPosition, firstSlot),
                "The sorted collection tile did not move between its previous and new slots.");
            Capture(Path.Combine(previews, $"collection-sort-moving-{width}.png"));
            await WaitFor(() => _cardGrid?.Children[0].RenderTransform == null && (Position(mostPlayed) - firstSlot).Length < 4,
                "The sorted collection tile did not settle in its new slot.");
            var recordedTravel = string.Join(", ", remainingTravel.Select(distance => distance.ToString("0.##", CultureInfo.InvariantCulture)));
            Require(remainingTravel.Count >= 2 &&
                remainingTravel.Zip(remainingTravel.Skip(1)).All(pair => pair.Second <= pair.First + .01),
                $"The sorted tile jumped away from its destination while finishing at width {width} ({recordedTravel}).");
            Capture(Path.Combine(previews, $"collection-sort-settled-{width}.png"));

            _motion = false;
            Classes.Remove("lg-motion");
            await SelectPreferenceOption(SortPicker(), "Title A–Z");
            await WaitFor(() => _sort == 0, "The reduced-motion sort did not apply.");
            var restoredCard = MemberCards().Single(card => card.Title == played.Title);
            Require(_cardGrid?.Children[^1].RenderTransform == null && (Position(restoredCard) - originalPosition).Length < 4,
                "With motion disabled, the sorted card did not immediately reach its destination.");
            Capture(Path.Combine(previews, $"collection-sort-reduced-motion-{width}.png"));
        }

        Button SortPicker() => PageBody.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Sort collection");

        GameCard[] MemberCards()
        {
            UpdateLayout();
            return PageBody.Children.OfType<UniformGrid>().Single().GetVisualDescendants().OfType<GameCard>().ToArray();
        }

        Vector Position(GameCard card) => card.TranslatePoint(default, PageBody)!.Value;

        static bool PositionsBetween(Vector current, Vector start, Vector end) =>
            (current - start).Length > 4 && (current - end).Length > 4;
    }

    private void ReleaseHistoryButton(bool forward)
    {
        var pointer = new Pointer(0, PointerType.Mouse, true);
        var properties = new PointerPointProperties(RawInputModifiers.None,
            forward ? PointerUpdateKind.XButton2Released : PointerUpdateKind.XButton1Released);
        var released = new PointerReleasedEventArgs(MainArea, pointer, this, default, 0, properties, KeyModifiers.None,
            forward ? MouseButton.XButton2 : MouseButton.XButton1);
        MainArea.RaiseEvent(released);
        Require(released.Handled, "The launcher did not handle a mouse navigation button.");
    }

    private async Task VerifySearchMotion()
    {
        SearchBox.Text = "legacy";
        ShowSearchResults();
        UpdateLayout();
        var one = SearchDropdown.Bounds.Height;
        SearchBox.Text = "genre:";
        ShowSearchResults();
        UpdateLayout();
        var two = SearchDropdown.Bounds.Height;
        Require(one > 0 && two > one, "The dropdown did not size immediately with motion disabled.");
        CloseSearch();

        _motion = true;
        Classes.Set("lg-motion", true);
        try
        {
            SearchBox.Text = "legacy";
            ShowSearchResults();
            UpdateLayout();
            Require(SearchDropdown.Bounds.Height < one, "The dropdown opened at full height with motion enabled.");
            var top = SearchDropdown.TranslatePoint(default, SearchBox)?.Y;
            await WaitFor(() => SearchDropdown.Bounds.Height == one, "The opening reveal did not settle at one result.");
            Require(SearchDropdown.TranslatePoint(default, SearchBox)?.Y == top, "The opening reveal moved the top edge.");

            SearchBox.Text = "genre:";
            ShowSearchResults();
            await WaitFor(() => SearchDropdown.Bounds.Height > one && SearchDropdown.Bounds.Height < two,
                "Adding a result did not animate the dropdown height.");
            var expanding = SearchDropdown.Bounds.Height;
            SearchBox.Text = "legacy";
            ShowSearchResults();
            UpdateLayout();
            Require(SearchDropdown.Bounds.Height == expanding, "Changing results during an animation caused a jump.");
            await WaitFor(() => SearchDropdown.Bounds.Height == one, "An interrupted resize did not settle at the latest result count.");
        }
        finally
        {
            CloseSearch();
            _motion = false;
            Classes.Set("lg-motion", false);
        }
    }

    private async Task VerifyRenderingPreference(string preview)
    {
        var section = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .Single(control => Equals(control.Header, "Performance"));
        var toggle = section.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(control => AutomationProperties.GetName(control) == "Hardware rendering");
        var priority = section.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(control => AutomationProperties.GetName(control) == "Set process priority");
        var overlay = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .SingleOrDefault(control => Equals(control.Header, "Loosey Overlay"));
        var screenshots = overlay?.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(control => AutomationProperties.GetName(control) == "Capture screenshots");
        var shutter = overlay?.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(control => AutomationProperties.GetName(control) == "Shutter sound");
        Require(WindowsGameCapture.IsAvailable == (screenshots != null),
            "Loosey Overlay availability did not match Windows Graphics Capture support.");
        Require(screenshots == null || screenshots.IsChecked == false, "Loosey Overlay did not start off.");
        Require(shutter == null || shutter is { IsChecked: true, IsEffectivelyEnabled: false },
            "The shutter sound preference did not default to on or wait for capture to be enabled.");
        Require(priority.IsChecked == false, "Set process priority did not default to off under Performance.");
        Require(toggle.IsChecked == true && section.GetVisualDescendants().Contains(toggle),
            "Hardware rendering did not default to on under Performance.");
        var notice = section.GetVisualDescendants().OfType<TextBlock>()
            .Single(label => label.Text?.Contains("GPU resources", StringComparison.Ordinal) == true);
        Require(notice.Text is { } text && text.Contains("game performance on lower-end devices", StringComparison.Ordinal) &&
            text.Contains("Quit and reopen", StringComparison.Ordinal), "The rendering preference needs performance and restart help.");
        var reports = Path.GetDirectoryName(preview)!;
        var previousSize = new Size(Width, Height);
        try
        {
            foreach (var size in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
            {
                Width = size.Width;
                Height = size.Height;
                await Task.Delay(85);
                UpdateLayout();
                if (size.Width == 730) section.BringIntoView();
                Capture(Path.Combine(reports, $"app-behaviour-{size.Width}.png"));
                CaptureControl(section, Path.Combine(reports, $"app-behaviour-performance-{size.Width}.png"));
                if (size.Width == 1230)
                {
                    priority.IsChecked = true;
                    Require(_store.Load().Preferences.SetProcessPriority && !DialogHost.HasModal,
                        "Turning on Set process priority did not save immediately without prompting for a restart.");
                    CaptureControl(section, Path.Combine(reports, "app-behaviour-performance-enabled.png"));
                    priority.IsChecked = false;
                    Require(!_store.Load().Preferences.SetProcessPriority, "Set process priority could not be turned off.");
                }
                if (overlay != null && screenshots != null && shutter != null)
                {
                    overlay.BringIntoView();
                    await Task.Delay(85);
                    Capture(Path.Combine(reports, $"app-behaviour-loosey-overlay-{size.Width}.png"));
                    if (size.Width == 1230)
                    {
                        screenshots.IsChecked = true;
                        Require(_store.Load().Preferences.EnableLooseyOverlay && _captureShortcut == null,
                            "The screenshot opt-in did not save, or installed a hook without a game.");
                        Require(shutter.IsEffectivelyEnabled, "Enabling capture did not make the shutter setting available.");
                        CaptureControl(overlay, Path.Combine(reports, "app-behaviour-loosey-overlay-enabled.png"));
                        shutter.IsChecked = false;
                        Require(_store.Load().Preferences.DisableCaptureShutterSound, "Turning off the shutter sound did not save.");
                        CaptureControl(overlay, Path.Combine(reports, "app-behaviour-loosey-overlay-muted.png"));
                        await VerifyCaptureNoticeAppearance(reports);
                        shutter.IsChecked = true;
                        Require(!_store.Load().Preferences.DisableCaptureShutterSound, "Turning on the shutter sound did not save.");
                        screenshots.IsChecked = false;
                        Require(!_store.Load().Preferences.EnableLooseyOverlay && !shutter.IsEffectivelyEnabled,
                            "Turning off screenshots did not save or disable the shutter option.");
                    }
                    if (size.Width == 730) section.BringIntoView();
                }
                toggle.IsChecked = false;
                Require(_store.Load().Preferences.DisableHardwareRendering, "Turning off hardware rendering was not saved.");
                var prompt = RenderingRestartPrompt();
                var later = RestartButton(prompt, "Later");
                await WaitFor(() => later.IsFocused, "The restart prompt did not focus Later.");
                Capture(Path.Combine(reports, $"hardware-rendering-restart-{size.Width}.png"));
                if (size.Width == 1230)
                {
                    var game = Guid.NewGuid().ToString();
                    _playing.Add(game);
                    try
                    {
                        RestartButton(prompt, "Restart now").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Require(DialogHost.HasModal && prompt.Body.Children.OfType<TextBlock>().Any(label => label.IsVisible &&
                            label.Text?.Contains("running games", StringComparison.Ordinal) == true),
                            "Restart did not wait for the running game.");
                    }
                    finally { _playing.Remove(game); }
                }
                later.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!DialogHost.HasModal && _store.Load().Preferences.DisableHardwareRendering,
                    "Deferring restart did not keep the saved rendering change.");
                toggle.IsChecked = true;
                Require(!_store.Load().Preferences.DisableHardwareRendering, "Re-enabling hardware rendering was not saved.");
                RenderingRestartPrompt();
                DialogHost.DismissTop();
            }
            toggle.IsChecked = false;
            RenderingRestartPrompt();
            DialogHost.DismissTop();
        }
        finally
        {
            Width = previousSize.Width;
            Height = previousSize.Height;
            UpdateLayout();
        }

        ModalDialog RenderingRestartPrompt()
        {
            UpdateLayout();
            var prompt = DialogHost.GetVisualDescendants().OfType<ModalDialog>()
                .Single(dialog => AutomationProperties.GetName(dialog) == "Restart Loosey Launcher?");
            Require(RestartButton(prompt, "Restart now").IsEnabled, "The restart action was missing.");
            return prompt;
        }

        static Button RestartButton(ModalDialog dialog, string label) =>
            dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, label));
    }

    private async Task VerifyCaptureNoticeAppearance(string reports)
    {
        var center = this.PointToScreen(new Point(Bounds.Width / 2, Bounds.Height / 2));
        var target = new CaptureWindow(0, Environment.ProcessId, center);
        var prefs = _library.Preferences;
        await CaptureNotice(CaptureNoticeKind.Ready, "Active · F12 to capture", "loosey-overlay-notice.png");
        await CaptureNotice(CaptureNoticeKind.Saved, "Screenshot saved", "loosey-overlay-saved.png");

        var previous = (prefs.InterfaceFont, prefs.InterfaceFontSize, prefs.InterfaceScalePercent, prefs.Colourway,
            prefs.WidgetRadius, prefs.WidgetShadowStrength, prefs.DisableTranslucency, prefs.ReduceMotion, prefs.DefaultAccentColour);
        try
        {
            prefs.InterfaceFont = "Consolas";
            prefs.InterfaceFontSize = 18;
            prefs.InterfaceScalePercent = 150;
            prefs.Colourway = "Everforest";
            prefs.WidgetRadius = 16;
            prefs.WidgetShadowStrength = 0;
            prefs.DisableTranslucency = true;
            prefs.ReduceMotion = true;
            prefs.DefaultAccentColour = "#E0AF68";
            ApplyFont();
            ApplyColourway();
            ApplyWidgetTheme();
            await CaptureNotice(CaptureNoticeKind.Saved, "Screenshot saved", "loosey-overlay-saved-custom.png");
        }
        finally
        {
            (prefs.InterfaceFont, prefs.InterfaceFontSize, prefs.InterfaceScalePercent, prefs.Colourway, prefs.WidgetRadius,
                prefs.WidgetShadowStrength, prefs.DisableTranslucency, prefs.ReduceMotion, prefs.DefaultAccentColour) = previous;
            ApplyFont();
            ApplyColourway();
            ApplyWidgetTheme();
        }

        async Task CaptureNotice(CaptureNoticeKind kind, string expected, string fileName)
        {
            ShowCaptureNotice(target, kind);
            try
            {
                await Task.Delay(85);
                var notice = _captureNotice ?? throw new InvalidOperationException("The overlay notice did not open.");
                Require(notice is { IsVisible: true, IsActive: false, ShowInTaskbar: false },
                    "The overlay notice did not appear without taking focus.");
                var label = notice.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == expected);
                var layout = (LayoutTransformControl)notice.Content!;
                var surface = (Border)layout.Child!;
                Require(Equals(label.FontFamily, FontFamily) && Equals(label.FontSize, this.FindResource("LG.Font.12")) &&
                    Equals(label.Foreground, this.FindResource("LG.Muted")) &&
                    layout.LayoutTransform is ScaleTransform scale && scale.ScaleX == EffectiveInterfaceScale &&
                    notice.ActualThemeVariant == ActualThemeVariant,
                    "The overlay notice did not use the active interface font, colourway or scale.");
                Require(Equals(surface.CornerRadius, this.FindResource("LG.PanelRadius")) &&
                    Equals(surface.BoxShadow, this.FindResource("LG.SmallShadow")) &&
                    notice.FindResource("LG.Surface") is ISolidColorBrush fill &&
                    this.FindResource("LG.Surface") is ISolidColorBrush mainFill && fill.Color == mainFill.Color &&
                    fill.Opacity == (prefs.DisableTranslucency ? 1 : .94),
                    "The overlay notice did not use the active surface, corners, shadow or translucency.");
                if (kind == CaptureNoticeKind.Saved)
                {
                    var icon = notice.GetVisualDescendants().OfType<SymbolIcon>().Single();
                    Require(Equals(icon.Foreground, this.FindResource("LG.Accent")), "The saved notice did not use the active accent.");
                }
                CaptureControl(notice, Path.Combine(reports, fileName));
            }
            finally { CloseCaptureNotice(); }
        }
    }

    private async Task VerifySetupUpdates(string preview)
    {
        var perUser = UpdateInstaller.IsUserSetupInstallation;
        Require(UpdateInstaller.IsSetupInstallation && !UpdateInstaller.IsSupported &&
            UpdateInstaller.SupportsAutomaticUpdates == perUser && _store.Load().Preferences.AutomaticUpdates,
            "Windows Setup did not respect its installation scope and keep the saved preference.");
        var release = new Version(99, 1, 0);
        var page = UpdateFeed.ReleasePage(release);
        _updateResult = new("An official update is available.", page, true,
            new(new Uri("https://github.com/H4RL33/lg_launcher/releases/download/v99.1.0/LG-Launcher.exe"), new string('0', 64), 1, release));
        Navigate(Page.About);
        UpdateLayout();
        Require(_updateReleaseAction is { IsEffectivelyVisible: true } && _settingsInstallAction is { IsVisible: false } &&
            !UpdateAction.IsVisible, "Windows Setup offered a portable executable in place of an installer.");

        const string setupAsset = """
            {"tag_name":"v99.1.0","assets":[{"name":"LG-Launcher-Setup-99.1.0.exe","state":"uploaded","size":123,
            "digest":"sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
            "browser_download_url":"https://github.com/H4RL33/lg_launcher/releases/download/v99.1.0/LG-Launcher-Setup-99.1.0.exe"}]}
            """;
        _updateResult = UpdateFeed.Read(setupAsset, UpdateFeed.CurrentVersion);
        var folder = Path.GetDirectoryName(preview)!;
        foreach (var size in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
        {
            Width = size.Width;
            Height = size.Height;
            Navigate(Page.Behaviour);
            await Task.Delay(100);
            UpdateLayout();
            var automatic = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => AutomationProperties.GetName(toggle) == "Automatic updates");
            Require(automatic.IsEffectivelyEnabled == perUser && automatic.IsChecked == perUser,
                "App Behaviour did not offer automatic updates according to the Windows Setup scope.");
            Capture(Path.Combine(folder, $"setup-behaviour-{size.Width}.png"));

            Navigate(Page.About);
            await Task.Delay(100);
            UpdateLayout();
            Require(_updateReleaseAction?.IsEffectivelyVisible == !perUser &&
                _settingsInstallAction?.IsEffectivelyVisible == perUser && UpdateAction.IsVisible == perUser &&
                Equals(_settingsInstallAction?.Content, "Install update"),
                "The official Windows Setup package did not offer the right update action for this installation.");
            Capture(Path.Combine(folder, $"setup-about-{size.Width}.png"));
        }

        _updateResult = UpdateFeed.Read(setupAsset.Replace("sha256:", "md5:"), UpdateFeed.CurrentVersion);
        RefreshUpdateActions();
        Require(_updateReleaseAction is { IsEffectivelyVisible: true } && _settingsInstallAction is { IsVisible: false } &&
            !UpdateAction.IsVisible, "Windows Setup offered an installer without a verified digest.");
    }

    private async Task VerifyFirstUsageReset(ToggleSwitch automatic, string preview)
    {
        var section = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .Single(control => Equals(control.Header, "Miscellaneous"));
        var reset = section.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, "Reset") && AutomationProperties.GetName(button) == "Reset first-usage prompts");
        var row = reset.GetVisualAncestors().OfType<Grid>().First(grid => grid.Classes.Contains("lg-preference"));
        var label = section.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Reset first-usage prompts");
        Require(label.TranslatePoint(default, section) is { } labelOrigin &&
            reset.TranslatePoint(default, section) is { } resetOrigin && labelOrigin.X < resetOrigin.X,
            "The reset button was not on the right of its label.");
        automatic.IsChecked = true;
        var previous = _store.Load();
        Require(previous.UsageNoticeAccepted && previous.Preferences.AutomaticUpdates, "The reset fixture did not have both choices set.");
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var saved = _store.Load();
        Require(!DialogHost.HasModal && automatic.IsChecked == false && !saved.UsageNoticeAccepted &&
            !saved.Preferences.AutomaticUpdates && saved.Preferences.DisableHardwareRendering == previous.Preferences.DisableHardwareRendering,
            "Reset did not clear the two first-usage choices or changed an unrelated setting.");
        Require(!row.IsEnabled && !reset.IsEffectivelyEnabled && ToolTip.GetTip(row) is string tooltip &&
            tooltip.Contains("next time you open", StringComparison.Ordinal), "Reset remained available while both prompts were pending.");
        await WaitFor(() => Math.Abs(row.Opacity - .58) < .001, "The disabled reset row did not use the shared fade.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "first-usage-reset-disabled.png"));
        automatic.IsChecked = true;
        Require(reset.IsEffectivelyEnabled, "Re-enabling automatic updates left the reset row disabled.");
        reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var previousLibraries = _library.Libraries;
        _library.SetLibraries(previousLibraries.Where(item => item.IsArchive).ToList());
        var prompts = ShowFirstUsagePrompts();
        UpdateLayout();
        var accept = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "I understand"));
        accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => DialogHost.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Skip for now")),
            "First launch did not offer the game library directory.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "first-usage-library-directory.png"));
        DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Skip for now"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (UpdateInstaller.SupportsAutomaticUpdates)
        {
            await WaitFor(() => DialogHost.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Keep manual updates")),
                "Accepting the reset usage disclosure did not reopen the automatic update question.");
            DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Keep manual updates"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        Require(await prompts && _store.Load().UsageNoticeAccepted && !_store.Load().Preferences.AutomaticUpdates,
            "The first-usage prompts did not save the new choices.");
        var skipped = _store.Load();
        Require(skipped.Folder == null && !skipped.GameFolders.Any() && await ShowFirstUsagePrompts() && !DialogHost.HasModal,
            "Skipping the library directory was not saved as a completed first launch.");
        _library.SetLibraries(previousLibraries);
        Require(Save(), "Could not restore the fixture library directory.");
    }

    private async Task VerifyTextFieldHover(TextBox field, string preview)
    {
        var frame = field.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_BorderElement");
        var startingFill = frame.Background;
        var startingBorder = frame.BorderBrush;
        var hoverFill = this.FindResource("LG.FieldHover");
        var pseudoClasses = (IPseudoClasses)field.Classes;
        Require(frame.Transitions?.OfType<BrushTransition>().Count() == 2 && !field.IsFocused,
            "The text field was missing its hover transitions or was already focused.");
        pseudoClasses.Add(":pointerover");
        try
        {
            await WaitFor(() => Equals(frame.Background, hoverFill) &&
                frame.BorderBrush is ISolidColorBrush { Color: var borderColour } && borderColour == Colors.White,
                "The text field did not settle into its dark hover surface and white border.");
            Capture(preview);
        }
        finally { pseudoClasses.Remove(":pointerover"); }
        await WaitFor(() => Equals(frame.Background, startingFill) && Equals(frame.BorderBrush, startingBorder),
            "The text field hover colours did not fade out.");
    }

    private (int Width, int Height) FitVerificationWindow(int width, int height)
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var available = screen?.WorkingArea.Size.ToSize(screen.Scaling);
        return available is { } size
            ? (Math.Min(width, (int)size.Width - 32), Math.Min(height, (int)size.Height - 32))
            : (width, height);
    }

    private static async Task WaitFor(Func<bool> condition, string error)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(40);
        Require(condition(), error);
    }

    private void Capture(string path)
    {
        CaptureControl(this, path);
    }

    private void VerifySplash(StartupWindow splash, string preview)
    {
        splash.UpdateLayout();
        Require(!IsVisible && splash.IsVisible && splash.Bounds.Width is > 0 and <= 500 && splash.Bounds.Height is > 0 and <= 230,
            "The compact splash did not appear in its own window before the launcher.");
        if (OperatingSystem.IsWindows())
            Require(WindowsDesktop.HasNativeCaption(splash) && !splash.ShowInTaskbar &&
                splash.GetVisualDescendants().OfType<TextBlock>().Count(text => text.Text == splash.Title && text.IsVisible) == 1,
                "The splash lost its native caption style or drew extra title bar content.");
        Require(splash.FindControl<Image>("SplashArtwork")?.Source != null &&
            splash.FindControl<TextBlock>("SplashOperation")?.Text?.Contains("Rescanning", StringComparison.Ordinal) == true,
            "The splash did not show its artwork and current operation.");
        CaptureControl(splash, preview);
    }

    private static void CaptureControl(Control view, string path)
    {
        view.UpdateLayout();
        using var bitmap = new RenderTargetBitmap(PixelSize.FromSize(view.Bounds.Size, 1));
        bitmap.Render(view);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class HotfixReleaseFixture(bool failReferences = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var status = System.Net.HttpStatusCode.OK;
            var content = request.RequestUri?.AbsolutePath switch
            {
                "/repos/H4RL33/lg_launcher/releases/latest" => """{"tag_name":"v99.2.0"}""",
                "/repos/H4RL33/lg_launcher/git/matching-refs/tags/v99.2.0-hotfix" => """
                    [{"ref":"refs/tags/v99.2.0-hotfix.1"},{"ref":"refs/tags/v99.2.0-hotfix.2"},
                     {"ref":"refs/tags/v99.2.0-hotfix.32768"}]
                    """,
                "/repos/H4RL33/lg_launcher/releases/tags/v99.2.0-hotfix.1" =>
                    """{"tag_name":"v99.2.0-hotfix.1","prerelease":true}""",
                "/repos/H4RL33/lg_launcher/releases/tags/v99.2.0-hotfix.2" => null,
                _ => throw new InvalidOperationException("The Hotfix check requested an unexpected endpoint.")
            };
            if (content == null) status = System.Net.HttpStatusCode.NotFound;
            if (failReferences && request.RequestUri?.AbsolutePath.Contains("/git/", StringComparison.Ordinal) == true)
                status = System.Net.HttpStatusCode.ServiceUnavailable;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(content ?? "") });
        }
    }

    private sealed class ReleaseFixture(ReleaseChannel channel = ReleaseChannel.Stable) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var recent = request.RequestUri?.Query == "?per_page=20";
            var endpoint = recent ? "?per_page=20" : "/latest";
            Require(request.Method == HttpMethod.Get &&
                recent == (channel == ReleaseChannel.Next) &&
                request.RequestUri?.AbsoluteUri == "https://api.github.com/repos/H4RL33/lg_launcher/releases" + endpoint,
                "The update check requested the wrong feed.");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(recent
                    ? """[{"tag_name":"v99.2.0-next.10","draft":false,"prerelease":true}]"""
                    : """{"tag_name":"v99.2.0","html_url":"https://example.com/release","draft":false,"prerelease":false}""")
            });
        }
    }
}
