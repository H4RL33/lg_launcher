using System.Globalization;
using System.Text.Json;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LGLauncher.Components;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyRawg(string preview)
    {
        var root = Path.GetDirectoryName(preview)!;
        using var handler = new RawgTransport();
        using var http = new HttpClient(handler);
        _rawg = new RawgClient(http);
        (Width, Height) = (730, 540);
        Navigate(Page.Storage);
        UpdateLayout();
        Button Setting(string name) => PageBody.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == name);
        Button Source() => Setting("Default metadata source");
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void PressText(string name) => Press(ActiveModDialog!.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, name)));
        void OpenSetup()
        {
            Press(Setting("Configure RAWG"));
            UpdateLayout();
        }
        Require(!Source().IsEnabled && AutomationProperties.GetHelpText(Source()) == "Current value Steam",
            "Steam was not locked before saving a key.");
        await Task.Delay(300);
        ContentScroll.ScrollToEnd();
        await Task.Delay(200);
        Capture(Path.Combine(root, "rawg-locked.png"));
        OpenSetup();
        var key = ActiveModDialog!.GetVisualDescendants().OfType<TextBox>().Single();
        Require(key.PasswordChar != '\0', "RAWG key was not masked.");
        key.Text = "invalid";
        PressText("Save key");
        await WaitFor(() => ActiveModDialog!.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.Text?.Contains("RAWG rejected") == true), "A rejected key was not reported.");
        Require(_store.Load().Preferences.RawgKeyBlob == null, "An invalid key was persisted.");
        key.Text = "fixture-rawg-key";
        PressText("Save key");
        await WaitFor(() => !DialogHost.HasModal && Source().IsEnabled, "RAWG setup did not unlock the source picker.");
        var blob = _store.Load().Preferences.RawgKeyBlob;
        Require(blob != key.Text && ReadProtectedKey(blob) == key.Text &&
            !StatusSurface.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Data by RAWG")),
            "The key was unprotected or RAWG was still in the status bar.");
        var unmatched = _library.Games.Single(game => game.SteamId == 0);
        var matched = _library.Games.Single(game => game.SteamId > 0);
        _library.Preferences.RawgKeyBlob = blob;
        ApplyRawgSource();
        handler.NextFailure = HttpStatusCode.TooManyRequests;
        await FetchRawg();
        Require(_rawgError?.Contains("limit") == true && _rawgMode == RawgMode.Fallback,
            "A rate limit was reported as bad credentials or a connection failure.");
        UpdateLayout();
        var retry = Setting("Retry RAWG");
        Require(retry.Content is SymbolIcon icon && Equals(icon.Data, this.FindResource("LG.Icon.Refresh")) &&
            Equals(ToolTip.GetTip(retry), "Retry RAWG"), "Missing RAWG refresh icon or tooltip.");
        retry.BringIntoView();
        await Task.Delay(250);
        Capture(Path.Combine(root, "rawg-retry.png"));
        Press(retry);
        Require(_rawgError == null, "Manual retry left the queue blocked.");
        handler.NextFailure = HttpStatusCode.ServiceUnavailable;
        await FetchRawg();
        Require(_rawgError == null && handler.NextFailure == null, "Startup did not recover from a temporary RAWG outage.");
        Require(unmatched.TagNames.Contains("Sandbox") && matched.Rawg == null && handler.Searches == 1 &&
            unmatched.MetadataReleaseDate?.Year == 2020 && unmatched.DeveloperNames.Contains("Fixture Studio") &&
            unmatched.PublisherNames.Contains("Fixture Publishing"),
            "Steam-first mode did not limit RAWG to unmatched games.");
        await ChoosePreference(Source(), "RAWG");
        handler.NextFailure = HttpStatusCode.NotFound;
        await FetchRawg();
        Require(_rawgError == null && !NeedsRawg(matched), "One missing game disabled RAWG or kept retrying.");
        ApplyRawgSource();
        await FetchRawg();
        await FetchRawg();
        Require(_store.Load().Preferences.PreferRawg && matched.TagNames.Contains("Sandbox") &&
            matched.GenreNames.Contains("Racing") && handler.Searches == 2, "Default, manual genres or RAWG caching failed.");
        await ChoosePreference(Source(), "Steam");
        Require(!matched.TagNames.Any() && unmatched.TagNames.Contains("Sandbox"),
            "Switching to Steam did not restore provider precedence.");
        await ChoosePreference(Source(), "RAWG");
        Require(matched.TagNames.Contains("Sandbox") && handler.Searches == 2, "Switching sources dropped the cached result.");
        ContentScroll.ScrollToEnd();
        await Task.Delay(250);
        Capture(preview);
        var media = ShowGameMetadata(unmatched);
        UpdateLayout();
        PressText("Find on RAWG");
        await WaitFor(() => ActiveModDialog!.GetVisualDescendants().OfType<Button>()
            .Any(button => button.Content is TextBlock { Text: "Other edition · 2023-01-01" }), "No RAWG title choices.");
        UpdateLayout();
        Capture(Path.Combine(root, "rawg-match.png"));
        Press(ActiveModDialog!.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Content is TextBlock { Text: "Other edition · 2023-01-01" }));
        await WaitFor(() => DialogHost.Children.OfType<ModalDialog>().Count() == 1 &&
            ActiveModDialog!.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Other edition"),
            "RAWG selection was not staged.");
        ActiveModDialog!.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Data by RAWG")).BringIntoView();
        await Task.Delay(200);
        Capture(Path.Combine(root, "rawg-staged.png"));
        PressText("Save changes");
        await media;
        var manual = _store.Load().Games.Single(game => game.SteamId == 0).Rawg;
        Require(manual?.Id == 2 && manual.Details?.Released?.Year == 2023 && handler.Details == 2 && matched.Rawg.Details == null,
            "Manual RAWG match or unmatched-only details were not saved.");
        SelectGame(unmatched);
        await Task.Delay(250);
        Require(GenreChips.Children.OfType<Button>().Any(button => Equals(button.Content, "Data by RAWG")),
            "Game details omitted the source of RAWG metadata.");
        Capture(Path.Combine(root, "rawg-details.png"));
        Navigate(Page.Storage);
        _library.Preferences.InterfaceScalePercent = 150;
        ApplyInterfaceScale();
        (Width, Height) = (1095, 810);
        await Task.Delay(250);
        OpenSetup();
        await Task.Delay(200);
        Capture(Path.Combine(root, "rawg-key-150.png"));
        PressText("Remove saved key");
        await WaitFor(() => !DialogHost.HasModal && !Source().IsEnabled, "RAWG removal did not lock the source.");
        var saved = _store.Load().Preferences;
        Require(!saved.PreferRawg && saved.RawgKeyBlob == null && !unmatched.UsesRawg &&
            !unmatched.TagNames.Any() && AutomationProperties.GetHelpText(Source()) == "Current value Steam",
            "Removing a RAWG key left its data or default active.");
    }

    private sealed class RawgTransport : HttpMessageHandler
    {
        internal HttpStatusCode? NextFailure { get; set; }
        internal int Searches { get; private set; }
        internal int Details { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var query = request.RequestUri!.Query;
            if (!query.Contains("key=fixture-rawg-key")) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            if (NextFailure is { } status)
            {
                NextFailure = null;
                return Task.FromResult(new HttpResponseMessage(status));
            }
            if (request.RequestUri.AbsolutePath is "/api/games/1" or "/api/games/2")
            {
                Details++;
                var id = request.RequestUri.AbsolutePath.EndsWith("/1", StringComparison.Ordinal) ? 1 : 2;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        id, released = id == 1 ? "2020-01-02" : "2023-01-01",
                        developers = new[] { new { name = "Fixture Studio" } }, publishers = new[] { new { name = "Fixture Publishing" } }
                    }))
                });
            }
            if (query.Contains("search=")) Searches++;
            var title = query.Contains("Legacy") ? "Legacy Game" : "Before Zoom";
            var json = """
                {"results":[{"id":1,"name":"TITLE","genres":[{"name":"Adventure"}],"tags":[{"name":"Sandbox"}]},
                {"id":2,"name":"Other edition","released":"2023-01-01","genres":[{"name":"Action"}],"tags":[{"name":"Arcade"}]}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json.Replace("TITLE", title)) });
        }
    }

    private async Task VerifyGameMetadata(string preview)
    {
        VerifyPendingSteamTitles();
        VerifyArtworkDecodeLimits(Path.GetDirectoryName(preview)!);
        await VerifySharedSteamHeaderCancellation();
        await VerifyGameMedia(preview);
        var preferences = _library.Preferences;
        var restoreLogos = preferences.UseGameLogos;
        var restoreStoreTags = preferences.ShowStoreTags;
        var restoreArtworkAccent = preferences.DisableArtworkAccent;
        var restoreSize = new Size(Width, Height);
        var view = new HistoryEntry(new ViewLocation(_page, _collection, _game, _rssOpenArticle), _offset, ContentScroll.Offset);
        var game = new Game { Title = "Logo verification", SteamId = Int32.MaxValue, Genres = ["Action", "Adventure", "Racing", "Simulation"] };
        game.TagSteamId = game.SteamId;
        game.SteamTags = ["Story Rich", "Sci-fi"];
        var cache = Path.Combine(_store.ArtworkDirectory, "logos", game.SteamId.ToString(CultureInfo.InvariantCulture) + ".png");
        var backdrop = Path.Combine(_store.ArtworkDirectory, "backdrops", game.SteamId.ToString(CultureInfo.InvariantCulture) + ".jpg");
        Require(!File.Exists(cache), "The reserved logo fixture file already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        Directory.CreateDirectory(Path.GetDirectoryName(backdrop)!);
        using (var image = new SKBitmap(120, 30, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            image.Erase(SKColors.Transparent);
            using var canvas = new SKCanvas(image);
            using var font = new SKFont(SKTypeface.Default, 15);
            using var paint = new SKPaint { Color = SKColors.LightCoral, IsAntialias = true };
            canvas.DrawText("LOGO FIXTURE", 3, 23, SKTextAlign.Left, font, paint);
            image.SetPixel(56, 14, SKColors.Red);
            image.SetPixel(63, 14, SKColors.Red);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(cache);
            png.SaveTo(file);
        }
        using (var image = new SKBitmap(640, 360))
        {
            image.Erase(SKColors.Crimson);
            using var jpeg = image.Encode(SKEncodedImageFormat.Jpeg, 95);
            using var file = File.Create(backdrop);
            jpeg.SaveTo(file);
        }

        try
        {
            preferences.UseGameLogos = false;
            preferences.ShowStoreTags = true;
            preferences.DisableArtworkAccent = false;
            ShowHistoryEntry(new HistoryEntry(new ViewLocation(Page.Game, Game: game)), animate: false);
            Require(GameTitle.IsVisible && !GameLogo.IsVisible && _gameLogoRequest == null,
                "Disabling game logos did not display the text title without a lookup.");
            Require(GenreChips.Children.Count == 4 && CreateLibrarySearch("genre: Simulation")(game),
                "The fourth genre was missing from details or search.");
            UpdateLayout();
            var appId = SteamLabel.TranslatePoint(default, Details);
            var lastLaunched = LastPlayed.TranslatePoint(default, Details);
            var genres = GenreChips.TranslatePoint(default, Details);
            var tags = StoreTags.TranslatePoint(default, Details);
            Require(SteamAppId.IsVisible && SteamAppId.IsHitTestVisible && SteamAppId.Focusable &&
                SteamLabel.Text == Int32.MaxValue.ToString(CultureInfo.InvariantCulture) &&
                Equals(SteamAppId.CommandParameter, "https://steamdb.info/app/2147483647/") &&
                AutomationProperties.GetName(SteamAppId) == "Open Steam App ID 2147483647 in SteamDB" &&
                SteamAppId.Parent == LastPlayed.Parent?.Parent && SteamLabel.FontWeight == LastPlayed.FontWeight &&
                appId is { } idPoint && lastLaunched is { } playedPoint && idPoint.X > playedPoint.X &&
                Math.Abs(idPoint.Y - playedPoint.Y) < 1 && genres is { } genrePoint && tags is { } tagPoint &&
                genrePoint.Y < tagPoint.Y && tagPoint.Y < idPoint.Y &&
                StoreTags.Children.OfType<TextBlock>().Select(text => text.Text).SequenceEqual(["STORY RICH", "SCI-FI"]),
                "The Steam App ID was not in the stats row after Last Launched, or store tags were out of place.");
            game.SteamTags.AddRange(["Cute", "Action", "Third-Person Shooter", "Funny", "Adventure", "Robots",
                "Futuristic", "Singleplayer", "Action-Adventure", "Third Person", "Hacking", "Space", "3D",
                "Artificial Intelligence", "PvE", "Realistic", "Female Protagonist", "Souls-like"]);
            RenderStoreTags(game);
            UpdateLayout();
            var tagLabels = StoreTags.Children.OfType<TextBlock>().ToArray();
            Require(GameInfo.Bounds.Width <= 510 && GameInfo.Bounds.Left < 35 &&
                Math.Abs(GameInfo.Bounds.Bottom - (Details.Bounds.Height - 36)) < 1 &&
                tagLabels.Length == 20 && tagLabels[^1].Bounds.Y > tagLabels[0].Bounds.Y &&
                tagLabels.All(label => label.Bounds.Right <= StoreTags.Bounds.Width + 1),
                "The bottom-left game details did not limit their width or wrap all the Steam tags.");

            preferences.UseGameLogos = true;
            preferences.ShowStoreTags = false;
            Render();
            await WaitFor(() => _gameLogoRequest == null, "The cached game logo did not finish loading.");
            Require(GameLogo.IsVisible && GameLogo.Source != null && !GameTitle.IsVisible &&
                AutomationProperties.GetName(GameLogo) == game.Title, "The cached logo did not replace the game title accessibly.");
            Require(!StoreTags.IsVisible && game.SteamTagsFor().Count() == 20 && GenreChips.Children.Count == 4,
                "Hiding store tags changed the cached metadata or hid genres.");
            preferences.ShowStoreTags = true;
            var cachedLogo = GameLogo.Source;
            ShowHistoryEntry(view, animate: false);
            ShowHistoryEntry(new HistoryEntry(new ViewLocation(Page.Game, Game: game)), animate: false);
            Require(GameLogo.IsVisible && ReferenceEquals(GameLogo.Source, cachedLogo) && !GameTitle.IsVisible && _gameLogoRequest == null,
                "Revisiting the game did not show its cached logo immediately.");
            Require(RefreshSteamButton.IsEnabled && BuildGameMenu(game, Avalonia.Controls.PlacementMode.Pointer).Items
                .OfType<Avalonia.Controls.MenuItem>().Any(item => Equals(item.Header, "Refresh from Steam") && item.IsEnabled),
                "Steam refresh was unavailable from the game details button or context menu.");
            Require(StoreTags.IsVisible && StoreTags.Children.Count == 20,
                "Re-enabling store tags did not show them again.");
            await CaptureStats("matched");

            await WaitFor(() => _detailsRequest == null && _artworkAccent.HasValue, "The game artwork accent did not load.");
            var accent = _artworkAccent;
            Require(cachedLogo is Bitmap originalLogo && !IsGrayscale(originalLogo), "The fixture logo did not contain colour.");
            game.Archive = new GameArchiveRecord();
            Render();
            await WaitFor(() => _detailsRequest == null && _gameLogoRequest == null && _artworkArchived &&
                GameLogo.Source is Bitmap logo && IsGrayscale(logo), "The archived game logo did not desaturate.");
            Require(_artworkAccent == accent, "The archived game lost its original artwork accent.");
            await CaptureStats("archived");
            game.Archive = null;
            Render();
            Require(ReferenceEquals(GameLogo.Source, cachedLogo), "Restoring the game did not reuse its colour logo.");

            game.GenreSteamId = game.SteamId;
            Require(NeedsSteamGenres(game), "A previously capped Steam record did not qualify for a backfill.");
            game.SteamGenresComplete = true;
            Require(!NeedsSteamGenres(game), "A complete Steam record was scheduled for another lookup.");
            game.ManualGenres = true;
            game.SteamGenresComplete = false;
            Require(!NeedsSteamGenres(game), "Manual genres were scheduled for an automatic Steam lookup.");

            game.SteamId = 0;
            Render();
            Require(GameTitle.IsVisible && !GameLogo.IsVisible && GameLogo.Source == null,
                "The previous game's logo remained visible on a local game.");
            Require(!RefreshSteamButton.IsEnabled, "An unmatched game could refresh from Steam.");
            Require(!SteamAppId.IsVisible && SteamAppId.CommandParameter == null && SteamLabel.Text == null && !StoreTags.IsVisible,
                "A local game retained metadata for a previous Steam app.");
            await CaptureStats("unmatched");
        }
        finally
        {
            preferences.UseGameLogos = restoreLogos;
            preferences.ShowStoreTags = restoreStoreTags;
            preferences.DisableArtworkAccent = restoreArtworkAccent;
            Width = restoreSize.Width;
            Height = restoreSize.Height;
            ShowHistoryEntry(view, animate: false);
            File.Delete(cache);
            File.Delete(backdrop);
        }

        async Task CaptureStats(string match)
        {
            foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
            {
                var fitted = FitVerificationWindow(size.Item1, size.Item2);
                (Width, Height) = fitted;
                await WaitFor(() => Math.Abs(ClientSize.Width - fitted.Width) < 3, "Game details did not resize.");
                UpdateLayout();
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"game-stats-{match}-{fitted.Width}.png"));
            }
        }
    }

    private void VerifyPendingSteamTitles()
    {
        const int id = Int32.MaxValue - 1;
        var pending = new Game
        {
            Title = "Game_ Ultimate", Path = "", SteamId = id, SetupTransferId = "pending-title",
            SetupTransferAutoTitle = true, DetailsSteamId = id
        };
        var renamed = new Game
        {
            Title = "Custom game name", Path = "", SteamId = id, SetupTransferId = "custom-title",
            SetupTransferAutoTitle = false
        };
        _library.Games.AddRange([pending, renamed]);
        try
        {
            Require(GameTransfer(pending) == null && SaveGameDetails(id,
                new SteamGameDetails([], [], null, "Steam Game"), refresh: false), "Pending Steam title backfill did not save.");
            var saved = _store.Load().Games;
            Require(saved.Single(game => game.Id == pending.Id) is { Title: "Steam Game", SetupTransferAutoTitle: false } &&
                saved.Single(game => game.Id == renamed.Id).Title == renamed.Title,
                "Steam title backfill lost an explicit title or needed a live transfer.");
        }
        finally
        {
            _library.Games.Remove(pending);
            _library.Games.Remove(renamed);
            Save();
        }
    }

    private async Task VerifySharedSteamHeaderCancellation()
    {
        const int steamId = Int32.MaxValue - 1;
        var key = (steamId, false);
        using var artwork = new WriteableBitmap(new PixelSize(1, 1), new Vector(96, 96));
        using var details = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        var shared = new TaskCompletionSource<Bitmap?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _cardImageRequests.Add(key, shared.Task);
        try
        {
            var detailsWait = EnsureHeader(steamId, details.Token);
            var cardWait = EnsureHeader(steamId, _background.Token);
            details.Cancel();

            var released = await Task.WhenAny(detailsWait, Task.Delay(TimeSpan.FromSeconds(2)));
            Require(released == detailsWait && await detailsWait == null,
                "Leaving Game Details did not release its wait for a shared Steam header.");
            Require(!cardWait.IsCompleted, "Leaving Game Details interrupted the card's wait for the Steam header.");

            shared.SetResult(artwork);
            Require(ReferenceEquals(await cardWait, artwork), "The card did not receive the shared Steam header.");
        }
        finally
        {
            shared.TrySetResult(null);
            _cardImageRequests.Remove(key);
        }
    }

    private static void VerifyArtworkDecodeLimits(string folder)
    {
        var path = Path.Combine(folder, "artwork-decode-fixture.png");
        try
        {
            WriteImage(48, 1200);
            using (var thumbnail = ReadBitmap(path, 420))
                Require(thumbnail.PixelSize.Height == 420 && thumbnail.PixelSize.Width > 0,
                    "A narrow source exceeded the thumbnail height limit.");

            WriteImage(1, 1200);
            using (var narrow = ReadBitmap(path, 420))
                Require(narrow.PixelSize == new PixelSize(1, 420), "A very narrow thumbnail lost its short side.");

            WriteImage(600, 900);
            using (var portrait = ReadBitmap(path, PortraitBitmapWidth, PortraitBitmapHeight))
                Require(portrait.PixelSize == new PixelSize(420, 630), "A 2:3 portrait lost its intended thumbnail resolution.");
            Require(CanDecodeSteamArtwork(path), "The Steam cache validator rejected a complete image.");
            using (var truncated = File.OpenWrite(path)) truncated.SetLength(48);
            Require(!CanDecodeSteamArtwork(path), "The Steam cache validator accepted a truncated image.");

            WriteImage(16385, 1);
            Require(!CanDecodeSteamArtwork(path), "The Steam cache validator accepted an oversized image.");
            try
            {
                using var oversized = ReadBitmap(path, 420);
                throw new InvalidOperationException("The artwork decoder accepted an oversized source dimension.");
            }
            catch (InvalidDataException) { }
        }
        finally { File.Delete(path); }

        void WriteImage(int width, int height)
        {
            using var image = new SKBitmap(width, height);
            image.Erase(SKColors.White);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(path);
            png.SaveTo(file);
        }
    }

    private async Task VerifyGameMedia(string preview)
    {
        var view = new HistoryEntry(new ViewLocation(_page, _collection, _game, _rssOpenArticle), _offset, ContentScroll.Offset);
        var manual = new GameCollection { Name = "Media mosaic" };
        var dynamic = new GameCollection { Name = "Media mosaic by genre", GenreFilters = ["Media fixture"] };
        var game = new Game
        {
            Title = "Custom media verification", Path = Path.Combine(Program.DataDirectory, "fixture-game.exe"),
            CollectionIds = [manual.Id], Genres = ["Media fixture"]
        };
        var fixture = Path.Combine(Program.DataDirectory, "metadata-verification");
        Directory.CreateDirectory(fixture);
        var imagePath = Path.Combine(fixture, "custom-image.png");
        var iconPath = Path.Combine(fixture, "custom-icon.ico");
        var badPath = Path.Combine(fixture, "invalid.png");
        var audioPath = Path.Combine(fixture, "theme.wav");
        var customDirectory = Path.Combine(_store.ArtworkDirectory, "custom");
        using (var image = new SKBitmap(120, 60))
        {
            image.Erase(SKColors.DarkCyan);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var file = File.Create(imagePath);
            png.SaveTo(file);
        }
        using (var image = new SKBitmap(64, 64))
        {
            image.Erase(SKColors.OrangeRed);
            using var png = image.Encode(SKEncodedImageFormat.Png, 100);
            using var icon = new BinaryWriter(File.Create(iconPath));
            icon.Write((ushort)0);
            icon.Write((ushort)1);
            icon.Write((ushort)1);
            icon.Write(new byte[] { 64, 64, 0, 0 });
            icon.Write((ushort)1);
            icon.Write((ushort)32);
            icon.Write((int)png.Size);
            icon.Write(22);
            icon.Write(png.ToArray());
        }
        File.WriteAllText(badPath, "This is not an image.");
        WriteSilentTheme(audioPath);
        Require(ThemeMusicPlayer.CanOpen(audioPath), "Media Foundation could not decode a silent WAV fixture.");
        VerifyThemeMusicEffects();
        if (OperatingSystem.IsWindows())
        {
            using var devices = new MMDeviceEnumerator();
            if (devices.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
                await VerifyThemeMusicTransitions(audioPath);
        }
        foreach (var extension in new[] { ".mp3", ".ogg", ".opus" })
        {
            var sample = Path.Combine(Program.DataDirectory, "theme-audio-samples", "tone" + extension);
            var destination = Path.Combine(fixture, "imported-" + extension[1..] + ThemeAudioImport.StorageExtension(sample));
            ImportGameMediaFile(sample, destination, null, CancellationToken.None);
            var decodedLength = new FileInfo(destination).Length;
            Require(extension == ".mp3" ? decodedLength == new FileInfo(sample).Length : decodedLength == 12044,
                $"The {extension} fixture did not preserve the track length.");
        }
        var opusPath = Path.Combine(Program.DataDirectory, "theme-audio-samples", "tone.opus");
        using (var opus = new ThemeOpusTrack(opusPath))
        {
            var frames = new float[6016];
            Require(opus.Read(frames) == 6000 && opus.Read(frames) == 0 && frames.Any(value => value != 0),
                "The stored Opus fixture did not decode through its last unpadded sample.");
            opus.Rewind();
            Require(opus.Read(frames) == 6000 && ThemeMusicPlayer.CanOpen(opusPath),
                "Stored Opus audio could not rewind or open in the theme player.");
        }
        var steam = Path.Combine(fixture, "Steam");
        var album = Path.Combine(steam, "steamapps", "music", game.Title + " Soundtrack");
        Directory.CreateDirectory(album);
        File.WriteAllText(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $"\"path\" \"{steam.Replace('\\', '/')}/\"");
        var theme = Path.Combine(album, "01 - Main Theme.wav");
        File.Copy(audioPath, theme, overwrite: true);
        Require(FindInstalledSteamTheme(steam, game.Title, CancellationToken.None) == theme &&
            FindInstalledSteamTheme(steam, "Other game", CancellationToken.None) == null,
            "Installed Steam music did not match the game's album and main theme.");
        var otherTheme = Path.Combine(album, "02 - Title Theme.wav");
        File.Copy(audioPath, otherTheme, overwrite: true);
        Require(FindInstalledSteamTheme(steam, game.Title, CancellationToken.None) == null, "An ambiguous theme was chosen automatically.");
        var initialFiles = Directory.Exists(customDirectory) ? Directory.GetFiles(customDirectory).Length : 0;
        var showLogos = _library.Preferences.UseGameLogos;
        _library.Preferences.UseGameLogos = true;
        File.SetAttributes(imagePath, FileAttributes.ReadOnly);
        _library.Games.Add(game);
        _library.Collections.AddRange([manual, dynamic]);

        try
        {
            ShowHistoryEntry(new HistoryEntry(new ViewLocation(Page.Home)), animate: false);
            UpdateLayout();
            Require(MosaicImages() is { Length: 2 } emptyMosaics && emptyMosaics.All(image => image.Source == null),
                "A collection preview unexpectedly found artwork before a portrait was imported.");
            var menu = BuildGameMenu(game, PlacementMode.Pointer);
            var manage = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Manage metadata"));
            manage.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitFor(() => DialogHost.HasModal, "The game context menu did not open Manage metadata.");
            UpdateLayout();
            var fields = DialogHost.GetVisualDescendants().OfType<MediaFileField>().ToDictionary(field => field.FileLabel);
            var musicField = fields["Theme music"];
            musicField.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use audio URL"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => FindAudioAddress() != null, "The theme audio field did not open its URL prompt.");
            var urlInput = FindAudioAddress()!;
            var useUrl = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use URL"));
            urlInput.Text = "file:///C:/audio.wav";
            useUrl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(FindAudioAddress() == urlInput && musicField.SelectedPath == null,
                "The URL prompt accepted a local path.");
            var initialViewport = new Size(Width, Height);
            foreach (var viewport in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
            {
                (Width, Height) = (viewport.Width, viewport.Height);
                await Task.Delay(50);
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"theme-audio-url-{viewport.Width}.png"));
            }
            (Width, Height) = (initialViewport.Width, initialViewport.Height);
            urlInput.Text = "https://example.com/fixture.opus";
            useUrl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => musicField.SelectedPath == "https://example.com/fixture.opus",
                "The URL prompt did not stage the entered address in the media field.");
            var iconEntry = GetEntry(game);
            _ = iconEntry.SidebarIcon;
            fields["Backdrop artwork"].SelectFile(imagePath);
            fields["Portrait artwork"].SelectFile(imagePath);
            fields["Game logo"].SelectFile(imagePath);
            fields["Game icon"].SelectFile(badPath);
            fields["Theme music"].SelectFile(audioPath);
            var submit = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save changes"));
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => submit.IsEnabled && DialogHost.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text?.StartsWith("Game icon could not be imported", StringComparison.Ordinal) == true),
                "An invalid image did not report an import error.");
            Require(GameMedia.From(game) == new GameMedia(default, default, default, default, default) && Directory.GetFiles(customDirectory).Length == initialFiles,
                "An incomplete metadata import left staged files or changed the profile.");

            fields["Game icon"].SelectFile(iconPath);
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => !DialogHost.HasModal, "Valid game metadata did not save.");
            var saved = _store.Load().Games.Single(entry => entry.Id == game.Id);
            Require(GameMedia.From(saved) == GameMedia.From(game) && File.Exists(_store.CustomArtworkPath(saved.CustomArtworkId)) &&
                File.Exists(_store.CustomArtworkPath(saved.CustomPortraitId)) && File.Exists(_store.CustomArtworkPath(saved.CustomLogoId)) &&
                File.Exists(_store.CustomArtworkPath(saved.CustomIconId)) &&
                File.Exists(_store.ThemeMusicPath(saved.ThemeMusicFile)), "Custom game media did not survive a profile reload.");
            Require(saved.CustomArtworkFileName == "custom-image.png" && saved.CustomPortraitFileName == "custom-image.png" &&
                saved.CustomLogoFileName == "custom-image.png" && saved.CustomIconFileName == "custom-icon.ico" &&
                saved.ThemeMusicFileName == "theme.wav",
                "The original basenames did not survive a profile reload.");
            await WaitFor(() => iconEntry.SidebarIcon is Bitmap { PixelSize: { Width: 40, Height: 40 } },
                "The imported ICO did not update an already-bound Library icon.");
            await WaitFor(() => MosaicImages() is { Length: 2 } mosaics && mosaics.All(image => image.Source != null),
                "Visible manual and dynamic collection mosaics did not pick up the newly imported portrait.");
            var size = new Size(Width, Height);
            var captures = Path.GetDirectoryName(preview)!;
            foreach (var viewport in new[] { new Size(730, 510), new Size(1230, 805), new Size(1600, 900) })
            {
                (Width, Height) = (viewport.Width, viewport.Height);
                await Task.Delay(50);
                Capture(Path.Combine(captures, $"collection-custom-portrait-{viewport.Width}.png"));
            }
            (Width, Height) = (size.Width, size.Height);
            ShowHistoryEntry(new HistoryEntry(new ViewLocation(Page.Game, Game: game)), animate: false);
            await WaitFor(() => _detailsRequest == null && _gameLogoRequest == null, "Imported artwork and logo did not finish loading.");
            var card = BuildGameCard(game);
            await WaitFor(() => card.Artwork != null, "An unmatched game did not use its custom portrait.");
            Require(_artwork.Picture != null && GameLogo.IsVisible && !GameTitle.IsVisible, "An unmatched game did not use its custom backdrop and logo.");

            ShowHistoryEntry(new HistoryEntry(new ViewLocation(Page.Home)), animate: false);
            var clearing = ShowGameMetadata(game);
            UpdateLayout();
            var fileLabels = DialogHost.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text).ToArray();
            Require(fileLabels.Count(text => text == "custom-image.png") == 3 && fileLabels.Contains("custom-icon.ico") &&
                fileLabels.Contains("theme.wav"),
                "Reopening Manage metadata did not show the imported filenames.");
            Capture(Path.Combine(captures, "manage-metadata-saved-filenames.png"));
            var buttons = DialogHost.GetVisualDescendants().OfType<Button>().ToArray();
            foreach (var button in buttons.Where(button => Equals(button.Content, "Clear")))
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            buttons.Single(button => Equals(button.Content, "Save changes")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await clearing;
            Require(GameMedia.From(_store.Load().Games.Single(row => row.Id == game.Id)) == new GameMedia(default, default, default, default, default),
                "Clearing custom media did not restore the automatic settings.");
            await WaitFor(() => !iconEntry.Loading && iconEntry.SidebarIcon == null, "Clearing the custom icon did not restore the Library fallback.");
            await WaitFor(() => MosaicImages() is { Length: 2 } mosaics && mosaics.All(image => image.Source == null),
                "Clearing the imported portrait did not refresh its collection mosaics.");
            await VerifySteamGridDbPicker(game, imagePath, iconPath, captures);
        }
        finally
        {
            DialogHost.CloseAll();
            File.SetAttributes(imagePath, FileAttributes.Normal);
            _library.Preferences.UseGameLogos = showLogos;
            _library.Games.Remove(game);
            _library.Collections.Remove(manual);
            _library.Collections.Remove(dynamic);
            ShowHistoryEntry(view, animate: false);
            Require(Save(), "Could not remove the game media verification fixture from the library.");
        }

        TextBox? FindAudioAddress() => DialogHost.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(input => AutomationProperties.GetName(input) == "Audio URL");

        Image[] MosaicImages() => PageBody.GetVisualDescendants().OfType<CollectionCard>()
            .Where(card => card.Title == manual.Name || card.Title == dynamic.Name)
            .SelectMany(card => ((Panel)card.Content!).GetVisualDescendants().OfType<Image>()).ToArray();

        static void WriteSilentTheme(string path)
        {
            const int samples = 8000;
            using var audio = new BinaryWriter(File.Create(path));
            audio.Write("RIFF"u8);
            audio.Write(36 + samples * 2);
            audio.Write("WAVEfmt "u8);
            audio.Write(16);
            audio.Write((short)1);
            audio.Write((short)1);
            audio.Write(samples);
            audio.Write(samples * 2);
            audio.Write((short)2);
            audio.Write((short)16);
            audio.Write("data"u8);
            audio.Write(samples * 2);
            audio.Write(new byte[samples * 2]);
        }
    }

    private async Task VerifySteamGridDbPicker(Game game, string imagePath, string iconPath, string captures)
    {
        using var handler = new SteamGridDbPickerFixture(File.ReadAllBytes(imagePath), File.ReadAllBytes(iconPath));
        using var http = new HttpClient(handler);
        var originalClient = _steamGridDb;
        var originalKey = _library.Preferences.SteamGridDbKeyBlob;
        var originalAppId = game.SteamId;
        var originalSize = new Size(Width, Height);
        _steamGridDb = new SteamGridDbClient(http);
        _library.Preferences.SteamGridDbKeyBlob = null;
        game.SteamId = 620;
        try
        {
            var metadata = ShowGameMetadata(game);
            UpdateLayout();
            Click(DialogHost.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Browse SteamGridDB for portrait artwork"));
            await WaitFor(() => DialogHost.Children.OfType<ModalDialog>().Any(dialog =>
                AutomationProperties.GetName(dialog) == "Configure SteamGridDB"), "Browsing without a key did not open SteamGridDB setup.");
            var setup = DialogHost.Children.OfType<ModalDialog>().Single(dialog =>
                AutomationProperties.GetName(dialog) == "Configure SteamGridDB");
            UpdateLayout();
            var key = setup.GetVisualDescendants().OfType<TextBox>().Single();
            Require(key.PasswordChar != '\0', "The SteamGridDB API key input is not masked.");
            key.Text = "artwork-fixture-key";
            Click(setup.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save key")));
            await WaitFor(() => DialogHost.GetVisualDescendants().OfType<UniformGrid>()
                .Any(grid => grid.Name == "SteamGridDbGrid" && grid.Children.Count == 12 &&
                    grid.GetVisualDescendants().OfType<Image>().Count(image => image.Source != null) == 12),
                "The SteamGridDB picker did not show the first page of thumbnails.");
            var picker = DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single(dialog => dialog.Name == "SteamGridDbPicker");
            var results = picker.GetVisualDescendants().OfType<UniformGrid>().Single();
            var scroll = picker.GetVisualDescendants().OfType<ScrollViewer>().Single(control => control.Name == "SteamGridDbScroll");
            var savedKey = _store.Load().Preferences.SteamGridDbKeyBlob;
            Require(savedKey != "artwork-fixture-key" && WindowsProtectedSecret.Unprotect(savedKey) == "artwork-fixture-key",
                "SteamGridDB setup did not persist the protected key.");
            Require(Equals(((Button)results.Children[0]).Tag, 1) && ((Button)results.Children[0]).Classes.Contains("selected"),
                "The highest-scoring artwork was not preselected.");
            foreach (var (width, height, columns) in new[] { (730, 510, 3), (1230, 805, 4), (1600, 900, 4) })
            {
                (Width, Height) = (width, height);
                await WaitFor(() => results.Columns == columns && results.Children[0].Bounds.Width >= 150 &&
                    results.Children[0].Bounds.Bottom <= scroll.Viewport.Height,
                    "The artwork grid did not reflow to large previews at the expected viewport.");
                await Task.Delay(70);
                Capture(Path.Combine(captures, $"steamgriddb-picker-{width}.png"));
            }
            var sort = picker.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Sort artwork");
            var choices = sort.ContextMenu ?? throw new InvalidOperationException("Missing artwork sort choices.");
            Click(sort);
            choices.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Largest")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitFor(() => Equals(((Button)results.Children[0]).Tag, 14), "The artwork picker did not sort by resolution.");
            Click(sort);
            choices.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Top rated")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitFor(() => Equals(((Button)results.Children[0]).Tag, 1), "The artwork picker did not return to score order.");
            Click(picker.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Next")));
            await WaitFor(() => results.Children.Count == 2, "The artwork picker did not advance to the next page.");
            Click((Button)results.Children[0]);
            Click(picker.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use artwork")));
            await WaitFor(() => DialogHost.GetVisualDescendants().OfType<MediaFileField>().Any(field =>
                field.FileLabel == "Portrait artwork" && field.SelectedPath?.EndsWith("/13.png", StringComparison.Ordinal) == true),
                "The chosen artwork did not return to Manage metadata.");
            Require(handler.OriginalRequests == 0 && game.CustomPortraitId == null,
                "Browsing SteamGridDB downloaded or saved the original image too early.");
            Click(DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save changes")));
            await metadata.WaitAsync(TimeSpan.FromSeconds(10));
            Require(handler.OriginalRequests == 1 && File.Exists(_store.CustomArtworkPath(game.CustomPortraitId)) &&
                _store.Load().Games.Single(entry => entry.Id == game.Id).CustomPortraitFileName == "SteamGridDB #13",
                "Saving from SteamGridDB did not import the chosen artwork into the profile.");

            var choosingIcon = ShowGameMetadata(game);
            UpdateLayout();
            Click(DialogHost.GetVisualDescendants().OfType<Button>().Single(button =>
                AutomationProperties.GetName(button) == "Browse SteamGridDB for game icon"));
            await WaitFor(() => DialogHost.GetVisualDescendants().OfType<UniformGrid>().Any(grid =>
                grid.Name == "SteamGridDbGrid" && grid.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null)),
                "The SteamGridDB icon picker did not load its thumbnail.");
            var iconPicker = DialogHost.Children.OfType<ModalDialog>().Single(dialog => dialog.Name == "SteamGridDbPicker");
            foreach (var (width, height, columns) in new[] { (730, 510, 3), (1230, 805, 4), (1600, 900, 4) })
            {
                (Width, Height) = (width, height);
                await WaitFor(() => iconPicker.GetVisualDescendants().OfType<UniformGrid>().Single().Columns == columns,
                    "The game icon grid did not reflow for the resized window.");
                await Task.Delay(70);
                Capture(Path.Combine(captures, $"steamgriddb-icons-{width}.png"));
            }
            Click(iconPicker.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use icon")));
            await WaitFor(() => DialogHost.GetVisualDescendants().OfType<MediaFileField>().Any(field =>
                field.FileLabel == "Game icon" && field.SelectedPath?.EndsWith("/5.ico", StringComparison.Ordinal) == true),
                "The chosen icon did not return to Manage metadata.");
            Require(handler.OriginalRequests == 1 && game.CustomIconId == null,
                "Choosing a SteamGridDB icon downloaded or saved it before confirmation.");
            Click(DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Save changes")));
            await choosingIcon.WaitAsync(TimeSpan.FromSeconds(10));
            Require(handler.OriginalRequests == 2 && File.Exists(_store.CustomArtworkPath(game.CustomIconId)) &&
                _store.Load().Games.Single(entry => entry.Id == game.Id).CustomIconFileName == "SteamGridDB #5",
                "Saving from SteamGridDB did not import the chosen icon into the profile.");
            await WaitFor(() => GetEntry(game).SidebarIcon is Bitmap, "The imported SteamGridDB icon did not load in the Library.");

            (Width, Height) = (1230, 805);
            var unmatched = ShowSteamGridDbPicker(new Game { Title = "Bloodborne" }, SteamGridDbKind.Backdrop,
                "artwork-fixture-key", CancellationToken.None);
            await WaitFor(() => DialogHost.Children.OfType<ModalDialog>().Any(dialog => dialog.Name == "SteamGridDbPicker"),
                "The unmatched artwork picker did not open.");
            var lookup = DialogHost.Children.OfType<ModalDialog>().Single(dialog => dialog.Name == "SteamGridDbPicker");
            UpdateLayout();
            await WaitFor(() => handler.SelectedGame == 187 && lookup.GetVisualDescendants().OfType<UniformGrid>()
                .Any(grid => grid.Children.Count == 12), "An exact title did not automatically load its backdrop artwork.");
            var title = lookup.GetVisualDescendants().OfType<TextBox>()
                .Single(control => AutomationProperties.GetName(control) == "SteamGridDB game title");
            var popup = lookup.GetLogicalDescendants().OfType<Popup>().Single(control => control.Name == "SteamGridDbTitleSuggestions");
            title.Focus();
            title.Text = "Bloodborrne";
            await WaitFor(() => popup.IsOpen && handler.BroadSearches > 0, "A misspelled title did not show fuzzy suggestions.");
            await Task.Delay(90);
            Capture(Path.Combine(captures, "steamgriddb-title-suggestions.png"));
            title.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            await WaitFor(() => !popup.IsOpen && title.Text == "Bloodborne" && lookup.GetVisualDescendants().OfType<UniformGrid>()
                .Any(grid => grid.Children.Count == 12), "Choosing a fuzzy suggestion did not load the matched game's artwork.");
            lookup.Close();
            await unmatched;
        }
        finally
        {
            DialogHost.CloseAll();
            (Width, Height) = (originalSize.Width, originalSize.Height);
            _steamGridDb = originalClient;
            _library.Preferences.SteamGridDbKeyBlob = originalKey;
            game.SteamId = originalAppId;
        }

        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private sealed class SteamGridDbPickerFixture(byte[] image, byte[] icon) : HttpMessageHandler
    {
        internal int OriginalRequests { get; private set; }
        internal int SelectedGame { get; private set; }
        internal int BroadSearches { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var address = request.RequestUri ?? throw new InvalidOperationException("Missing artwork fixture address.");
            HttpContent response;
            if (address.Host == "cdn2.steamgriddb.com")
            {
                if (address.AbsolutePath == "/icon/5.ico")
                {
                    OriginalRequests++;
                    response = new ByteArrayContent(icon);
                }
                else if (address.AbsolutePath.StartsWith("/grid/", StringComparison.Ordinal))
                {
                    OriginalRequests++;
                    response = new ByteArrayContent(image);
                }
                else
                {
                    var id = Int32.Parse(Path.GetFileNameWithoutExtension(address.AbsolutePath), CultureInfo.InvariantCulture);
                    using var cover = new SKBitmap(120, address.AbsolutePath == "/icons-thumb/5.png" ? 120 : 180);
                    using var canvas = new SKCanvas(cover);
                    var hue = id * 57 % 360;
                    canvas.Clear(SKColor.FromHsl(hue, 42, 28));
                    using var paint = new SKPaint { Color = SKColor.FromHsl((hue + 30) % 360, 55, 68), IsAntialias = true };
                    canvas.DrawCircle(60, 72, 24 + id % 10, paint);
                    paint.Color = SKColors.White;
                    canvas.DrawRect(25, 132, 70, 5, paint);
                    canvas.DrawRect(38, 144, 44, 3, paint);
                    using var png = cover.Encode(SKEncodedImageFormat.Png, 100);
                    response = new ByteArrayContent(png.ToArray());
                }
            }
            else if (address.AbsolutePath == "/api/v2/icons/steam/620")
            {
                response = new StringContent("""
                    {"success":true,"data":[{"id":5,"score":7,"width":64,"height":64,"url":"https://cdn2.steamgriddb.com/icon/5.ico","thumb":"https://cdn2.steamgriddb.com/icons-thumb/5.png"}]}
                    """);
            }
            else if (address.AbsolutePath.Contains("/search/autocomplete/", StringComparison.Ordinal))
            {
                var term = address.Segments[^1];
                if (term == "Blood") BroadSearches++;
                response = new StringContent(term is "Blood" or "Bloodborne"
                    ? """{"success":true,"data":[{"id":118,"name":"Bloodborne Kart"},{"id":187,"name":"Bloodborne"}]}"""
                    : """{"success":true,"data":[]}""");
            }
            else
            {
                if (address.AbsolutePath.EndsWith("/game/187", StringComparison.Ordinal)) SelectedGame = 187;
                var results = Enumerable.Range(1, 14).Select(id => new
                {
                    id, score = 15 - id, width = 600 + id, height = 900,
                    url = $"https://cdn2.steamgriddb.com/grid/{id}.png",
                    thumb = $"https://cdn2.steamgriddb.com/thumb/{id}.png"
                });
                response = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { success = true, data = results }));
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = response });
        }
    }

    private static void VerifyThemeMusicEffects()
    {
        var samples = new float[48_000];
        var quiet = new ThemeMusicSamples(new ThemeMusicFixtureTone(.025f), () => { }) { Gain = 1 };
        quiet.Read(samples);
        var dryLevel = quiet.Level;
        Require(dryLevel is > .01f and < .04f, "The theme music meter did not measure the decoded tone.");
        quiet.Gain = 0;
        quiet.Read(samples);
        Require(quiet.Level == 0 && samples.All(sample => sample == 0), "Muting left audio or meter activity.");

        var normalized = new ThemeMusicSamples(new ThemeMusicFixtureTone(.025f), () => { }) { Gain = 1, Normalize = true };
        for (var block = 0; block < 8; block++) normalized.Read(samples);
        Require(normalized.Level > dryLevel * 1.5f, "Theme music normalization did not raise a quiet recording.");

        var previousLevel = 0f;
        foreach (var target in new[] { -19f, -14f, -11f })
        {
            var preset = new ThemeMusicSamples(new ThemeMusicFixtureTone(.18f), () => { })
            {
                Gain = 1,
                Normalize = true,
                TargetLoudnessDb = target
            };
            for (var block = 0; block < 8; block++) preset.Read(samples);
            Require(preset.Level > previousLevel, "The theme music loudness presets were not ordered from quiet to loud.");
            previousLevel = preset.Level;
        }

        var reverb = new ThemeMusicSamples(new ThemeMusicFixtureTone(.8f, impulse: true), () => { }) { Gain = 1, Reverb = 1 };
        reverb.Read(samples);
        Require(samples.Skip(1000).Any(sample => Math.Abs(sample) > .00001f), "The reverb did not create a tail after an impulse.");
    }

    private sealed class ThemeMusicFixtureTone(float amplitude, bool impulse = false) : ISampleProvider
    {
        private int _frame;
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48_000, 1);

        public int Read(Span<float> buffer)
        {
            for (var sample = 0; sample < buffer.Length; sample++, _frame++)
                buffer[sample] = impulse
                    ? (_frame == 0 ? amplitude : 0f)
                    : amplitude * MathF.Sin(_frame * (2f * MathF.PI * 440 / 48_000));
            return buffer.Length;
        }
    }

    private async Task VerifyThemeMusicTransitions(string sample)
    {
        var theme = Guid.NewGuid().ToString("N") + ".wav";
        var path = _store.ThemeMusicPath(theme) ?? throw new InvalidOperationException("Could not resolve the WAV fixture path.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(sample, path);
        var first = new Game { Title = "First theme", ThemeMusicFile = theme };
        var second = new Game { Title = "Second theme", ThemeMusicFile = theme };
        var noTheme = new Game { Title = "No theme" };

        try
        {
            SelectThemeMusic(first);
            await Task.Delay(700);
            Require(!_themeMusic.IsPlaying, "Theme music started before the selection dwell elapsed.");
            await WaitFor(() => _themeMusic.Volume is > 0 and < .3f, "The first theme did not fade in.");
            await WaitFor(() => _themeMusic.Volume == .3f, "The first theme did not reach its usual volume.");

            SelectThemeMusic(second);
            Require(_themeMusic.IsPlaying, "Switching games stopped the first theme without fading out.");
            await WaitFor(() => _themeMusic.Volume is > 0 and < .3f, "The first theme did not fade out.");
            SelectThemeMusic(noTheme);
            await WaitFor(() => !_themeMusic.IsPlaying, "The first theme did not stop at the end of the fade.");
            await Task.Delay(1000);
            Require(!_themeMusic.IsPlaying, "A skipped game's delayed theme started playing.");

            SelectThemeMusic(first);
            await WaitFor(() => _themeMusic.IsPlaying, "Theme playback did not resume for a new selection.");
            SelectThemeMusic(second);
            StopThemeMusic();
            Require(!_themeMusic.IsPlaying, "Stopping the theme left the outgoing player active.");
            await Task.Delay(1100);
            Require(!_themeMusic.IsPlaying, "A stopped theme started after its selection delay.");
        }
        finally
        {
            StopThemeMusic();
            File.Delete(path);
        }
    }
}
