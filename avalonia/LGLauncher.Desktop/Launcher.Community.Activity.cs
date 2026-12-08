using System.Net;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly TimeSpan ReviewActiveSyncInterval = TimeSpan.FromMinutes(5);
    private readonly Dictionary<Guid, (long Seconds, DateTimeOffset SyncedAt)> _communityReviewTotals = [];
    private readonly Dictionary<string, GamePlaySegment[]> _communityRecentPending = [];
    private string? _communityPlayedAudience;
    private DateTimeOffset _communityProfileRetryAt;

    private void ResetCommunityActivity()
    {
        _communityReviewTotals.Clear();
        _communityRecentPending.Clear();
        _communityPlayedAudience = null;
        _communityProfileRetryAt = default;
    }

    private void RememberReviewPlaytimeSharing(Game? localGame, Guid gameId, bool enabled)
    {
        var recipient = SocialGameRecipient;
        if (recipient == null || gameId == Guid.Empty) return;
        var game = localGame ?? _library.Games.FirstOrDefault(item => item.CurrentCommunityGameId == gameId);
        if (game == null || !SaveCommunityMatch(game, gameId)) return;
        if (!enabled && game.ReviewPlaytimeSharingAccount != recipient) return;
        var previous = game.ReviewPlaytimeSharingAccount;
        var previouslyUnsaved = _saveFailed;
        game.ReviewPlaytimeSharingAccount = enabled ? recipient : null;
        if (!Save())
        {
            game.ReviewPlaytimeSharingAccount = previous;
            _saveFailed = previouslyUnsaved;
            Status("Could not save review playtime sharing on this device.");
            return;
        }
        _communityReviewTotals.Remove(gameId);
        QueueSocialFriendsRefresh();
    }

    private void QueueReviewPlaytime(Game game)
    {
        if (!TrackPlaytime || game.CurrentCommunityGameId is not { } gameId ||
            game.ReviewPlaytimeSharingAccount is not { } recipient || recipient != SocialGameRecipient) return;
        _communityReviewTotals.Remove(gameId);
        QueueSocialFriendsRefresh();
    }

    private void QueueRecentCommunityPlay(Game game)
    {
        if (!HasCommunitySession || _communityPlayedAudience == "private" ||
            game.RecentPlaySegments?.LastOrDefault() is not { } segment) return;
        if (_communityRecentPending.Count >= 12 && !_communityRecentPending.ContainsKey(game.Id))
            _communityRecentPending.Remove(_communityRecentPending.Keys.First());
        var pending = _communityRecentPending.GetValueOrDefault(game.Id) ?? [];
        _communityRecentPending[game.Id] = pending.Append(segment).TakeLast(GamePlaySegment.MaximumCount).ToArray();
        QueueSocialFriendsRefresh();
    }

    private long CommunityPlaytime(Game game)
    {
        var active = _sessions.CurrentTime().GetValueOrDefault(game.Id);
        const long largestExactServiceValue = 9_007_199_254_740_991;
        return Math.Clamp(game.PlaySeconds, 0, largestExactServiceValue - active) + active;
    }

    private async Task PublishCommunityActivity(SocialAccountsClient client, SocialSession session, CancellationToken token)
    {
        if (!IsCurrent()) return;
        var now = DateTimeOffset.UtcNow;
        try
        {
            if (_communityPlayedAudience == null && _communityRecentPending.Count > 0 && now >= _communityProfileRetryAt)
            {
                _communityProfileRetryAt = now.AddMinutes(10);
                var own = await client.CommunityCommand<CommunityProfileResult>(session, "posts", new { action = "profile", includeBanner = false }, token);
                if (!IsCurrent()) return;
                _communityPlayedAudience = own.Profile.PlayedAudience ?? "private";
            }
            if (_communityPlayedAudience == "private")
                _communityRecentPending.Clear();

            if (_communityPlayedAudience is "friends" or "public")
            {
                foreach (var (id, playSegments) in _communityRecentPending.Take(4).ToArray())
                {
                    var game = _library.Games.Find(item => item.Id == id);
                    if (game != null && await CommunityIdentity(game) is { } gameId)
                    {
                        if (!IsCurrent()) return;
                        await client.CommunityCommand<CommunityAcknowledgement>(session, "posts",
                            new { action = "played", gameId, playSegments }, token);
                    }
                    if (!IsCurrent()) return;
                    if (_communityRecentPending.TryGetValue(id, out var current) && ReferenceEquals(playSegments, current))
                        _communityRecentPending.Remove(id);
                }
            }
        }
        catch (Exception error) when (IsCommunityError(error))
        {
            if (!IsCurrent()) return;
        }

        if (!TrackPlaytime || SocialGameRecipient is not { } recipient) return;
        var published = 0;
        foreach (var game in _library.Games.Where(game => game.ReviewPlaytimeSharingAccount == recipient).ToArray())
        {
            if (!IsCurrent() || published >= 4) break;
            if (game.CurrentCommunityGameId is not { } gameId) continue;
            var seconds = CommunityPlaytime(game);
            if (_communityReviewTotals.TryGetValue(gameId, out var last) &&
                (seconds == last.Seconds || (_sessions.IsRunning(game.Id) && now - last.SyncedAt < ReviewActiveSyncInterval)))
                continue;
            try
            {
                published++;
                await client.CommunityCommand<CommunityAcknowledgement>(session, "reviews", new { action = "sync", gameId, seconds }, token);
                if (!IsCurrent()) return;
                _communityReviewTotals[gameId] = (seconds, now);
            }
            catch (SocialAccountException error) when (error.Status is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                if (!IsCurrent()) return;
                _communityReviewTotals[gameId] = (seconds, now);
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                break;
            }
        }

        bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(session, _socialSession);

        async Task<Guid?> CommunityIdentity(Game game)
        {
            if (game.CurrentCommunityGameId is { } cached) return cached;
            if (game.SteamId <= 0) return null;
            var match = await client.CommunityCommand<CommunityGameResult>(session, "catalogue",
                new { action = "resolve", steamAppId = game.SteamId, title = game.Title }, token);
            return match.Game?.Id;
        }
    }
}
