using System.Net;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly TimeSpan SocialGameOutboxLifetime = TimeSpan.FromDays(7);
    private const int SocialGameOutboxLimit = 128;
    private bool? _socialGameSharingPending;
    private DateTimeOffset _socialGamePublishRetryAt;

    private string? SocialGameRecipient =>
        _socialProfile is { } profile
            ? LauncherNotifications.Key(LauncherNotificationKind.FriendGameStarted, profile.NotificationIdentity ?? profile.FriendCode)
            : SocialNotificationRecipient;

    private void ResetSocialGameSharing()
    {
        _socialGameSharingPending = _socialSession != null && !ShareSocialActivity ? false : null;
        _socialGamePublishRetryAt = default;
    }

    private void ChangeSocialGameSharing(bool enabled)
    {
        if (!enabled || _socialGameSharingPending != false)
        {
            _socialGameSharingPending = enabled;
        }
        _socialGamePublishRetryAt = default;
        if (!enabled && _library.SocialGameOutbox != null)
        {
            _library.SocialGameOutbox = null;
            Save();
        }
    }

    private void RecordSocialGameActivity(Game game, string kind)
    {
        if (_closed || !SocialEnabled || !ShareSocialActivity ||
            _socialSession is not { ExpiresAt: var expires } || expires <= DateTimeOffset.UtcNow ||
            SocialGameRecipient is not { } recipient)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var pending = CurrentGameOutbox(now);
        var added = kind == "added";
        if (pending.Any(entry => entry.Recipient == recipient && (entry.Kind == "added") == added &&
            (entry.GameId == game.Id || (game.SteamId > 0 && entry.SteamAppId == game.SteamId))))
        {
            return;
        }

        _library.SocialGameOutbox =
        [
            .. pending.TakeLast(SocialGameOutboxLimit - 1),
            new SocialGameOutboxEntry
            {
                Recipient = recipient, GameId = game.Id, SteamAppId = game.SteamId, Kind = kind, CreatedUtc = now
            }
        ];
    }

    private IEnumerable<SocialGameOutboxEntry> CurrentGameOutbox(DateTime now) =>
        (_library.SocialGameOutbox ?? []).Where(entry => entry is { Recipient.Length: > 0, GameId.Length: > 0 } &&
            entry.CreatedUtc > now - SocialGameOutboxLifetime && entry.CreatedUtc <= now &&
            SocialAccountsClient.ValidGameActivityKind(entry.Kind));

    private async Task PublishSocialGameActivity(SocialSession session, SocialAccountsClient client, CancellationToken token)
    {
        var now = DateTime.UtcNow;
        if (_socialGamePublishRetryAt > now || token.IsCancellationRequested || !ReferenceEquals(_socialSession, session))
        {
            return;
        }

        var sharing = _socialGameSharingPending;
        var recipient = SocialGameRecipient;
        var pending = CurrentGameOutbox(now).ToArray();
        var reported = new List<SocialGameOutboxEntry>();
        var events = new List<SocialGameEvent>();
        if (ShareSocialActivity && sharing != false && recipient != null && pending.Length != 0)
        {
            var games = _library.Games.ToLookup(game => game.Id);
            foreach (var entry in pending.Where(entry => entry.Recipient == recipient))
            {
                var game = games[entry.GameId].FirstOrDefault();
                if (game == null || (entry.SteamAppId > 0 && game.SteamId != entry.SteamAppId))
                {
                    reported.Add(entry);
                    continue;
                }
                if (game.SteamId <= 0 || events.Count == SocialAccountsClient.GameActivityBatchSize)
                {
                    continue;
                }
                events.Add(new(game.SteamId, entry.Kind));
                reported.Add(entry);
            }
        }

        if (sharing != null || events.Count != 0)
        {
            try
            {
                await client.SyncGameActivity(session, sharing, events.ToArray(), token);
            }
            catch (SocialAccountException error) when (error.Status == HttpStatusCode.TooManyRequests)
            {
                _socialGamePublishRetryAt = DateTimeOffset.UtcNow.AddSeconds(
                    Math.Clamp(error.RetryAfter?.TotalSeconds ?? 30, 1, 86_400));
                return;
            }
            catch (Exception error) when (error is SocialAccountException or HttpRequestException or IOException or OperationCanceledException)
            {
                return;
            }
        }
        if (token.IsCancellationRequested || !ReferenceEquals(_socialSession, session) ||
            _socialGameSharingPending != sharing)
        {
            return;
        }
        _socialGameSharingPending = sharing == false && ShareSocialActivity ? true : null;
        if (_socialGameSharingPending == true) QueueSocialFriendsRefresh();

        var previous = _library.SocialGameOutbox;
        if (previous == null) return;
        var remaining = CurrentGameOutbox(DateTime.UtcNow).Except(reported).ToList();
        if (remaining.Count == previous.Count) return;
        _library.SocialGameOutbox = remaining.Count == 0 ? null : remaining;
        if (!Save()) _library.SocialGameOutbox = previous;
    }
}
