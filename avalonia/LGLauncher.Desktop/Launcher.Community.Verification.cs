using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LGLauncher.Components;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyProfileLinks(string preview)
    {
        var game = _library.Games.First(item => item.SteamId > 0);
        var media = new CommunityMedia("image/png", Convert.ToBase64String(FixtureScreenshot()));
        using var fixture = new CommunityFixture((uint)game.SteamId) { FullPageMedia = media, FullPageLogo = media };
        using var client = new SocialAccountsClient(new Uri("https://community.fixture/"), fixture);
        var previous = _socialAccounts;
        _socialAccounts = client;
        try
        {
            SetSocialSession(new SocialSession { AccessToken = new string('a', 64), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
            SetSocialProfile(new SocialProfile("Local Player", "", "794835217", new EntityTagHeaderValue("\"fixture\"")), null);
            OpenCommunityProfile(Guid.NewGuid());
            const string title = "Active in these communities";
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<HeaderedContentControl>().Any(section => Equals(section.Header, title)), "The fixture profile did not show community links.");
            var activity = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>().Single(section => Equals(section.Header, title));
            foreach (var width in new[] { 730, 1080 })
            {
                (Width, Height) = (width, 610);
                await Task.Delay(200);
                activity.BringIntoView();
                await Task.Delay(200);
                UpdateLayout();
                var heading = activity.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == title);
                var links = activity.GetVisualDescendants().OfType<Button>().ToArray();
                Require(links.Length == 3, "Missing community links.");
                foreach (var link in links)
                {
                    var icon = link.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("lg-game-icon"));
                    var caption = link.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == AutomationProperties.GetName(link));
                    Require(icon.TranslatePoint(default, heading) is { } origin && Math.Abs(origin.X) < 1 &&
                        Equals(caption.Foreground, heading.Foreground), "Community link inset or text colour differs from the heading.");
                }
                Capture(width == 730 ? preview : Path.Combine(Path.GetDirectoryName(preview)!, "profile-links-columns.png"));
            }
        }
        finally
        {
            SetSocialSession(null);
            _socialAccounts = previous;
        }
    }

    private async Task VerifyCommunityHub(string captures, (int Width, int Height)[] sizes)
    {
        if (!OperatingSystem.IsWindows()) return;
        var game = _library.Games.First(item => item.SteamId > 0);
        var folder = Directory.CreateDirectory(Path.Combine(captures, "community-originals")).FullName;
        var originalPath = Path.Combine(folder, "fixture.png");
        var capturedOriginal = Path.Combine(captures, "capture-original.png");
        var original = File.Exists(capturedOriginal) ? await File.ReadAllBytesAsync(capturedOriginal) : FixtureScreenshot();
        await File.WriteAllBytesAsync(originalPath, original);
        var hdrFolder = Directory.CreateDirectory(Path.Combine(captures, "community-hdr-originals")).FullName;
        await Task.Run(() => VerifyHdrDerivatives(Path.Combine(hdrFolder, "fixture.jxr")));

        using var fixture = new CommunityFixture((uint)game.SteamId);
        using var client = new SocialAccountsClient(new Uri("https://community.fixture/"), fixture);
        var previousClient = _socialAccounts;
        _socialAccounts = client;
        var session = new SocialSession { AccessToken = new string('a', 64), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        try
        {
            SetSocialSession(session);
            SetSocialProfile(new SocialProfile("Local Player", "", "794835217", new EntityTagHeaderValue("\"fixture\"")), null);
            Status("");
            SelectGame(game);
            await WaitFor(() => _artwork.Picture != null && CommunityHubButton.IsEffectivelyVisible,
                "The fixture game did not load its Community hub entry and artwork.");
            var hub = ShowCommunityHub((uint)game.SteamId, game, folder);
            await WaitFor(() => TextVisible("No screenshots have been shared here yet."), "The empty hub did not load.");
            Capture(Path.Combine(captures, "community-hub-empty.png"));
            PressButton("My captures");
            await WaitFor(() => FindCommunityButton("Prepare preview") is { IsEnabled: true },
                "The screenshot manager did not find the isolated original.");
            await WaitFor(() => ActiveModDialog!.GetVisualDescendants().OfType<ProgressBar>().Any(bar =>
                bar.Value == CommunityFixture.ProfileBytes && bar.Maximum == 1_000_000_000 &&
                AutomationProperties.GetName(bar) == "Account storage usage"),
                "The screenshot manager did not display the account's shared 1 GB allowance.");
            Require(FindCommunityButton("Post screenshot")?.IsEnabled == false, "A post was available before preparing the derivative.");
            Capture(Path.Combine(captures, "community-capture-manager-initial.png"));
            var notify = ActiveModDialog!.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => AutomationProperties.GetName(toggle) == "Notify friends");
            notify.IsChecked = true;
            PressButton("Prepare preview");
            await WaitFor(() => FindCommunityButton("Post screenshot")?.IsEnabled == true,
                "The screenshot manager did not prepare the AVIF derivative.");
            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Community Hub fixture did not resize.");
                UpdateLayout();
                Require(FindCommunityButton("Post screenshot") is { IsEffectivelyVisible: true } && HasOutputFormat("AVIF"),
                    "The screenshot manager's output size or post button fell outside the viewport.");
                Capture(Path.Combine(captures, $"community-capture-manager-{width}.png"));
            }
            CapturePreparedPreview("community-capture-manager-preview.png");
            fixture.RejectUploadForQuota = true;
            PressButton("Post screenshot");
            await WaitFor(() => TextVisible("This screenshot would exceed your 1 GB account storage allowance.") &&
                TextVisible("Account storage · 1 GB of 1 GB used"),
                "The upload form did not show the quota rejection and refreshed storage usage.");
            Capture(Path.Combine(captures, "community-capture-manager-quota-full.png"));
            fixture.RejectUploadForQuota = false;
            PressButton("Post screenshot");
            await WaitFor(() => FindCommunityButton("View screenshot") != null, "The posted screenshot did not appear in the hub.");
            Require(fixture.Uploaded is { Length: > 12 } bytes && bytes.AsSpan(4, 8).SequenceEqual("ftypavif"u8) &&
                (await File.ReadAllBytesAsync(originalPath)).SequenceEqual(original),
                "Publishing must upload AVIF while preserving the local original.");
            PressButton("My captures");
            await WaitFor(() => ActiveModDialog!.GetVisualDescendants().OfType<ProgressBar>().Any(bar =>
                bar.Value == CommunityFixture.ProfileBytes + fixture.Uploaded!.Length &&
                bar.Maximum == 1_000_000_000), "The account's used space did not reflect the published screenshot.");
            Capture(Path.Combine(captures, "community-capture-manager-used-storage.png"));
            ActiveModDialog!.Close();

            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Community Hub did not resize.");
                UpdateLayout();
                Capture(Path.Combine(captures, $"community-hub-{width}.png"));
            }
            PressButton("View screenshot");
            await WaitFor(() => ActiveModDialog?.GetVisualDescendants().OfType<Image>().Any(image =>
                AutomationProperties.GetName(image) == "Shared screenshot" && image.Source != null) == true,
                "The shared image did not display.");
            Capture(Path.Combine(captures, "community-post-preview.png"));
            ActiveModDialog!.Close();

            PressButton("Make public");
            await WaitFor(() => FindCommunityButton("Make friends only") != null, "The hub did not display the changed visibility.");
            Capture(Path.Combine(captures, "community-post-public.png"));
            PressButton("Delete post");
            await WaitFor(() => FindCommunityButton("Delete") != null, "The hub did not confirm deletion.");
            Capture(Path.Combine(captures, "community-delete-confirmation.png"));
            PressButton("Delete");
            await WaitFor(() => TextVisible("No screenshots have been shared here yet."), "The deleted screenshot remained in the hub.");
            Capture(Path.Combine(captures, "community-hub-after-deletion.png"));

            var hdrManager = ShowCaptureManager(client, session, game, CancellationToken.None, hdrFolder);
            await WaitFor(() => FindCommunityButton("Prepare preview") is { IsEnabled: true }, "The HDR capture manager did not load.");
            Capture(Path.Combine(captures, "community-capture-hdr-options.png"));
            PressButton("Prepare preview");
            await WaitFor(() => HasOutputFormat("HDR JPEG XR"), "Preparing the HDR capture did not preserve its JPEG XR format.");
            CapturePreparedPreview("community-capture-hdr-preserved.png");
            var toneMap = ActiveModDialog!.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => AutomationProperties.GetName(toggle) == "Convert HDR to SDR");
            toneMap.IsChecked = true;
            Require(FindCommunityButton("Post screenshot")?.IsEnabled == false, "Changing the HDR output kept the old derivative ready to post.");
            PressButton("Prepare preview");
            await WaitFor(() => HasOutputFormat("AVIF"), "The HDR to SDR control did not prepare an AVIF derivative.");
            CapturePreparedPreview("community-capture-hdr-to-sdr.png");
            ActiveModDialog!.Close();
            await hdrManager;

            ActiveModDialog!.Close();
            await hub;

            fixture.FullPageMedia = await Task.Run(() => EncodeCommunityAttachment(originalPath, CancellationToken.None));
            var logoPath = Path.Combine(folder, "catalogue-logo.png");
            using (var logo = new SKBitmap(290, 62, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                logo.Erase(SKColors.Transparent);
                using var canvas = new SKCanvas(logo);
                using var font = new SKFont(SKTypeface.Default, 39);
                using var paint = new SKPaint { Color = SKColors.LightGoldenrodYellow, IsAntialias = true };
                canvas.DrawText("CATALOGUE", 6, 48, SKTextAlign.Left, font, paint);
                using var png = logo.Encode(SKEncodedImageFormat.Png, 100);
                using var file = File.Create(logoPath);
                png.SaveTo(file);
            }
            fixture.FullPageLogo = await Task.Run(() => EncodeCatalogueArtwork(logoPath, 900, CancellationToken.None));
            await VerifyCommunityPages(game, fixture, captures, sizes);
            await VerifyOwnProfilePlaytime(game, fixture, captures, sizes, originalPath, logoPath);
        }
        finally
        {
            DialogHost.CloseAll();
            SetSocialSession(null);
            _socialAccounts = previousClient;
            Navigate(Page.SocialSettings);
        }

        Button? FindCommunityButton(string label) => ActiveModDialog?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => Equals(button.Content, label));
        bool TextVisible(string text) => ActiveModDialog?.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.IsEffectivelyVisible && label.Text == text) == true;
        bool HasOutputFormat(string format) => ActiveModDialog?.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.IsEffectivelyVisible && label.Text is { } value && !value.StartsWith("0 ", StringComparison.Ordinal) &&
            value.EndsWith($" · {format}", StringComparison.Ordinal)) == true;
        void PressButton(string label) => FindCommunityButton(label)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void CapturePreparedPreview(string filename)
        {
            var image = ActiveModDialog!.GetVisualDescendants().OfType<Image>().Single(control =>
                AutomationProperties.GetName(control) == "Screenshot upload preview");
            image.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(captures, filename));
        }
    }

    private async Task VerifyOwnProfilePlaytime(Game game, CommunityFixture fixture, string captures,
        (int Width, int Height)[] sizes, string heroFile, string logoFile)
    {
        var now = DateTime.UtcNow;
        var legacy = new Game
        {
            Title = "Legacy playtime", PlaySeconds = 7200, LastPlayedUtc = now.AddHours(-1),
            CustomArtworkId = Guid.NewGuid().ToString("N"), CustomLogoId = Guid.NewGuid().ToString("N")
        };
        var expired = new Game { Title = "Expired playtime", LastPlayedUtc = now.AddDays(-15) };
        expired.RecordTrackedPlaytime(1800, now.AddDays(-15));
        _library.Games.AddRange([legacy, expired]);
        fixture.ShowOwnProfile = true;
        var previousLogos = _library.Preferences.UseGameLogos;
        var heroPath = _store.CustomArtworkPath(legacy.CustomArtworkId)!;
        var logoPath = _store.CustomArtworkPath(legacy.CustomLogoId)!;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(heroPath)!);
            File.Copy(heroFile, heroPath);
            File.Copy(logoFile, logoPath);
            _library.Preferences.UseGameLogos = true;
            Navigate(Page.Home);
            await WaitFor(ShowsLocalLayers, "The Home shelf did not layer the local non-Steam hero and logo.");
            Capture(Path.Combine(captures, "community-home-local-banner.png"));

            OpenCommunityProfile();
            await WaitFor(() => GamePlaytime(game.Title) != null, "The owner profile's Recently played did not load.");
            await WaitFor(ShowsLocalLayers, "The owner profile did not layer the local non-Steam hero and logo.");
            Require(GamePlaytime(game.Title) == "Playtime last two weeks: 1 h 30 min",
                "The owner profile discarded its published playtime when the local title had only legacy totals.");
            Require(GamePlaytime(legacy.Title) == "Playtime last two weeks: No session history yet",
                "The owner profile did not explain the missing session history for the legacy title.");
            Require(GamePlaytime(expired.Title) == "Playtime last two weeks: 0 h 0 min",
                "The owner profile did not distinguish expired tracked playtime from missing history.");

            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The owner profile did not resize.");
                UpdateLayout();
                Capture(Path.Combine(captures, $"community-page-own-profile-{width}.png"));
            }
        }
        finally
        {
            fixture.ShowOwnProfile = false;
            _library.Preferences.UseGameLogos = previousLogos;
            _library.Games.Remove(legacy);
            _library.Games.Remove(expired);
            File.Delete(heroPath);
            File.Delete(logoPath);
        }

        bool ShowsLocalLayers() => PageBody.GetVisualDescendants().OfType<LandscapeGameCard>().Any(card =>
            card.Title == legacy.Title && card is { Artwork: not null, Logo: not null });

        string? GamePlaytime(string title) => PageBody.GetVisualDescendants().OfType<StackPanel>()
            .FirstOrDefault(panel => panel.Children.OfType<TextBlock>().Any(label => label.Text == title))?
            .Children.OfType<TextBlock>().FirstOrDefault(label =>
                label.Text?.StartsWith("Playtime last two weeks:", StringComparison.Ordinal) == true)?.Text;
    }

    private async Task VerifyCommunityPages(Game game, CommunityFixture fixture, string captures, (int Width, int Height)[] sizes)
    {
        PressPageButton(CommunityHubButton);
        await WaitFor(() => FindPageButton("Open A gallery of captures") != null &&
            FindPageButton("Open A review from the fixture") != null, "Game Details did not open the full-page Hub.");
        await WaitFor(() => PageBody.GetVisualDescendants().OfType<Image>().Any(image =>
            AutomationProperties.GetName(image) == "Post thumbnail" && image.Source != null), "The gallery thumbnail did not load.");
        Require(FindPageButton("Refresh") == null && FindPageButton("My captures") == null && CommunityCreateButton.IsEffectivelyVisible,
            "Hub actions did not move to the page title.");
        var loads = fixture.FullPageFeedLoads;
        HandleKeys(this, new KeyEventArgs { Key = Key.F5 });
        await WaitFor(() => fixture.FullPageFeedLoads > loads && FindPageButton("Open A gallery of captures") != null,
            "F5 did not refresh the hub feed.");
        await WaitFor(() => PageBody.GetVisualDescendants().OfType<Border>().Any(border =>
            border.Name == "CommunityGameBanner" && border.Child is Image { Source: not null }) &&
            PageBody.GetVisualDescendants().OfType<Image>().Any(image =>
                AutomationProperties.GetName(image) == "Post thumbnail" && image.Source != null),
            "The Hub banner and thumbnail artwork did not load after refresh.");

        var sparseCard = new Border { Height = 50 };
        var sparseFeed = new CommunityFeedPanel { Children = { sparseCard } };
        sparseFeed.Measure(new Size(610, 100));
        sparseFeed.Arrange(new Rect(0, 0, 610, 100));
        Require(Math.Abs(sparseCard.Bounds.Width - 500) < 1, "A single post did not use the available space up to its width limit.");

        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The full-page Hub did not resize.");
            UpdateLayout();
            var grid = PageBody.GetVisualDescendants().OfType<Grid>().Single(control => control.Name == "CommunityHubLayout");
            var measuredColumns = grid.Bounds.Width >= 740 ? 2 : 1;
            Require(grid.ColumnDefinitions.Count == measuredColumns, "The Hub did not adapt its game information to the viewport.");
            var sidebar = grid.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "CommunityGameInformation");
            var banner = sidebar.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "CommunityGameBanner");
            Require(banner.BorderThickness.Bottom == 1 && Math.Abs(banner.Bounds.Width -
                (sidebar.Bounds.Width - sidebar.BorderThickness.Left - sidebar.BorderThickness.Right)) < 2,
                "The banner did not fill the panel above its divider.");
            Require(TextVisible("Loosey reviews") && !sidebar.GetVisualDescendants().OfType<HeaderedContentControl>()
                .Any(section => section.Header is "Steam reviews" or "Loosey reviews"), "Reviews used nested cards.");
            var feed = grid.GetVisualDescendants().OfType<CommunityFeedPanel>().Single();
            var galleryCard = feed.Children.OfType<Button>().Single(card => card.GetVisualDescendants().OfType<Image>()
                .Any(image => AutomationProperties.GetName(image) == "Post thumbnail"));
            var thumbnail = galleryCard.GetVisualDescendants().OfType<Image>().Single(image =>
                AutomationProperties.GetName(image) == "Post thumbnail");
            Require(Math.Abs(thumbnail.Bounds.Width - (galleryCard.Bounds.Width -
                galleryCard.BorderThickness.Left - galleryCard.BorderThickness.Right)) < 2,
                $"The gallery thumbnail ({thumbnail.Bounds.Width:0.0}) did not span the post card ({galleryCard.Bounds.Width:0.0}) at {width} DIPs.");
            Require(feed.Children.All(card => card.Bounds.Width <= 501),
                "A post card exceeded the maximum feed width.");
            Capture(Path.Combine(captures, $"community-page-hub-{width}.png"));
            if (measuredColumns == 1)
            {
                FindPageButton("Open A gallery of captures")!.BringIntoView();
                UpdateLayout();
                Capture(Path.Combine(captures, $"community-page-hub-feed-{width}.png"));
                ContentScroll.Offset = default;
            }
        }

        var gallery = FindPageButton("Open A gallery of captures")!;
        Require(!gallery.GetVisualDescendants().OfType<Button>().Any(),
            "The gallery card included a separate button.");
        gallery.BringIntoView();
        await WaitFor(() => HasAuthorAvatar(gallery), "The hub card did not load the author's avatar.");
        PressPageButton(gallery);
        await WaitFor(() => TextVisible("Image 1 of 2") && TextVisible("Thanks for sharing these."), "The gallery detail did not display its image and comments.");
        Require(PageTitle.Text == "A gallery of captures" && !TextVisible("A gallery of captures"),
            "The gallery title did not replace the generic page title.");
        var author = FindPageButton("Fixture Player")!;
        await WaitFor(() => HasAuthorAvatar(author), "The gallery detail did not load the author's avatar.");
        PressPageButton(FindPageButton("Next image")!);
        await WaitFor(() => TextVisible("Image 2 of 2") && FindPageButton("Next image")?.IsEnabled == false,
            "The gallery did not advance to its final image.");
        Capture(Path.Combine(captures, "community-page-gallery.png"));
        await VerifyCommunitySharing();

        var icons = Directory.CreateDirectory(Path.Combine(_store.ArtworkDirectory, "icons"));
        await File.WriteAllBytesAsync(Path.Combine(icons.FullName, CommunityFixture.RemoteSteamAppId + ".jpg"), FixtureScreenshot());
        PressPageButton(FindPageButton("Fixture Player")!);
        await WaitFor(() => TextVisible("A profile from the fixture.") && FindActiveCommunityButton(CommunityFixture.NonSteamTitle) != null,
            "The gallery author did not open a profile with active communities.");
        Require(TextVisible("Playtime last two weeks: 1 h 30 min") && FindPageButton("View review") != null &&
            FindPageButton("Fourth fixture game") == null, "Recently played did not show its two-week time, review, and three-game limit.");
        Require(PageBody.GetVisualDescendants().OfType<LandscapeGameCard>().Count(card => card.Width == 176 && !card.IsArchived) == 3,
            "Recently played did not render three large, full-colour cards.");
        var catalogueCard = PageBody.GetVisualDescendants().OfType<LandscapeGameCard>()
            .Single(card => card.Title == CommunityFixture.NonSteamTitle);
        await WaitFor(() => catalogueCard is { Artwork: not null, Logo: not null },
            "The peer profile did not layer the approved non-Steam hero and logo.");
        var friends = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>().Single(section => Equals(section.Header, "Friends"));
        var activity = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .Single(section => Equals(section.Header, "Active in these communities"));
        var communityLinks = activity.GetVisualDescendants().OfType<Button>().ToArray();
        Require(communityLinks.Select(AutomationProperties.GetName).SequenceEqual(
            ["Fixture Community Game", CommunityFixture.NonSteamTitle, CommunityFixture.RemoteSteamTitle]),
            "The profile did not keep the service ranking in its community links.");
        await WaitFor(() => communityLinks[2].GetVisualDescendants().OfType<Image>().Any(image => image.Source != null),
            "The profile did not load the cached Steam icon for a game outside the local library.");
        Require(communityLinks[1].GetVisualDescendants().OfType<SymbolIcon>().Any(icon => icon.IsEffectivelyVisible),
            "The non-Steam community did not display its fallback game icon.");
        foreach (var link in communityLinks)
        {
            var icon = link.GetVisualDescendants().OfType<Border>().Single(border => border.Classes.Contains("lg-game-icon"));
            var label = link.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == AutomationProperties.GetName(link));
            Require(icon.ClipToBounds && Equals(icon.CornerRadius, this.FindResource("LG.ControlRadius")) &&
                label.TranslatePoint(default, icon) is { } position && position.X > icon.Bounds.Width,
                "The community row did not place its rounded game icon to the left of the title.");
        }
        var recentlyPlayed = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .Single(section => Equals(section.Header, "Recently played"));
        var friendGrid = friends.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "CommunityProfileFriends");
        var friendAvatar = friends.GetVisualDescendants().OfType<SocialAvatarView>().Single(avatar =>
            AutomationProperties.GetName(avatar) == "Fixture Friend avatar");
        await WaitFor(() => friendAvatar.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null),
            "The friend avatar did not load.");
        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The community profile did not resize.");
            UpdateLayout();
            var friendsHeading = friends.GetVisualDescendants().OfType<ContentPresenter>().Single(presenter => Equals(presenter.Content, "Friends"));
            Require(friendAvatar.TranslatePoint(default, friendsHeading) is { X: >= 0 and <= 1 },
                "The friend row did not align with the Friends heading.");
            var sections = (Grid)friends.Parent!;
            if (sections.Bounds.Width < 740)
            {
                Require(activity.TranslatePoint(default, friends) is { } position && position.Y >= friends.Bounds.Height + 11,
                    "Active communities did not follow Friends in the stacked layout.");
                Require(friendGrid.Bounds.Width < 372 || Grid.GetColumn(friendGrid.Children[1]) == 1,
                    "The stacked Friends panel did not use its available width for columns.");
            }
            else
            {
                Require(Grid.GetColumn(friends) == 1 && ReferenceEquals(recentlyPlayed.Parent, activity.Parent) &&
                    friendGrid.ColumnDefinitions.Count == 1,
                    "The wide profile did not keep Friends in the right column.");
                friends.MinHeight = recentlyPlayed.Bounds.Height + activity.Bounds.Height + 150;
                UpdateLayout();
                Require(activity.TranslatePoint(default, recentlyPlayed) is { } position &&
                    Math.Abs(position.Y - recentlyPlayed.Bounds.Height - 12) < 1,
                    "A tall Friends panel stretched the spacing between the left-column sections.");
                friends.MinHeight = 0;
                UpdateLayout();
            }
            Capture(Path.Combine(captures, $"community-page-profile-{width}.png"));
            activity.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(captures, $"community-page-profile-communities-{width}.png"));
            ContentScroll.Offset = default;
        }
        OpenCommunityProfile(relationshipId: fixture.ProfileRelationshipId);
        await WaitFor(() => TextVisible("Fixture Friend prefers not to share recently played games.") &&
            TextVisible("Fixture Friend prefers not to share their friends list.") && TextVisible("No active communities in the last 90 days."),
            "The peer profile did not distinguish withheld sections from an empty public section.");
        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The private peer profile did not resize.");
            UpdateLayout();
            var panels = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
                .Where(section => section.Header is "Recently played" or "Active in these communities" or "Friends").ToArray();
            Require(panels.Length == 3 && panels.All(panel => panel.Bounds.Width > 0 && panel.Bounds.Height > 0),
                "A withheld section lost its panel.");
            Capture(Path.Combine(captures, $"community-page-profile-visibility-{width}.png"));
        }
        MoveInHistory(-1);
        await WaitFor(() => FindPageButton("Fixture Friend") != null, "Back did not restore the shared peer profile.");
        PressPageButton(FindActiveCommunityButton(CommunityFixture.NonSteamTitle)!);
        await WaitFor(() =>
        {
            var banner = PageBody.GetVisualDescendants().OfType<Border>().FirstOrDefault(control => control.Name == "CommunityGameBanner");
            return banner?.GetVisualDescendants().OfType<Image>().Count(image => image.Source != null) == 2;
        }, "The non-Steam Hub did not display a hero and a logo in the same banner.");
        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The non-Steam Hub did not resize.");
            UpdateLayout();
            Capture(Path.Combine(captures, $"community-page-catalogue-banner-{width}.png"));
        }
        MoveInHistory(-1);
        await WaitFor(() => TextVisible("A profile from the fixture."), "Back from the non-Steam Hub did not restore the profile.");
        MoveInHistory(-1);
        await WaitFor(() => TextVisible("Image 1 of 2"), "Back from the profile did not restore the gallery.");

        Require(CommunityPostBackHost.Content is Button { IsEffectivelyVisible: true } &&
            AutomationProperties.GetName((Button)CommunityPostBackHost.Content) == "Back",
            "The gallery did not show its header Back button.");
        PressPageButton((Button)CommunityPostBackHost.Content!);
        await WaitFor(() => FindPageButton("Open Which route?") != null, "The header Back button did not restore the Hub.");
        PressPageButton(FindPageButton("Open A review from the fixture")!);
        await WaitFor(() => TextVisible("Example GPU") && TextVisible("I enjoyed the game and would recommend it."),
            "Review details did not show the current review and its system specs.");
        Require(PageTitle.Text == "A review from the fixture" && !TextVisible("A review from the fixture") &&
            TextVisible("Recommended"), "Review detail repeated the title or missed the verdict.");
        var reviewLayout = PageBody.GetVisualDescendants().OfType<Grid>()
            .Single(control => control.Name == "CommunityReviewLayout");
        var reviewBody = PanelNamed("CommunityReviewBody");
        var reviewDetails = PanelNamed("CommunityReviewDetails");
        var reviewHistory = PanelNamed("CommunityReviewHistory");
        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The review page did not resize.");
            UpdateLayout();
            var sideBySide = reviewLayout.Bounds.Width >= 740;
            Require(reviewLayout.ColumnDefinitions.Count == (sideBySide ? 2 : 1) &&
                reviewDetails.TranslatePoint(default, reviewBody) is { } details &&
                (sideBySide ? details.X >= reviewBody.Bounds.Width : details.Y >= reviewBody.Bounds.Height) &&
                reviewHistory.TranslatePoint(default, reviewDetails) is { } history && history.Y >= reviewDetails.Bounds.Height,
                $"The review panels were not in the expected order at {width} DIPs.");
            Capture(Path.Combine(captures, $"community-review-{width}.png"));
        }
        PressPageButton(FindPageButton("Show revisions")!);
        await WaitFor(() => reviewHistory.GetVisualDescendants().OfType<Button>().Any(control =>
            control.Name == "CommunityReviewRevision"), "The review did not load its revision history.");
        Require(!TextVisible("Older fixture text"), "The revision history showed the old review body before expansion.");
        PressPageButton(reviewHistory.GetVisualDescendants().OfType<Button>().Single(control => control.Name == "CommunityReviewRevision"));
        Require(TextVisible("Older fixture text") && TextVisible("Older GPU") && TextVisible("Mixed"),
            "The expanded revision did not preserve the previous text, specs, and verdict.");
        Capture(Path.Combine(captures, "community-review-expanded-history.png"));
        PressPageButton((Button)CommunityPostBackHost.Content!);
        await WaitFor(() => FindPageButton("Open Which route?") != null, "Back from the review did not restore the Hub.");
        PressPageButton(FindPageButton("Open Which route?")!);
        await WaitFor(() => FindPageButton("The forest") != null, "The poll did not display its choices.");
        PressPageButton(FindPageButton("The forest")!);
        await WaitFor(() => TextVisible("Poll results") && PageBody.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.Text?.Contains("Your vote", StringComparison.Ordinal) == true), "The chosen answer did not show poll results.");
        Capture(Path.Combine(captures, "community-page-poll.png"));

        MoveInHistory(-1);
        await WaitFor(() => FindPageButton("Create post") != null, "Back did not restore the Hub actions.");
        PressPageButton(FindPageButton("Create post")!);
        await WaitFor(() => FindPageButton("Publish post") is { IsEnabled: true }, "The composer did not load.");
        Require(_page == Page.CommunityHub && ActiveModDialog != null, "The composer did not open over the Hub as a modal.");
        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The composer did not resize.");
            UpdateLayout();
            Capture(Path.Combine(captures, $"community-page-composer-{width}.png"));
        }
        PressPageButton(FindPageButton("Cancel")!);
        await WaitFor(() => ActiveModDialog == null, "The composer did not close.");
        var firstImage = Path.Combine(captures, "community-originals", "fixture.png");
        var secondImage = Path.Combine(captures, "community-originals", "second.png");
        File.Copy(firstImage, secondImage, overwrite: true);
        const string detectedSpecs = "OS: Fixture Linux\nKernel: linux-lts (6.12.1-1-lts)\nCPU: Fixture CPU\nRAM: 32 GiB";
        var composer = ShowCommunityComposer(new CommunityHubLocation(SteamAppId: (uint)game.SteamId, LocalGame: game),
            (multiple, _) => Task.FromResult(multiple ? new[] { firstImage, secondImage } : new[] { firstImage }),
            _ => Task.FromResult<string?>(detectedSpecs));
        await WaitFor(() => FindPageButton("Publish post") is { IsEnabled: true }, "The fixture composer did not open.");
        await SelectComposerMode("Gallery", () => FindPageButton("Add gallery images") != null);
        Require(FindPageButton("Remove fixture.png") == null && FindPageButton("Remove second.png") == null,
            "The empty gallery should start without attachment rows.");
        PressPageButton(FindPageButton("Publish post")!);
        await WaitFor(() => TextVisible("Add at least one image."), "The missing gallery image was not flagged.");
        PressPageButton(FindPageButton("Add gallery images")!);
        await WaitFor(() => FindPageButton("Remove fixture.png") != null && FindPageButton("Remove second.png") != null,
            "The gallery did not add selected files.");
        Capture(Path.Combine(captures, "community-page-compose-gallery.png"));
        PressPageButton(FindPageButton("Remove fixture.png")!);
        Require(FindPageButton("Remove fixture.png") == null && FindPageButton("Remove second.png") != null,
            "The gallery did not remove only the selected file.");
        await SelectComposerMode("Poll", () => FindPageButton("Add answer") != null &&
            CurrentCommunitySurface().GetVisualDescendants().OfType<TextBox>().Count(box =>
                box.IsEffectivelyVisible && AutomationProperties.GetName(box)?.StartsWith("Answer ", StringComparison.Ordinal) == true) == 2);
        Capture(Path.Combine(captures, "community-page-compose-poll.png"));
        await SelectComposerMode("Review", () => FindPageButton("Publish review") is { IsEnabled: true } &&
            CurrentCommunitySurface().GetVisualDescendants().OfType<ToggleSwitch>().Any(toggle =>
                toggle.IsEffectivelyVisible && AutomationProperties.GetName(toggle) == "Share system specs"));
        var shareSpecs = CurrentCommunitySurface().GetVisualDescendants().OfType<ToggleSwitch>().Single(toggle =>
            AutomationProperties.GetName(toggle) == "Share system specs");
        Require(shareSpecs.IsChecked == false, "System specs must start opted out.");
        shareSpecs.IsChecked = true;
        await WaitFor(() => CurrentCommunitySurface().GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.Name == "CommunityReviewSpecsPreview" && label.Text == detectedSpecs), "Detected system specs did not appear in the review preview.");
        Capture(Path.Combine(captures, "community-page-compose-review.png"));
        await SelectComposerMode("Text", () => FindPageButton("Publish post") is { IsEnabled: true });
        var title = CurrentCommunitySurface().GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Title");
        var text = CurrentCommunitySurface().GetVisualDescendants().OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "Post text");
        PressPageButton(FindPageButton("Publish post")!);
        await WaitFor(() => AutomationProperties.GetHelpText(title) == "Enter a title." &&
            AutomationProperties.GetHelpText(text) == "Enter the post text." &&
            CurrentCommunitySurface().GetVisualDescendants().OfType<Border>().Count(border =>
                border.Name == "CommunityInvalidOutline" && border.IsEffectivelyVisible) == 2,
            "The composer did not mark the missing title and body.");
        Capture(Path.Combine(captures, "community-page-compose-validation.png"));
        title.Text = "A fixture post";
        text.Text = "The draft stays available if publishing fails.";
        fixture.RejectFullPagePublish = true;
        PressPageButton(FindPageButton("Publish post")!);
        await WaitFor(() => TextVisible("Could not publish. Your draft is still here."), "The composer did not report the failed publish.");
        Require(title.Text == "A fixture post" && text.Text == "The draft stays available if publishing fails.",
            "The composer discarded the active draft after a failed request.");
        fixture.RejectFullPagePublish = false;
        PressPageButton(FindPageButton("Publish post")!);
        await WaitFor(() => PageTitle.Text == "A fixture post" && FindPageButton("Post comment") != null,
            "A successful composer retry did not open the published post.");
        await composer;
        Require(fixture.FullPageCreateRequests.Count == 2 && fixture.FullPageCreateRequests.Distinct().Count() == 1,
            "An unchanged draft used a new request identifier when retried.");

        fixture.CommunityRoutesUnavailable = true;
        OpenHub(new CommunityHubLocation(SteamAppId: (uint)game.SteamId, LocalGame: game));
        await WaitFor(() => TextVisible("The connected Social service has not enabled this Community feature yet.") &&
            PageBody.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null),
            "The older service error hid the matched game's artwork or failed to explain the missing routes.");
        fixture.CommunityRoutesUnavailable = false;
        await VerifyCatalogueOffer();

        Control CurrentCommunitySurface() => (Control?)ActiveModDialog ?? PageBody;
        async Task VerifyCommunitySharing()
        {
            var previousFriends = _socialFriends;
            var previousRecipient = SocialNotificationRecipient;
            const string recipient = "shared-post-fixture-recipient";
            _socialFriends = new([new SocialFriend(fixture.ProfileRelationshipId, "Share Fixture Friend", "123456789",
                "online", null, false, null)], [], [], []);
            SetSocialNotificationRecipient(recipient);
            try
            {
                var share = FindPageButton("Share") ?? throw new InvalidOperationException("The post did not offer Share.");
                share.BringIntoView();
                PressPageButton(share);
                await WaitFor(() => FindPageButton("Friend") is { IsEnabled: true }, "The Share dialog did not show its friend picker.");
                Require(FindPageButton("Send") is { IsEnabled: false } && FindPageButton("Copy link") == null,
                    "Sharing required a recipient and offered only in-app delivery.");
                foreach (var (width, height) in sizes)
                {
                    (Width, Height) = (width, height);
                    await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Share dialog did not resize.");
                    Capture(Path.Combine(captures, $"community-share-{width}.png"));
                }
                await SelectPreferenceOption(FindPageButton("Friend")!, "Share Fixture Friend");
                await WaitFor(() => FindPageButton("Send") is { IsEnabled: true }, "The friend choice did not enable Send.");
                Capture(Path.Combine(captures, "community-share-selected.png"));
                PressPageButton(FindPageButton("Send")!);
                await WaitFor(() => ActiveModDialog == null && fixture.ShareSent, "Share did not send the post to the selected friend.");

                await ReadCommunityShareNotices(_socialAccounts!, _socialSession!, CancellationToken.None);
                await ReadCommunityShareNotices(_socialAccounts!, _socialSession!, CancellationToken.None);
                var notification = _notifications.Items.Single(item => item.Kind == LauncherNotificationKind.FriendPostShared &&
                    item.IsVisibleTo(recipient));
                MoveInHistory(-1);
                await WaitFor(() => _page == Page.CommunityHub, "Back did not restore the Hub before testing notification navigation.");
                SetSocialNotificationRecipient("other-fixture-account");
                OpenNotification(notification);
                Require(_page == Page.CommunityHub, "A different signed-in account could open the notification.");
                SetSocialNotificationRecipient(recipient);
                var activeDialog = new ModalDialog("Open dialog fixture", 460);
                var modal = ShowModal(activeDialog);
                OpenNotification(notification, restore: true);
                Require(_page == Page.CommunityHub && !_notifications.Items.Single(item => item.Key == notification.Key).Read,
                    "A shared post was marked read before it could open behind a dialog.");
                activeDialog.Close();
                await modal;
                await WaitFor(() => _page == Page.CommunityPost && PageTitle.Text == "A gallery of captures" &&
                    _notifications.Items.Single(item => item.Key == notification.Key).Read,
                    "The notification did not open the exact shared post.");
            }
            finally
            {
                _socialFriends = previousFriends;
                SetSocialNotificationRecipient(previousRecipient);
            }
        }

        Button? FindPageButton(string label) => CurrentCommunitySurface().GetVisualDescendants().OfType<Button>()
            .Concat(ActiveModDialog == null ? [CommunityCreateButton] : Array.Empty<Button>())
            .FirstOrDefault(button => button.IsEffectivelyVisible &&
                (Equals(button.Content, label) || AutomationProperties.GetName(button) == label));
        Button? FindActiveCommunityButton(string label) => PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .FirstOrDefault(section => Equals(section.Header, "Active in these communities"))
            ?.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => AutomationProperties.GetName(button) == label);
        bool TextVisible(string text) => CurrentCommunitySurface().GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.IsEffectivelyVisible && label.Text == text);
        static void PressPageButton(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        async Task VerifyCatalogueOffer()
        {
            var local = new Game
            {
                Title = "An unmatched fixture game",
                CustomArtworkId = Guid.NewGuid().ToString("N"),
                CustomArtworkFileName = "Fixture banner.png",
                CustomLogoId = Guid.NewGuid().ToString("N"),
                CustomLogoFileName = "Fixture logo.png"
            };
            var bannerPath = _store.CustomArtworkPath(local.CustomArtworkId)!;
            var logoPath = _store.CustomArtworkPath(local.CustomLogoId)!;
            var original = FixtureScreenshot();
            var previousLogos = _library.Preferences.UseGameLogos;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(bannerPath)!);
                await File.WriteAllBytesAsync(bannerPath, original);
                await File.WriteAllBytesAsync(logoPath, original);
                _library.Preferences.UseGameLogos = true;
                OpenHub(new CommunityHubLocation(LocalGame: local));
                await WaitFor(() => FindPageButton("Request a game") != null, "The unmatched game's catalogue form did not load.");
                PressPageButton(FindPageButton("Request a game")!);
                await WaitFor(() => PageBody.GetVisualDescendants().OfType<ToggleSwitch>().Count(toggle =>
                    toggle.IsEffectivelyVisible && AutomationProperties.GetName(toggle) is "Offer current game banner" or "Offer current game logo") == 2,
                    "The available artwork offers did not appear.");
                var switches = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                    .Where(toggle => AutomationProperties.GetName(toggle) is "Offer current game banner" or "Offer current game logo")
                    .ToDictionary(toggle => AutomationProperties.GetName(toggle) ?? "");
                var banner = switches["Offer current game banner"];
                var logo = switches["Offer current game logo"];
                Require(banner.IsChecked == false && logo.IsChecked == false, "Catalogue artwork must start opted out.");
                banner.IsChecked = true;
                Require(logo.IsChecked == false, "Opting into the banner also opted into the logo.");
                foreach (var (width, height) in sizes)
                {
                    (Width, Height) = (width, height);
                    await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The catalogue request form did not resize.");
                    FindPageButton("Submit for approval")!.BringIntoView();
                    UpdateLayout();
                    Require(banner.IsEffectivelyVisible && logo.IsEffectivelyVisible, "The artwork options disappeared when resizing.");
                    Capture(Path.Combine(captures, $"community-catalogue-offer-{width}.png"));
                }
                PressPageButton(FindPageButton("Submit for approval")!);
                await WaitFor(() => fixture.CatalogueOffer.HasValue &&
                    TextVisible("Request submitted for approval. Keep the submission reference to check its status."),
                    "The approval request did not complete.");
                var offer = fixture.CatalogueOffer.GetValueOrDefault();
                var image = offer.GetProperty("banner");
                Require(!offer.TryGetProperty("logo", out _) && image.GetProperty("mediaType").GetString() == "image/avif" &&
                    image.GetProperty("data").GetBytesFromBase64().AsSpan(4, 8).SequenceEqual("ftypavif"u8) &&
                    (await File.ReadAllBytesAsync(bannerPath)).SequenceEqual(original) &&
                    (await File.ReadAllBytesAsync(logoPath)).SequenceEqual(original),
                    "Submitting one artwork offer must upload an AVIF derivative and preserve both originals.");
            }
            finally
            {
                _library.Preferences.UseGameLogos = previousLogos;
                File.Delete(bannerPath);
                File.Delete(logoPath);
            }
        }

        Border PanelNamed(string name) => reviewLayout.GetVisualDescendants().OfType<Border>().Single(control => control.Name == name);

        static bool HasAuthorAvatar(Control parent) => parent.GetVisualDescendants().OfType<SocialAvatarView>()
            .Any(avatar => AutomationProperties.GetName(avatar) == "Fixture Player avatar" &&
                avatar.GetVisualDescendants().OfType<Image>().Any(image => image.Source != null));

        async Task SelectComposerMode(string mode, Func<bool> ready)
        {
            var picker = FindPageButton("Post type")!;
            PressPageButton(picker);
            var menu = picker.ContextMenu!;
            await WaitFor(() => menu.IsOpen, "The composer did not open its post-type menu.");
            var item = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, mode));
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await WaitFor(ready, $"The composer did not show the {mode} fields.");
        }
    }

    private static byte[] FixtureScreenshot()
    {
        using var artwork = typeof(Launcher).Assembly.GetManifestResourceStream("LGLauncher.Welcome.jpg");
        using var screenshot = SKBitmap.Decode(artwork);
        using var png = screenshot.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static void VerifyHdrDerivatives(string path)
    {
        var pixels = new CapturePixels(96, 64, true, new byte[96 * 64 * 8]);
        var samples = MemoryMarshal.Cast<byte, Half>(pixels.Bytes.AsSpan());
        for (var i = 0; i < samples.Length; i += 4)
        {
            samples[i] = (Half)1.75f;
            samples[i + 1] = (Half).48f;
            samples[i + 2] = (Half).25f;
            samples[i + 3] = (Half)1;
        }
        WindowsCaptureEncoder.Write(path, pixels);
        var original = File.ReadAllBytes(path);
        var capture = new LocalCapture(path, DateTime.Now);
        var (hdr, preview) = EncodeCapture(capture, 48, 80, toneMap: false, CancellationToken.None);
        var (sdr, _) = EncodeCapture(capture, 48, 80, toneMap: true, CancellationToken.None);
        Require(hdr.Width == 48 && hdr.Height == 32 && hdr.MediaType == SocialAccountsClient.JpegXrMediaType &&
            preview is { Length: > 0 }, "The HDR derivative did not resize and preserve the JPEG XR format.");
        Require(sdr.Width == 48 && sdr.Height == 32 && sdr.MediaType == SocialAccountsClient.AvifMediaType &&
            sdr.Bytes.AsSpan(4, 8).SequenceEqual("ftypavif"u8) && File.ReadAllBytes(path).SequenceEqual(original),
            "Tone mapping must produce a resized AVIF while preserving the local HDR original.");
    }

    private sealed class CommunityFixture(uint appId) : HttpMessageHandler
    {
        internal const int ProfileBytes = 65_560;
        internal const string NonSteamTitle = "Fixture catalogue game";
        internal const int RemoteSteamAppId = 1893210;
        internal const string RemoteSteamTitle = "Fixture remote Steam game";
        private CommunityScreenshot? _post;
        internal bool RejectUploadForQuota { get; set; }
        internal byte[]? Uploaded { get; private set; }
        internal CommunityMedia? FullPageMedia { get; set; }
        internal CommunityMedia? FullPageLogo { get; set; }
        internal bool RejectFullPagePublish { get; set; }
        internal List<Guid> FullPageCreateRequests { get; } = [];
        internal int FullPageFeedLoads { get; private set; }
        internal bool CommunityRoutesUnavailable { get; set; }
        internal bool ShowOwnProfile { get; set; }
        internal JsonElement? CatalogueOffer { get; private set; }
        private readonly Guid _gameId = Guid.NewGuid();
        private readonly Guid _nonSteamGameId = Guid.NewGuid();
        private readonly Guid _remoteSteamGameId = Guid.NewGuid();
        private readonly Guid _authorId = Guid.NewGuid();
        private readonly Guid _friendId = Guid.NewGuid();
        private readonly Guid _secondFriendId = Guid.NewGuid();
        internal Guid ProfileRelationshipId { get; } = Guid.NewGuid();
        internal bool ShareSent { get; private set; }
        private readonly Guid _shareId = Guid.NewGuid();
        private readonly Guid _galleryId = Guid.NewGuid();
        private readonly Guid _pollId = Guid.NewGuid();
        private readonly Guid _reviewId = Guid.NewGuid();
        private readonly DateTimeOffset _created = DateTimeOffset.UtcNow;
        private int? _vote;
        private CommunityPost? _createdPost;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri is not { } uri || request.Headers.Authorization?.Parameter != new string('a', 64))
                return new(HttpStatusCode.Unauthorized);

            if (request.Method == HttpMethod.Get && uri.AbsolutePath == "/v1/me/storage")
            {
                return new(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new
                    {
                        usedBytes = RejectUploadForQuota ? 1_000_000_000 : ProfileBytes + (_post?.SizeBytes ?? 0),
                        limitBytes = 1_000_000_000
                    })
                };
            }
            if (request.Method == HttpMethod.Post && uri.AbsolutePath == "/v1/games/activity")
            {
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new SocialGameActivity([], [])) };
            }
            if (request.Method == HttpMethod.Post && uri.AbsolutePath == "/v1/community/shares" && request.Content is { } share)
            {
                using var body = JsonDocument.Parse(await share.ReadAsStringAsync(cancellationToken));
                var action = body.RootElement.GetProperty("action").GetString();
                if (action == "list")
                {
                    CommunityShareNotice[] events = ShareSent ? [new(_shareId, _gameId, _galleryId, "post", "Fixture Player")] : [];
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { events }) };
                }
                if (action == "send" && body.RootElement.GetProperty("kind").GetString() == "post" &&
                    body.RootElement.GetProperty("relationshipId").GetGuid() == ProfileRelationshipId &&
                    body.RootElement.GetProperty("postId").GetGuid() == _galleryId)
                {
                    ShareSent = true;
                    return new(HttpStatusCode.NoContent);
                }
                return new(HttpStatusCode.BadRequest);
            }
            if (request.Method == HttpMethod.Post && request.Content is { } command && FullPageMedia != null &&
                uri.AbsolutePath is "/v1/community/catalogue" or "/v1/community/posts" or "/v1/community/reviews")
            {
                if (CommunityRoutesUnavailable)
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = JsonContent.Create(new { code = "unknown_route" }) };
                using var body = JsonDocument.Parse(await command.ReadAsStringAsync(cancellationToken));
                return CommunityResponse(uri.AbsolutePath, body.RootElement);
            }

            var path = $"/v1/community/games/{appId}/screenshots";
            if (uri.AbsolutePath == path)
            {
                if (request.Method == HttpMethod.Get)
                {
                    var posts = _post != null ? new[] { _post } : [];
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(new CommunityScreenshotPage(posts, null)) };
                }
                if (request.Method == HttpMethod.Post && request.Content?.Headers.ContentType?.MediaType == "image/avif" &&
                    uri.Query == "?visibility=friends&notifyFriends=true" &&
                    request.Headers.TryGetValues("Idempotency-Key", out var values) && Guid.TryParse(values.Single(), out _))
                {
                    if (RejectUploadForQuota)
                    {
                        return new(HttpStatusCode.Conflict)
                        {
                            Content = JsonContent.Create(new { code = "storage_quota_exceeded" })
                        };
                    }
                    Uploaded = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                    _post = new(Guid.NewGuid(), "screenshot", appId, "Fixture Player", "friends", "image/avif",
                        Uploaded.Length, DateTimeOffset.UtcNow, true);
                    return new(HttpStatusCode.Created) { Content = JsonContent.Create(_post) };
                }
            }
            if (_post is { } post && uri.AbsolutePath == $"{path}/{post.Id}/image" && Uploaded is { } bytes)
            {
                var content = new ByteArrayContent(bytes);
                content.Headers.ContentType = new MediaTypeHeaderValue("image/avif");
                return new(HttpStatusCode.OK) { Content = content };
            }
            if (_post is { } existing && uri.AbsolutePath == $"{path}/{existing.Id}")
            {
                if (request.Method == HttpMethod.Patch)
                {
                    _post = existing with { Visibility = "public" };
                    return new(HttpStatusCode.OK) { Content = JsonContent.Create(_post) };
                }
                if (request.Method == HttpMethod.Delete)
                {
                    _post = null;
                    return new(HttpStatusCode.NoContent);
                }
            }
            return new(HttpStatusCode.NotFound);
        }

        private HttpResponseMessage CommunityResponse(string path, JsonElement body)
        {
            var action = body.GetProperty("action").GetString();
            var nonSteam = body.TryGetProperty("gameId", out var gameId) && gameId.ValueKind == JsonValueKind.String &&
                gameId.GetGuid() == _nonSteamGameId;
            var gallery = new CommunityPost(_galleryId, _gameId, _authorId, "Fixture Player", "gallery", "A gallery of captures",
                "A few favorite places from the game.", "public", _created, true, 2, null, null);
            var poll = new CommunityPost(_pollId, _gameId, _authorId, "Fixture Player", "poll", "Which route?",
                "Where should the next trip go?", "public", _created.AddMinutes(-1), false, 0,
                [new CommunityPollOption("The forest", _vote.HasValue ? 1 : 0), new CommunityPollOption("The coast", 0)], _vote);
            var review = new CommunityReview(_reviewId, _gameId, _authorId, "Fixture Player", false, "public",
                new CommunityReviewRevision(Guid.NewGuid(), _created.AddMinutes(-2), "A review from the fixture",
                    "I enjoyed the game and would recommend it.", "recommended", "Example GPU", "Steam", 3600, null), null, null);

            if (path == "/v1/community/catalogue" && action == "resolve")
                return Json(new CommunityGameResult(nonSteam
                    ? new CommunityGame(_nonSteamGameId, null, NonSteamTitle, "A non-Steam title from the fixture.", null, null,
                        HasBanner: true, HasLogo: true)
                    : new CommunityGame(_gameId, appId, "Fixture Community Game",
                        "Explore the handcrafted world and share your discoveries with the community.", new DateOnly(2025, 8, 6), "Windows")));
            if (path == "/v1/community/catalogue" && action == "artwork" && nonSteam)
                return Json(body.GetProperty("kind").GetString() == "logo" ? FullPageLogo! : FullPageMedia!);
            if (path == "/v1/community/catalogue" && action == "search") return Json(new CommunityGameList([]));
            if (path == "/v1/community/catalogue" && action == "submit")
            {
                CatalogueOffer = body.Clone();
                return Json(new CommunitySubmission(Guid.NewGuid()), HttpStatusCode.Created);
            }
            if (path == "/v1/community/reviews")
            {
                if (action == "own") return Json(new CommunityReviewResult(null));
                if (action == "history") return Json(new CommunityReviewHistory(
                    [new CommunityReviewRevision(Guid.NewGuid(), _created.AddDays(-1), "An earlier fixture review",
                        "Older fixture text", "mixed", "Older GPU", "DRM-free", 900, 1200)]));
                if (action == "list") return Json(nonSteam
                    ? new CommunityReviewList([], new CommunityReviewSummary(0, 0, 0), null)
                    : new CommunityReviewList([review], new CommunityReviewSummary(1, 0, 0), null));
            }
            if (path == "/v1/community/posts")
            {
                switch (action)
                {
                    case "list":
                        FullPageFeedLoads++;
                        return Json(new CommunityPostList(nonSteam ? [] :
                            _createdPost is { } created ? [created, gallery, poll] : [gallery, poll], null));
                    case "media":
                        return Json(FullPageMedia!);
                    case "profile":
                        var throughRelationship = body.TryGetProperty("relationshipId", out var relationship);
                        if (throughRelationship && (relationship.GetGuid() != ProfileRelationshipId || body.TryGetProperty("profileId", out _)))
                            return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity);
                        if (ShowOwnProfile && !throughRelationship && !body.TryGetProperty("profileId", out _))
                        {
                            return Json(new CommunityProfileResult(new CommunityProfile(_authorId, "Local Player", "", null,
                                true, "friends", null, null,
                                [new CommunityPlayedGame(_gameId, "Fixture Community Game", _created, appId, 5400, _reviewId)],
                                [], [])));
                        }
                        if (throughRelationship || body.TryGetProperty("profileId", out var profileId) &&
                            profileId.ValueKind == JsonValueKind.String && profileId.GetGuid() == _friendId)
                        {
                            var pixels = GC.AllocateUninitializedArray<byte>(SocialAccountsClient.AvatarPixelBytes);
                            Array.Fill(pixels, (byte)180);
                            return Json(new CommunityProfileResult(new CommunityProfile(_friendId, "Fixture Friend", "",
                                new CommunityMedia("application/octet-stream", Convert.ToBase64String(pixels)),
                                false, "private", "public", "private", [], [], [],
                                CanViewRecentlyPlayed: false, CanViewActivity: true, CanViewFriends: false, ActiveCommunities: [])));
                        }
                        return Json(new CommunityProfileResult(new CommunityProfile(_authorId, "Fixture Player", "A profile from the fixture.",
                            new CommunityMedia("application/octet-stream", Convert.ToBase64String(
                                Enumerable.Repeat((byte)210, SocialAccountsClient.AvatarPixelBytes).ToArray())),
                            false, "friends", "public", "friends",
                            [
                                new CommunityPlayedGame(_gameId, "Fixture Community Game", _created, appId, 5400, _reviewId),
                                new CommunityPlayedGame(_nonSteamGameId, NonSteamTitle, _created.AddDays(-1)),
                                new CommunityPlayedGame(Guid.NewGuid(), "Third fixture game", _created.AddDays(-2)),
                                new CommunityPlayedGame(Guid.NewGuid(), "Fourth fixture game", _created.AddDays(-3))
                            ],
                            [new CommunityProfileActivity(_gameId, _galleryId, gallery.Title, "post", _created)],
                            [new CommunityProfileFriend(_friendId, "Fixture Friend"),
                                new CommunityProfileFriend(_secondFriendId, "Another Fixture Friend")],
                            CanViewRecentlyPlayed: true, CanViewActivity: true, CanViewFriends: true,
                            ActiveCommunities: [new CommunityProfileCommunity(_gameId, "Fixture Community Game", appId),
                                new CommunityProfileCommunity(_nonSteamGameId, NonSteamTitle),
                                new CommunityProfileCommunity(_remoteSteamGameId, RemoteSteamTitle, RemoteSteamAppId)])));
                    case "vote":
                        _vote = body.GetProperty("option").GetInt32();
                        return Json(new CommunityAcknowledgement());
                    case "create":
                        if (body.GetProperty("options").ValueKind != JsonValueKind.Array ||
                            body.GetProperty("images").ValueKind != JsonValueKind.Array)
                            return new HttpResponseMessage(HttpStatusCode.UnprocessableEntity);
                        var request = body.GetProperty("requestId").GetGuid();
                        FullPageCreateRequests.Add(request);
                        if (RejectFullPagePublish) return new HttpResponseMessage(HttpStatusCode.InternalServerError);
                        var published = new CommunityPost(request, _gameId, _authorId, "Fixture Player", "text",
                            body.GetProperty("title").GetString() ?? "", body.GetProperty("body").GetString() ?? "", "friends",
                            DateTimeOffset.UtcNow, true, 0, null, null);
                        _createdPost = published;
                        return Json(new CommunityPostResult(published, []), HttpStatusCode.Created);
                    case "read":
                        var id = body.GetProperty("postId").GetGuid();
                        if (id == _galleryId)
                            return Json(new CommunityDiscussion(gallery, null,
                                [new CommunityComment(Guid.NewGuid(), _authorId, "Fixture Player", "Thanks for sharing these.", _created)]));
                        if (id == _pollId) return Json(new CommunityDiscussion(poll, null, []));
                        if (id == _reviewId) return Json(new CommunityDiscussion(null, review, []));
                        if (_createdPost?.Id == id) return Json(new CommunityDiscussion(_createdPost, null, []));
                        break;
                }
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);

            static HttpResponseMessage Json<T>(T response, HttpStatusCode status = HttpStatusCode.OK) =>
                new(status) { Content = JsonContent.Create(response) };
        }
    }
}
