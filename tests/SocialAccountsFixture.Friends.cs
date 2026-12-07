#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace LGLauncher;

internal sealed partial class SocialAccountsFixture
{
    private static readonly TimeSpan PresenceLifetime = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan ActivityLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan RequestEventLifetime = TimeSpan.FromDays(7);
    private readonly Dictionary<Guid, Friendship> _friendships = new();
    private readonly Dictionary<(Guid Publisher, Guid Activity), PublishedActivity> _friendActivities = new();

    private sealed record Friendship(Guid Sender, Guid Recipient, DateTimeOffset SentAt, DateTimeOffset? AcceptedAt = null)
    {
        internal bool Includes(Guid account) => Sender == account || Recipient == account;
        internal Guid Other(Guid account) => Sender == account ? Recipient : Sender;
    }

    private sealed record PresencePublication(SocialPresence Presence, DateTimeOffset UpdatedAt, DateTimeOffset VisibleSince);
    private sealed record PublishedActivity(Guid Id, Session Session, string Game, DateTimeOffset StartedAt);

    private HttpResponseMessage HandleFriendPost(HttpRequestMessage request, string path, JsonDocument? document, DateTimeOffset now)
    {
        if (RefreshSession(request, now) is not { } session)
            return InvalidSession();

        return path switch
        {
            "/v1/friends/requests" => SendFriendRequest(session.AccountId, document, now),
            "/v1/friends/accept" => ChangeFriendship(session.AccountId, document, now, accept: true),
            "/v1/friends/remove" => ChangeFriendship(session.AccountId, document, now, accept: false),
            _ => SyncFriends(session, document, now)
        };
    }

