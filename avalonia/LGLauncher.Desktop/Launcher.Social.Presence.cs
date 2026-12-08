using System.Net;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly TimeSpan SocialIdleThreshold = TimeSpan.FromMinutes(5);
    private const int QueuedSocialGameLimit = 8;
    private const long QueuedSocialGameLifetimeMilliseconds = 20_000;
    private readonly DispatcherTimer _socialFriendsTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly SemaphoreSlim _socialFriendsGate = new(1);
    private readonly List<(string GameId, string Title, Guid ActivityId)> _socialPlayedGames = [];
    private readonly Queue<(SocialPresence Presence, long Started)> _socialGameStarts = new();
    private long _socialLastInput = Environment.TickCount64;
    private CancellationTokenSource? _socialFriendsLifetime;
    private SocialFriendsSnapshot? _socialFriends;
    private HashSet<Guid>? _socialActivityBaseline;
    private string? _socialNotificationRecipient;
    private DateTimeOffset _socialRetryAt;
    private bool _socialRefreshRequested;
    private bool _socialRefreshRunning;

    private event Action? SocialFriendsChanged;

    private bool ShareSocialActivity => !_library.Preferences.DisableSocialActivitySharing;

    private string? SocialNotificationRecipient =>
        SocialEnabled && _socialSession is { ExpiresAt: var expires } && expires > DateTimeOffset.UtcNow
            ? _socialNotificationRecipient : null;

    private void InitializeSocialPresence()
    {
        _socialFriendsTimer.Tick += (_, _) => QueueSocialFriendsRefresh();
        void RecordInput() => _socialLastInput = Environment.TickCount64;
        AddHandler(PointerPressedEvent, (_, _) => RecordInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => RecordInput(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Activated += (_, _) => RecordInput();
    }

    private bool SetShareSocialActivity(bool enabled) =>
        enabled == ShareSocialActivity ||
        SavePreference(!ShareSocialActivity, !enabled, disabled => _library.Preferences.DisableSocialActivitySharing = disabled,
            () =>
            {
                if (!ShareSocialActivity) _socialGameStarts.Clear();
                ChangeSocialGameSharing(ShareSocialActivity);
                QueueSocialFriendsRefresh();
            });

    private void OnSocialSessionChanged()
    {
        _socialFriendsTimer.Stop();
        _socialFriendsLifetime?.Cancel();
        _socialFriendsLifetime?.Dispose();
        _socialFriendsLifetime = null;
        _socialRefreshRequested = false;
        _socialRetryAt = default;
        _socialActivityBaseline = null;
        _socialFriends = null;
        _socialGameStarts.Clear();
        ResetCommunityActivity();
        SetSocialNotificationRecipient(null);
        ResetSocialGameSharing();
        SocialFriendsChanged?.Invoke();

        if (_closed || !SocialEnabled || _socialSession == null)
        {
            if (!_closed && IsCommunityPage) Navigate(Page.Home);
            return;
        }
        _socialFriendsLifetime = new CancellationTokenSource();
        if (_verification) return;
        _socialFriendsTimer.Start();
        QueueSocialFriendsRefresh();
    }

    private void SocialGameStarted(Game game)
    {
        RecordSocialGameActivity(game, game.LastPlayedUtc == null && game.PlaySeconds == 0 ? "first_played" : "played");
        if (HasCommunitySession && _communityPlayedAudience != "private")
        {
            if (_communityRecentPending.Count >= 12) _communityRecentPending.Remove(_communityRecentPending.First());
            _communityRecentPending.Add(game.Id);
        }
        var normalized = SocialAccountsClient.NormalizePresenceGame(game.Title ?? "");
        var title = normalized.Length == 0 ? "Game" : normalized;
        var activityId = Guid.NewGuid();
        _socialPlayedGames.Add((game.Id, title, activityId));
        if (_socialSession != null && ShareSocialActivity)
        {
            if (_socialGameStarts.Count == QueuedSocialGameLimit) _socialGameStarts.Dequeue();
            _socialGameStarts.Enqueue((new("playing", title, activityId), Environment.TickCount64));
        }
        QueueSocialFriendsRefresh();
    }

    private void SocialGameEnded(string gameId)
    {
        var index = _socialPlayedGames.FindIndex(game => game.GameId == gameId);
        if (index < 0) return;
        _socialPlayedGames.RemoveAt(index);
        QueueSocialFriendsRefresh();
    }

    private SocialPresence CurrentSocialPresence()
    {
        if (!ShareSocialActivity) return new("offline");
        if (_socialPlayedGames.Count != 0)
        {
            var game = _socialPlayedGames[^1];
            return new("playing", game.Title, game.ActivityId);
        }
        var idle = WindowsDesktop.InputIdleTime() ?? TimeSpan.FromMilliseconds(Environment.TickCount64 - _socialLastInput);
        return new(idle >= SocialIdleThreshold ? "away" : "online");
    }

    private SocialPresence? PeekSocialGameStart()
    {
        while (_socialGameStarts.TryPeek(out var next))
        {
            if (Environment.TickCount64 - next.Started < QueuedSocialGameLifetimeMilliseconds) return next.Presence;
            _socialGameStarts.Dequeue();
        }
        return null;
    }

    private void QueueSocialFriendsRefresh()
    {
        if (_verification || _closed || !SocialEnabled || _socialSession == null) return;
        _socialRefreshRequested = true;
        if (!_socialRefreshRunning) _ = DrainSocialRefreshes();
    }

    private async Task DrainSocialRefreshes()
    {
        _socialRefreshRunning = true;
        try
        {
            while (_socialRefreshRequested && !_closed)
            {
                _socialRefreshRequested = false;
                try { await RefreshSocialFriends(CancellationToken.None); }
                catch (Exception error) when (error is SocialAccountException or HttpRequestException or IOException or
                    InvalidDataException or OperationCanceledException)
                {
                    // Leave the last snapshot in place during temporary service failures.
                }
            }
        }
        finally { _socialRefreshRunning = false; }
    }

    private async Task RefreshSocialFriends(CancellationToken token)
    {
        if (_closed || !SocialEnabled || _socialSession is not { } session || _socialAccounts is not { } client ||
            _socialFriendsLifetime is not { } lifetime) return;
        var sessionToken = lifetime.Token;
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token, sessionToken);
        await _socialFriendsGate.WaitAsync(waiting.Token);
        try
        {
            if (session.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new SocialAccountException(HttpStatusCode.Unauthorized, retryAfter: null);
            var retryAfter = _socialRetryAt - DateTimeOffset.UtcNow;
            if (retryAfter > TimeSpan.Zero) throw new SocialAccountException(HttpStatusCode.TooManyRequests, retryAfter);

            // Publish short launches before the current state, without reordering pulses if a dialog closes.
            var start = PeekSocialGameStart();
            var snapshot = await client.SyncFriends(session, start ?? CurrentSocialPresence(), sessionToken);
            if (sessionToken.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
            if (start != null)
            {
                if (_socialGameStarts.TryPeek(out var queued) && queued.Presence.ActivityId == start.ActivityId)
                    _socialGameStarts.Dequeue();
                if (_socialGameStarts.Count != 0 || start != CurrentSocialPresence())
                    QueueSocialFriendsRefresh();
            }
            if (_socialNotificationRecipient == null)
            {
                var profile = _socialProfile ?? await client.GetProfile(session, sessionToken);
                if (sessionToken.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
                if (_socialProfile == null)
                {
                    SetSocialProfile(profile, null);
                    if (profile.HasAvatar) _ = LoadSocialWidgetAvatar(client, session, profile, sessionToken);
                }
                // Keep notifications scoped to the same account when its public friend code changes.
                SetSocialNotificationRecipient(LauncherNotifications.Key(LauncherNotificationKind.FriendGameStarted,
                    profile.NotificationIdentity ?? profile.FriendCode));
            }
            _socialFriends = snapshot;
            RecordFriendActivity(snapshot.Events);
            // Requests received while signed out can still be relevant on the first sync.
            if (snapshot.RequestEvents.Length != 0 && SocialNotificationRecipient is { } recipient)
            {
                RecordNotifications(snapshot.RequestEvents.Select(request => LauncherNotifications.FriendRequest(recipient, request)));
            }
            PollCommunityScreenshotNotices(client, session, sessionToken);
            SocialFriendsChanged?.Invoke();
            await PublishSocialGameActivity(session, client, sessionToken);
            await PublishCommunityActivity(client, session, sessionToken);
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.Unauthorized && ReferenceEquals(_socialSession, session))
        {
            SetSocialSession(null);
            Status("Your session has ended. Sign in again from the titlebar.");
            throw;
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.TooManyRequests && ReferenceEquals(_socialSession, session))
        {
            if (_socialRetryAt <= DateTimeOffset.UtcNow)
            {
                var delay = error.RetryAfter is { } returned && returned > TimeSpan.Zero ? returned : _socialFriendsTimer.Interval;
                _socialRetryAt = DateTimeOffset.UtcNow.Add(TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds, 86_400)));
            }
            throw;
        }
        finally { _socialFriendsGate.Release(); }
    }

    private async Task LoadSocialWidgetAvatar(SocialAccountsClient client, SocialSession session, SocialProfile profile,
        CancellationToken token)
    {
        try
        {
            var pixels = await client.GetAvatar(session, token);
            if (!token.IsCancellationRequested && ReferenceEquals(_socialSession, session) && ReferenceEquals(_socialProfile, profile))
                SetSocialProfile(profile, pixels);
        }
        catch (Exception error) when (IsFriendsError(error)) { }
    }

    private void SetSocialNotificationRecipient(string? recipient)
    {
        if (_socialNotificationRecipient == recipient) return;
        _socialNotificationRecipient = recipient;
        if (_closed) return;
        _windowsNotifications?.RefreshVisibility();
        RefreshNotifications();
    }

    private void RecordFriendActivity(SocialFriendActivity[] events)
    {
        if (_socialActivityBaseline == null)
        {
            _socialActivityBaseline = events.Select(activity => activity.Id).ToHashSet();
            return;
        }
        if (SocialNotificationRecipient is not { } recipient) return;
        RecordNotifications(events.Where(activity => !_socialActivityBaseline.Contains(activity.Id)).Select(activity =>
            new LauncherNotification(LauncherNotificationKind.FriendGameStarted,
                LauncherNotifications.Key(LauncherNotificationKind.FriendGameStarted, recipient, activity.Id.ToString("N")),
                (String.IsNullOrWhiteSpace(activity.Username) ? "A friend" : activity.Username) + " started playing",
                activity.Game, SocialRecipient: recipient)));
    }
}
