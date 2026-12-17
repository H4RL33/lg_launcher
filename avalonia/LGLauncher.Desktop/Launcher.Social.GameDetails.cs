using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private CancellationTokenSource? _gameActivityViewLifetime;
    private SocialSession? _gameActivitySession;
    private SocialGameActivity? _gameActivitySnapshot;
    private string? _gameDetailsViewGameId;
    private int _gameActivityAppId;
    private bool _gameActivityLoading;
    private Color? _gameActivityTint;
    private readonly Dictionary<Guid, (Guid Revision, WriteableBitmap Image)> _gameActivityAvatars = new();
    private readonly Dictionary<Guid, (Guid Revision, SocialAvatarView View)> _gameActivityAvatarTargets = new();

    partial void OpenGameCommunityHub(Game game);
    partial void OpenGameCaptureManager(Game game);

    private void InitializeSocialGameDetails()
    {
        Click(CommunityHubButton, () =>
        {
            if (_page == Page.Game && _game is { } game && HasCommunitySession)
            {
                OpenGameCommunityHub(game);
            }
        });
        MyCapturesButton.IsVisible = OperatingSystem.IsWindows();
        Click(MyCapturesButton, () =>
        {
            if (_page == Page.Game && _game is { } game) OpenGameCaptureManager(game);
        });
        GameDetailsScroll.SizeChanged += (_, _) => UpdateGameDetailsScrollLayout();
        GameSocialColumns.SizeChanged += (_, _) => PositionGameActivityColumns();
        SocialFriendsChanged += () =>
        {
            if (_page != Page.Game || _game is not { } game)
            {
                return;
            }

            RenderSocialGameDetails(game);
            if (_gameActivitySnapshot is { } snapshot)
            {
                ApplyGameActivitySnapshot(snapshot);
            }
            if (_gameActivitySession is { } session && _gameActivityViewLifetime is { } lifetime)
            {
                _ = LoadGameActivity(session, _gameActivityAppId, lifetime);
            }
        };
    }

    private void RenderSocialGameDetails(Game game)
    {
        if (_gameDetailsViewGameId != game.Id)
        {
            _gameDetailsViewGameId = game.Id;
            ResetGameDetailsScroll();
        }

        var session = !_closed && SocialEnabled && _socialSession is { ExpiresAt: var expires } &&
            expires > DateTimeOffset.UtcNow && game.SteamId > 0 ? _socialSession : null;
        CommunityHubButton.IsVisible = HasCommunitySession;
        if (ReferenceEquals(_gameActivitySession, session) && (session == null || _gameActivityAppId == game.SteamId))
        {
            return;
        }

        ReleaseGameActivity();
        if (session != null)
        {
            var lifetime = new CancellationTokenSource();
            _gameActivityViewLifetime = lifetime;
            _gameActivitySession = session;
            _gameActivityAppId = game.SteamId;
            ShowGameActivityPanels("Loading friend activity…");
            _ = LoadGameActivity(session, game.SteamId, lifetime);
        }
        ResetGameDetailsScroll();
        UpdateGameDetailsScrollLayout();
    }

    private void ClearSocialGameDetails()
    {
        if (_gameDetailsViewGameId == null && _gameActivitySession == null) return;
        _gameDetailsViewGameId = null;
        ReleaseGameActivity();
        CommunityHubButton.IsVisible = false;
        ResetGameDetailsScroll();
        UpdateGameDetailsScrollLayout();
    }

    private void ReleaseGameActivity()
    {
        _gameActivityViewLifetime?.Cancel();
        _gameActivityViewLifetime?.Dispose();
        _gameActivityViewLifetime = null;
        _gameActivitySession = null;
        _gameActivitySnapshot = null;
        UpdateGameActivityAccent(null);
        _gameActivityAppId = 0;
        _gameActivityLoading = false;
        GameSocialPlayers.Children.Clear();
        GameSocialFeed.Children.Clear();
        _gameActivityAvatarTargets.Clear();
        foreach (var avatar in _gameActivityAvatars.Values)
        {
            avatar.Image.Dispose();
        }
        _gameActivityAvatars.Clear();
    }

    private void ResetGameDetailsScroll()
    {
        SmoothScroll.Cancel(GameDetailsScroll);
        GameDetailsScroll.Offset = default;
    }

    private void UpdateGameDetailsScrollLayout()
    {
        var showActivity = _gameActivitySession != null && !_editingArtwork;
        GameSocialColumns.IsVisible = showActivity;
        GameSocialRegion.IsVisible = showActivity;
        ApplyArtworkAccent();
        var available = GameDetailsScroll.Bounds.Height;
        var preview = showActivity ? Math.Min(84, available * .14) : 0;
        GameDetailsHero.MinHeight = Math.Max(0, available - preview);
    }

    private void UpdateGameActivityAccent(Color? gameAccent)
    {
        var canvas = ((ISolidColorBrush)this.FindResource("LG.Canvas")!).Color;
        var tint = _page == Page.Game && !_editingArtwork && _gameActivitySnapshot != null && gameAccent is { } colour
            ? ActivityTint(colour, canvas)
            : (Color?)null;
        if (_gameActivityTint == tint) return;
        _gameActivityTint = tint;
        GameAccentShade.IsVisible = tint.HasValue;
        if (tint is not { } shade)
        {
            GameAccentShade.Background = null;
            GameSocialRegion.Background = null;
            return;
        }

        GameAccentShade.Background = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(Colors.Transparent, .30), new(Color.FromArgb(0x56, shade.R, shade.G, shade.B), .68), new(shade, 1) }
        };
        GameSocialRegion.Background = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = { new(shade, 0), new(canvas, 1) }
        };
    }

    private Color ActivityTint(Color accent, Color canvas)
    {
        var light = ArtworkAccent.Mix(accent, Colors.White, .28);
        var muted = ((ISolidColorBrush)this.FindResource("LG.Muted")!).Color;
        var requiredContrast = Math.Min(4.5, ArtworkAccent.Contrast(canvas, muted));
        for (var step = 6; step > 0; step--)
        {
            var tint = ArtworkAccent.Mix(canvas, light, step * .04);
            if (ArtworkAccent.Contrast(tint, muted) >= requiredContrast) return tint;
        }
        return canvas;
    }

    private void PositionGameActivityColumns()
    {
        var stacked = GameSocialColumns.Bounds.Width < 650;
        Grid.SetColumn(GameSocialFeed, stacked ? 0 : 1);
        Grid.SetRow(GameSocialFeed, stacked ? 1 : 0);
        Grid.SetColumnSpan(GameSocialPlayers, stacked ? 2 : 1);
        Grid.SetColumnSpan(GameSocialFeed, stacked ? 2 : 1);
    }

    private bool IsGameActivityCurrent(SocialSession session, int steamAppId, CancellationTokenSource lifetime) =>
        ReferenceEquals(_gameActivityViewLifetime, lifetime) && ReferenceEquals(_socialSession, session) &&
        !_closed && _page == Page.Game && _game?.SteamId == steamAppId;

    private async Task LoadGameActivity(SocialSession session, int steamAppId, CancellationTokenSource lifetime)
    {
        if (_gameActivityLoading || _socialAccounts is not { } client) return;
        _gameActivityLoading = true;
        try
        {
            var snapshot = await client.GetGameActivity(session, steamAppId, lifetime.Token);
            if (!IsGameActivityCurrent(session, steamAppId, lifetime)) return;
            ApplyGameActivitySnapshot(snapshot);
            foreach (var (id, target) in _gameActivityAvatarTargets.ToArray())
            {
                if (!IsGameActivityCurrent(session, steamAppId, lifetime)) return;
                if (_gameActivityAvatars.TryGetValue(id, out var cached) && cached.Revision == target.Revision) continue;
                try
                {
                    var pixels = await client.GetFriendAvatar(session, id, lifetime.Token);
                    if (!IsGameActivityCurrent(session, steamAppId, lifetime)) return;
                    if (pixels == null || !_gameActivityAvatarTargets.TryGetValue(id, out var current) ||
                        current.Revision != target.Revision)
                    {
                        continue;
                    }
                    var image = SocialAvatarImage.Render(pixels);
                    if (_gameActivityAvatars.Remove(id, out var old)) old.Image.Dispose();
                    _gameActivityAvatars.Add(id, (target.Revision, image));
                    current.View.Show(image);
                }
                catch (SocialAccountException error) when (error.Status == HttpStatusCode.NotFound)
                {
                    // A removed relationship or avatar may disappear between requests.
                }
            }
        }
        catch (Exception error) when (IsFriendsError(error))
        {
            if (IsGameActivityCurrent(session, steamAppId, lifetime) && _gameActivitySnapshot == null)
            {
                ShowGameActivityPanels("Friend activity is unavailable.");
            }
        }
        finally
        {
            if (IsGameActivityCurrent(session, steamAppId, lifetime)) _gameActivityLoading = false;
        }
    }

    private void ApplyGameActivitySnapshot(SocialGameActivity snapshot)
    {
        var knownFriends = _socialFriends?.Friends.Select(friend => friend.Id).ToHashSet();
        var players = snapshot.Players.Where(player => knownFriends == null || knownFriends.Contains(player.Id)).ToArray();
        var activities = snapshot.Activities.Where(activity => knownFriends == null || knownFriends.Contains(activity.FriendId)).ToArray();
        if (_gameActivitySnapshot is { } previous && players.SequenceEqual(previous.Players) &&
            activities.SequenceEqual(previous.Activities))
        {
            return;
        }

        _gameActivitySnapshot = new(players, activities);
        ApplyArtworkAccent();
        GameSocialPlayers.Children.Clear();
        GameSocialFeed.Children.Clear();
        _gameActivityAvatarTargets.Clear();
        foreach (var (id, cached) in _gameActivityAvatars.ToArray())
        {
            if (players.Any(player => player.Id == id && player.AvatarRevision == cached.Revision)) continue;
            _gameActivityAvatars.Remove(id);
            cached.Image.Dispose();
        }

        var roster = new WrapPanel { ItemSpacing = 8, LineSpacing = 10 };
        foreach (var player in players)
        {
            var avatar = new SocialAvatarView(44) { HorizontalAlignment = HorizontalAlignment.Center };
            if (player.HasAvatar && player.AvatarRevision is { } revision)
            {
                _gameActivityAvatarTargets.Add(player.Id, (revision, avatar));
                if (_gameActivityAvatars.TryGetValue(player.Id, out var cached))
                {
                    avatar.Show(cached.Image);
                }
            }
            var name = string.IsNullOrWhiteSpace(player.Username) ? "Friend" : player.Username;
            var label = Label(name);
            label.TextAlignment = TextAlignment.Center;
            label.TextTrimming = TextTrimming.CharacterEllipsis;
            label.MaxLines = 2;
            var tile = new StackPanel { Width = 94, Spacing = 5, Children = { avatar, label } };
            ToolTip.SetTip(tile, name);
            roster.Children.Add(tile);
        }

        var feed = new StackPanel { Spacing = 10 };
        foreach (var activity in activities)
        {
            var verb = activity.Kind switch
            {
                "added" => "added this game to their library",
                "first_played" => "played for the first time",
                _ => "played this game"
            };
            var name = string.IsNullOrWhiteSpace(activity.Username) ? "A friend" : activity.Username;
            feed.Children.Add(new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    Label(name + " " + verb),
                    Label(FormatDate(activity.OccurredAt.UtcDateTime), muted: true)
                }
            });
        }

        Control playersContent = players.Length == 0 ? Label("No friends have shared a play yet.", muted: true) : roster;
        Control feedContent = activities.Length == 0 ? Label("No activity for this game yet.", muted: true) : feed;
        GameSocialPlayers.Children.Add(Section("Friends who play", playersContent));
        GameSocialFeed.Children.Add(Section("Friend activity", feedContent));
        GameSocialFeed.IsVisible = true;
    }

    private void ShowGameActivityPanels(string message)
    {
        GameSocialPlayers.Children.Clear();
        GameSocialFeed.Children.Clear();
        GameSocialPlayers.Children.Add(Section("Friends who play", Label(message, muted: true)));
        GameSocialFeed.IsVisible = false;
    }
}