    private HttpResponseMessage SendFriendRequest(Guid sender, JsonDocument? document, DateTimeOffset now)
    {
        if (ReadFields(document, "friendCode") is not { } fields ||
            SocialAccountsClient.NormalizeFriendCode(fields.GetValueOrDefault("friendCode")) is not { } code)
        {
            return Error(HttpStatusCode.UnprocessableEntity, "invalid_friend_code");
        }

        var recipient = _accounts.FirstOrDefault(account => account.Value.FriendCode == code).Key;
        if (recipient == Guid.Empty || sender == recipient)
            return Error(HttpStatusCode.NotFound, "friend_not_found");
        if (_friendships.Values.Any(friendship => friendship.Includes(sender) && friendship.Includes(recipient)))
            return NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
        if (PendingFriends(sender) >= 32 || PendingFriends(recipient) >= 32)
            return Error(HttpStatusCode.Conflict, "friend_limit");

        _friendships.Add(Guid.NewGuid(), new Friendship(sender, recipient, now));
        return NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private HttpResponseMessage ChangeFriendship(Guid account, JsonDocument? document, DateTimeOffset now, bool accept)
    {
        if (ReadFields(document, "id") is not { } fields || !Guid.TryParseExact(fields.GetValueOrDefault("id"), "D", out var id))
            return Error(HttpStatusCode.UnprocessableEntity, "invalid_friend_id");

        if (!_friendships.TryGetValue(id, out var friendship) || !friendship.Includes(account))
        {
            return accept ? Error(HttpStatusCode.NotFound, "friend_not_found") :
                NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
        if (!accept)
        {
            _friendships.Remove(id);
            return NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
        }
        if (friendship.Recipient != account)
            return Error(HttpStatusCode.NotFound, "friend_not_found");
        if (friendship.AcceptedAt is not null)
            return NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
        if (AcceptedFriends(friendship.Sender) >= 64 || AcceptedFriends(friendship.Recipient) >= 64)
            return Error(HttpStatusCode.Conflict, "friend_limit");

        _friendships[id] = friendship with { AcceptedAt = now };
        return NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private int PendingFriends(Guid account) =>
        _friendships.Values.Count(friendship => friendship.Includes(account) && friendship.AcceptedAt is null);

    private int AcceptedFriends(Guid account) =>
        _friendships.Values.Count(friendship => friendship.Includes(account) && friendship.AcceptedAt is not null);

    private HttpResponseMessage SyncFriends(Session session, JsonDocument? document, DateTimeOffset now)
    {
        if (ReadFields(document, "status", "game", "activityId") is not { } fields ||
            fields.GetValueOrDefault("status") is not { } status)
        {
            return Error(HttpStatusCode.UnprocessableEntity, "invalid_presence");
        }
        var game = fields.GetValueOrDefault("game");
        var activity = fields.GetValueOrDefault("activityId");
        var presence = status switch
        {
            "online" or "away" or "offline" when fields.Count == 1 => new SocialPresence(status),
            "playing" when game is not null && game.Length != 0 && game == SocialAccountsClient.NormalizePresenceGame(game) &&
                Guid.TryParseExact(activity, "D", out var id) && id != Guid.Empty => new SocialPresence(status, game, id),
            _ => null
        };
        if (presence == null)
            return Error(HttpStatusCode.UnprocessableEntity, "invalid_presence");

        PublishPresence(session, presence, now);
        return Json(HttpStatusCode.OK, FriendsSnapshot(session.AccountId, now));
    }

    private void PublishPresence(Session session, SocialPresence presence, DateTimeOffset now)
    {
        if (presence.Status == "offline")
        {
            session.Presence = null;
            return;
        }

        session.Presence = new PresencePublication(presence, now, session.Presence?.VisibleSince ?? now);
        if (presence.ActivityId is { } activity && presence.Game is { } game)
        {
            _friendActivities.TryAdd((session.AccountId, activity), new PublishedActivity(Guid.NewGuid(), session, game, now));
        }
    }

    private SocialFriendsSnapshot FriendsSnapshot(Guid account, DateTimeOffset now)
    {
        var friends = new List<SocialFriend>();
        var incoming = new List<SocialFriendRequest>();
        var outgoing = new List<SocialFriendRequest>();
        var events = new List<(PublishedActivity Activity, SocialFriend Friend)>();
        var requestEvents = new List<(DateTimeOffset Time, SocialFriendRequestEvent Event)>();
        var active = _sessions.Values.Where(session => !session.IsExpired(now) &&
            session.Presence is { } presence && now - presence.UpdatedAt < PresenceLifetime).ToArray();
        foreach (var (id, relationship) in _friendships)
        {
            if (!relationship.Includes(account))
                continue;
            var other = relationship.Other(account);
            var profile = _accounts[other];
            var hasAvatar = profile.Avatar != null;
            var revision = hasAvatar ? Guid.ParseExact(profile.Revision.Tag.Trim('"'), "N") : (Guid?)null;
            if (relationship.AcceptedAt is not { } acceptedAt)
            {
                (relationship.Sender == account ? outgoing : incoming)
                    .Add(new SocialFriendRequest(id, profile.Username, profile.FriendCode, hasAvatar, revision));
                if (relationship.Recipient == account && now - relationship.SentAt < RequestEventLifetime)
                    requestEvents.Add((relationship.SentAt, new(id, "incoming", profile.Username)));
                continue;
            }

            if (relationship.Sender == account && now - acceptedAt < RequestEventLifetime)
                requestEvents.Add((acceptedAt, new(id, "accepted", profile.Username)));
            var sessions = active.Where(session => session.AccountId == other);
            var presence = sessions.OrderByDescending(session => session.Presence!.UpdatedAt)
                .FirstOrDefault()?.Presence?.Presence;
            var friend = new SocialFriend(id, profile.Username, profile.FriendCode, presence?.Status ?? "offline",
                presence?.Game, hasAvatar, revision);
            friends.Add(friend);
            foreach (var activity in _friendActivities.Values.Where(activity => sessions.Contains(activity.Session) &&
                activity.StartedAt >= acceptedAt && now - activity.StartedAt < ActivityLifetime &&
                activity.StartedAt >= activity.Session.Presence!.VisibleSince))
            {
                events.Add((activity, friend));
            }
        }

        return new SocialFriendsSnapshot(friends.ToArray(), incoming.ToArray(), outgoing.ToArray(),
            events.OrderByDescending(item => item.Activity.StartedAt).Take(64).Reverse().Select(item =>
                new SocialFriendActivity(item.Activity.Id, item.Friend.Id, item.Friend.Username, item.Activity.Game)).ToArray())
        {
            RequestEvents = requestEvents.OrderByDescending(item => item.Time).Select(item => item.Event).ToArray()
        };
    }

    private static Guid? ParseFriendAvatarPath(string path)
    {
        var segments = path.Split('/');
        return segments is ["", "v1", "friends", var id, "avatar"] && Guid.TryParseExact(id, "D", out var relationship)
            ? relationship : null;
    }

    private HttpResponseMessage FriendAvatar(HttpRequestMessage request, Guid id, DateTimeOffset now)
    {
        if (RefreshSession(request, now) is not { } session)
            return InvalidSession();
        if (!_friendships.TryGetValue(id, out var friendship) || !friendship.Includes(session.AccountId))
            return Avatar(null);
        return Avatar(_accounts[friendship.Other(session.AccountId)].Avatar);
    }
}
