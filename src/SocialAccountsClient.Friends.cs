#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed record SocialPresence(string Status, string? Game = null, Guid? ActivityId = null);
internal sealed record SocialFriend(Guid Id, string Username, string FriendCode, string Status,
    string? Game, bool HasAvatar, Guid? AvatarRevision);
internal sealed record SocialFriendRequest(Guid Id, string Username, string FriendCode,
    bool HasAvatar = false, Guid? AvatarRevision = null);
internal sealed record SocialFriendActivity(Guid Id, Guid FriendId, string Username, string Game);
internal sealed record SocialFriendRequestEvent(Guid Id, string Kind, string Username);
internal sealed record SocialFriendsSnapshot(SocialFriend[] Friends, SocialFriendRequest[] Incoming,
    SocialFriendRequest[] Outgoing, SocialFriendActivity[] Events)
{
    public SocialFriendRequestEvent[] RequestEvents { get; init; } = [];
}

internal sealed partial class SocialAccountsClient
{
    private const int MaxFriends = 64;
    private const int MaxPendingFriends = 32;
    private const int MaxFriendEvents = 64;
    private const int MaxGameTitleBytes = 256;
    private const int MaxFriendsResponseBytes = 160 * 1024;

    internal static string? NormalizeFriendCode(string? value)
    {
        var code = value?.Trim();
        if (code is { Length: 9 } && code.All(char.IsAsciiDigit))
        {
            return code;
        }

        if (code is not { Length: 18 or 34 } || code[1] != '-')
        {
            return null;
        }

        var digits = code[2..];
        if (!digits.All(Uri.IsHexDigit))
        {
            return null;
        }

        return (code.Length, code[0]) switch
        {
            (34, 'L' or 'l') => "L-" + digits.ToLowerInvariant(),
            (18, 'F' or 'f') => "F-" + digits.ToUpperInvariant(),
            _ => null
        };
    }

    internal static string NormalizePresenceGame(string title)
    {
        var cleaned = new StringBuilder();
        foreach (var rune in title.EnumerateRunes())
        {
            cleaned.Append(Rune.IsControl(rune) || rune.Value is 0x2028 or 0x2029 ? " " : rune.ToString());
            if (cleaned.Length >= MaxGameTitleBytes * 2)
            {
                break;
            }
        }

        var normalized = cleaned.ToString().Normalize().Trim();
        var bytes = 0;
        var characters = 0;
        foreach (var rune in normalized.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > MaxGameTitleBytes)
            {
                break;
            }
            characters += rune.Utf16SequenceLength;
        }
        return normalized[..characters].TrimEnd();
    }

    internal Task SendFriendRequest(SocialSession session, string friendCode, CancellationToken token)
    {
        var canonicalCode = NormalizeFriendCode(friendCode) ??
            throw new ArgumentException("Enter a valid friend code.", nameof(friendCode));
        return PostFriendMutation("v1/friends/requests", session, new { friendCode = canonicalCode }, token);
    }

    internal Task AcceptFriendRequest(SocialSession session, Guid id, CancellationToken token) =>
        PostFriendMutation("v1/friends/accept", session, new { id = RequireFriendId(id) }, token);

    internal Task RemoveFriend(SocialSession session, Guid id, CancellationToken token) =>
        PostFriendMutation("v1/friends/remove", session, new { id = RequireFriendId(id) }, token);

    internal Task<byte[]?> GetFriendAvatar(SocialSession session, Guid id, CancellationToken token) =>
        ReadAvatar($"v1/friends/{RequireFriendId(id):D}/avatar", session, token);

    internal async Task<SocialFriendsSnapshot> SyncFriends(SocialSession session, SocialPresence presence, CancellationToken token)
    {
        var status = presence.Status;
        object body = status switch
        {
            "online" or "away" or "offline" => new { status },
            "playing" when presence.Game is { } game && presence.ActivityId is { } activityId =>
                new { status, game = NormalizePresenceGame(game), activityId = RequireFriendId(activityId) },
            _ => throw new ArgumentException("Enter a valid presence state.", nameof(presence))
        };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        using var response = await Send(HttpMethod.Post, "v1/friends/sync", HttpStatusCode.OK, deadline.Token,
            session, body, completion: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(MaxFriendsResponseBytes, deadline.Token).ConfigureAwait(false);
        var snapshot = await Read<SocialFriendsSnapshot>(response, deadline.Token).ConfigureAwait(false);
        if (!ValidFriendsSnapshot(snapshot))
        {
            throw new InvalidDataException("The service returned an invalid friends list.");
        }
        return snapshot;
    }

    private async Task PostFriendMutation(string path, SocialSession session, object body, CancellationToken token)
    {
        using var response = await Send(HttpMethod.Post, path, HttpStatusCode.NoContent, token, session, body).ConfigureAwait(false);
    }

    private static Guid RequireFriendId(Guid id) => id != Guid.Empty ? id :
        throw new ArgumentException("A valid identifier is required.", nameof(id));

    private static bool ValidFriendsSnapshot(SocialFriendsSnapshot snapshot) =>
        snapshot.Friends is { Length: <= MaxFriends } && snapshot.Incoming is { } incoming &&
        snapshot.Outgoing is { } outgoing && incoming.Length + outgoing.Length <= MaxPendingFriends &&
        snapshot.Events is { Length: <= MaxFriendEvents } &&
        snapshot.RequestEvents is { Length: <= MaxFriends + MaxPendingFriends } &&
        snapshot.Friends.All(friend => friend is { Username: not null } && friend.Id != Guid.Empty &&
            NormalizeFriendCode(friend.FriendCode) != null && ValidFriendPresence(friend) &&
            ValidFriendAvatar(friend.HasAvatar, friend.AvatarRevision)) &&
        incoming.Concat(outgoing).All(request => request is { Username: not null } && request.Id != Guid.Empty &&
            NormalizeFriendCode(request.FriendCode) != null && ValidFriendAvatar(request.HasAvatar, request.AvatarRevision)) &&
        snapshot.Events.All(activity => activity is { Username: not null, Game.Length: > 0 } &&
            activity.Id != Guid.Empty && activity.FriendId != Guid.Empty) &&
        snapshot.RequestEvents.All(activity => activity is { Username: not null, Kind: "incoming" or "accepted" } &&
            activity.Id != Guid.Empty);

    private static bool ValidFriendAvatar(bool hasAvatar, Guid? revision) =>
        hasAvatar ? revision is { } value && value != Guid.Empty : revision is null;

    private static bool ValidFriendPresence(SocialFriend friend) => friend.Status switch
    {
        "online" or "away" or "offline" => friend.Game is null,
        "playing" => !string.IsNullOrWhiteSpace(friend.Game),
        _ => false
    };
}
