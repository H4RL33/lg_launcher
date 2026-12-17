using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task VerifySocialGameDetails(string captures, (int Width, int Height)[] sizes)
    {
        var game = _library.Games.First(entry => entry.SteamId > 0);
        var unmatched = _library.Games.First(entry => entry.SteamId == 0);
        var originalClient = _socialAccounts;
        var originalOutbox = _library.SocialGameOutbox;
        var originallyDisabled = _library.Preferences.DisableSocialActivitySharing;
        var originalAccent = game.CustomAccentColour;
        var originalArtworkAccentPreference = _library.Preferences.DisableArtworkAccent;
        var session = new SocialSession { AccessToken = new string('a', 64), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        using var fixture = new GameActivityFixture(game.SteamId);
        using var client = new SocialAccountsClient(new Uri("https://social.fixture/"), fixture);
        _socialAccounts = client;
        _library.SocialGameOutbox = null;
        try
        {
            SetSocialSession(session);
            SetSocialProfile(new SocialProfile("Local Player", "", "794835217", new EntityTagHeaderValue("\"fixture\"")), null);
            Status("");
            SelectGame(game);
            await WaitFor(() => _gameActivitySnapshot?.Players.Length == 3 && _gameActivityAvatars.Count == 2 &&
                _artwork.Picture != null && CommunityHubButton.IsEffectivelyVisible,
                "Game Details did not show the matching friends, avatars, and Community hub.");
            Require(_gameActivitySnapshot!.Activities.Length == 3 &&
                GameSocialFeed.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text == "Alex played for the first time"), "The matching per-game feed did not render its milestones.");

            _library.Preferences.DisableArtworkAccent = true;
            ApplyArtworkAccent();
            Require(!GameAccentShade.IsVisible && GameSocialRegion.Background == null,
                "The social backdrop tinted while artwork accents were disabled.");
            game.CustomAccentColour = "#CF703A";
            ApplyArtworkAccent();
            Require(GameAccentShade.IsVisible && GameAccentShade.Background is LinearGradientBrush heroShade &&
                GameSocialRegion.Background is LinearGradientBrush socialShade &&
                heroShade.GradientStops[^1].Color == socialShade.GradientStops[0].Color,
                "The game override did not produce a continuous social backdrop gradient.");

            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "Game Details did not resize.");
                ResetGameDetailsScroll();
                UpdateLayout();
                Require(GameDetailsScroll.Extent.Height > GameDetailsScroll.Viewport.Height &&
                    GameTitle.IsEffectivelyVisible && CommunityHubButton.IsEffectivelyVisible,
                    "The game artwork and controls did not precede scrollable Social activity.");
                Capture(Path.Combine(captures, $"game-details-social-top-{width}.png"));
                GameDetailsScroll.Offset = new Vector(0, GameDetailsScroll.Extent.Height);
                UpdateLayout();
                Require(GameDetailsScroll.Offset.Y > 0 && GameSocialFeed.Bounds.Width > 0 && GameSocialPlayers.Bounds.Width > 0 &&
                    (Grid.GetRow(GameSocialFeed) != 0) == (GameSocialColumns.Bounds.Width < 650),
                    "Game Details did not arrange its Social panels at the current width.");
                Capture(Path.Combine(captures, $"game-details-social-feed-{width}.png"));
            }

            var originalTransform = InterfaceRoot.LayoutTransform;
            try
            {
                InterfaceRoot.LayoutTransform = new ScaleTransform(1.25, 1.25);
                ResetGameDetailsScroll();
                UpdateLayout();
                Require(GameSocialRegion.Bounds.Top <= GameDetailsHero.Bounds.Bottom - 1,
                    "The tinted backdrop lost its overlap at fractional scale.");
                Capture(Path.Combine(captures, "game-details-social-scaled.png"));
            }
            finally { InterfaceRoot.LayoutTransform = originalTransform; }

            RecordSocialGameActivity(game, "added");
            RecordSocialGameActivity(game, "played");
            RecordSocialGameActivity(game, "first_played");
            Require(_library.SocialGameOutbox?.Count == 2 && Save() &&
                _store.Load().SocialGameOutbox?.Count == 2, "Signed-in milestones were not deduplicated in saved fixture data.");
            fixture.FailNextWrite = true;
            await PublishSocialGameActivity(session, client, CancellationToken.None);
            Require(_library.SocialGameOutbox?.Count == 2 && fixture.LastWrite == null,
                "A failed publication discarded unsent game milestones.");
            await PublishSocialGameActivity(session, client, CancellationToken.None);
            Require(_library.SocialGameOutbox == null &&
                fixture.LastWrite?.GetProperty("events").GetArrayLength() == 2,
                "Publication did not retry and acknowledge the failed milestone batch.");

            RecordSocialGameActivity(unmatched, "added");
            await PublishSocialGameActivity(session, client, CancellationToken.None);
            Require(_library.SocialGameOutbox?.Count == 1, "An unmatched addition did not wait for a Steam match.");
            var previousSteamId = unmatched.SteamId;
            try
            {
                unmatched.SteamId = game.SteamId + 1;
                await PublishSocialGameActivity(session, client, CancellationToken.None);
                Require(_library.SocialGameOutbox == null &&
                    fixture.LastWrite?.GetProperty("events")[0][0].GetInt32() == unmatched.SteamId,
                    "The pending milestone did not use the resolved Steam App ID.");
            }
            finally
            {
                unmatched.SteamId = previousSteamId;
            }

            RecordSocialGameActivity(game, "played");
            Require(SetShareSocialActivity(false) && _library.SocialGameOutbox == null,
                "Turning off sharing left locally queued game activity.");
            RecordSocialGameActivity(game, "added");
            await PublishSocialGameActivity(session, client, CancellationToken.None);
            Require(_library.SocialGameOutbox == null && fixture.LastWrite?.GetProperty("sharing").GetBoolean() == false,
                "Turning off sharing did not publish the opt-out without milestones.");
            Require(SetShareSocialActivity(true), "The fixture could not restore the sharing preference.");
            await PublishSocialGameActivity(session, client, CancellationToken.None);

            SelectGame(unmatched);
            UpdateLayout();
            Require(!GameSocialColumns.IsVisible && CommunityHubButton.IsVisible &&
                MyCapturesButton.IsVisible == OperatingSystem.IsWindows(),
                "An unmatched game exposed Steam friend activity or lost the catalogue and capture actions.");
            Capture(Path.Combine(captures, "game-details-social-unmatched.png"));
            fixture.ShowActivity = false;
            SelectGame(game);
            await WaitFor(() => _gameActivitySnapshot is { Players.Length: 0, Activities.Length: 0 } &&
                _artwork.Picture != null, "The matched game did not load its artwork and empty friend snapshot.");
            GameDetailsScroll.Offset = new Vector(0, GameDetailsScroll.Extent.Height);
            UpdateLayout();
            Require(GameSocialPlayers.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Text == "No friends have shared a play yet."),
                "The empty friend grid did not explain its state.");
            Capture(Path.Combine(captures, "game-details-social-empty.png"));
            SetSocialSession(null);
            UpdateLayout();
            Require(!GameSocialColumns.IsVisible && !CommunityHubButton.IsVisible && _gameActivityAvatars.Count == 0 &&
                MyCapturesButton.IsVisible == OperatingSystem.IsWindows(),
                "Ending the account session left friends’ private activity in the view.");
            Capture(Path.Combine(captures, "game-details-social-signed-out.png"));
        }
        finally
        {
            SetSocialSession(null);
            _socialAccounts = originalClient;
            _library.SocialGameOutbox = originalOutbox;
            _library.Preferences.DisableSocialActivitySharing = originallyDisabled;
            _library.Preferences.DisableArtworkAccent = originalArtworkAccentPreference;
            game.CustomAccentColour = originalAccent;
            Save();
            Navigate(Page.SocialSettings);
        }
    }

    private sealed class GameActivityFixture(int appId) : HttpMessageHandler
    {
        private readonly Guid _alex = Guid.NewGuid();
        private readonly Guid _sam = Guid.NewGuid();
        private readonly Guid _jules = Guid.NewGuid();
        private readonly Guid _revision = Guid.NewGuid();
        internal bool FailNextWrite { get; set; }
        internal bool ShowActivity { get; set; } = true;
        internal JsonElement? LastWrite { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri?.AbsolutePath;
            if (path?.EndsWith("/avatar", StringComparison.Ordinal) == true)
            {
                var teal = path.Contains(_alex.ToString("D"), StringComparison.Ordinal);
                var side = SocialAccountsClient.AvatarSideLength;
                var pixels = new byte[SocialAccountsClient.AvatarPixelBytes];
                for (var pixel = 0; pixel < pixels.Length; pixel += 4)
                {
                    var x = pixel / 4 % side - side / 2;
                    var y = pixel / 4 / side - side / 2;
                    var headY = y + 19;
                    var shouldersY = y - 49;
                    var silhouette = x * x + headY * headY < 440 ||
                        x * x + shouldersY * shouldersY < 1600;
                    pixels[pixel] = silhouette ? (byte)220 : teal ? (byte)41 : (byte)120;
                    pixels[pixel + 1] = silhouette ? (byte)208 : teal ? (byte)106 : (byte)76;
                    pixels[pixel + 2] = silhouette ? (byte)229 : teal ? (byte)113 : (byte)119;
                    pixels[pixel + 3] = byte.MaxValue;
                }
                var content = new ByteArrayContent(pixels);
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }
            if (path != "/v1/games/activity" || request.Content == null || request.Headers.Authorization?.Scheme != "Bearer")
                return new HttpResponseMessage(HttpStatusCode.NotFound);

            var body = await request.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token);
            if (body.TryGetProperty("steamAppId", out var id))
            {
                var today = DateTimeOffset.UtcNow;
                var result = ShowActivity && id.GetInt32() == appId
                    ? new SocialGameActivity(
                        [new(_alex, "Alex", true, _revision), new(_jules, "Jules", false, null), new(_sam, "Sam", true, _revision)],
                        [new(_alex, "Alex", "first_played", today), new(_sam, "Sam", "added", today.AddDays(-1)),
                            new(_jules, "Jules", "played", today.AddDays(-2))])
                    : new SocialGameActivity([], []);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(result) };
            }

            if (FailNextWrite)
            {
                FailNextWrite = false;
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }
            LastWrite = body.Clone();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }
}
