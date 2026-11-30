#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed record SocialGamePlayer(Guid Id, string Username, bool HasAvatar, Guid? AvatarRevision);
internal sealed record SocialGameMilestone(Guid FriendId, string Username, string Kind, DateTimeOffset OccurredAt);
internal sealed record SocialGameActivity(SocialGamePlayer[] Players, SocialGameMilestone[] Activities);
internal sealed record SocialGameEvent(int SteamAppId, string Kind);

internal sealed partial class SocialAccountsClient
{
    private const string GameActivityPath = "v1/games/activity";
    internal const int GameActivityBatchSize = 32;

    internal async Task<SocialGameActivity> GetGameActivity(SocialSession session, int steamAppId, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(steamAppId);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        using var response = await Send(HttpMethod.Post, GameActivityPath, HttpStatusCode.OK, deadline.Token,
            session, new { steamAppId }, completion: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(64 * 1024, deadline.Token).ConfigureAwait(false);
        var snapshot = await Read<SocialGameActivity>(response, deadline.Token).ConfigureAwait(false);
        if (snapshot.Players is not { Length: <= MaxFriends } || snapshot.Activities is not { Length: <= 16 } ||
            snapshot.Players.Any(player => player is not { Username: not null } || player.Id == Guid.Empty ||
                !ValidFriendAvatar(player.HasAvatar, player.AvatarRevision)) ||
            snapshot.Players.DistinctBy(player => player.Id).Count() != snapshot.Players.Length ||
            snapshot.Activities.Any(activity => activity is not { Username: not null } || activity.FriendId == Guid.Empty ||
                activity.OccurredAt == default || !ValidGameActivityKind(activity.Kind)))
        {
            throw new InvalidDataException("The service returned invalid game activity.");
        }
        return snapshot;
    }

    internal async Task SyncGameActivity(SocialSession session, bool? sharing, SocialGameEvent[] events, CancellationToken token)
    {
        if (events.Length > GameActivityBatchSize || events.Any(entry => entry.SteamAppId <= 0 || !ValidGameActivityKind(entry.Kind)) ||
            (events.Length == 0 && sharing == null) || (events.Length != 0 && sharing == false))
        {
            throw new ArgumentException("Enter a valid list of game activity.", nameof(events));
        }

        var body = new Dictionary<string, object>();
        if (sharing is { } enabled) body.Add("sharing", enabled);
        if (events.Length != 0) body.Add("events", events.Select(entry => new object[] { entry.SteamAppId, entry.Kind }).ToArray());
        using var response = await Send(HttpMethod.Post, GameActivityPath, HttpStatusCode.NoContent, token, session, body)
            .ConfigureAwait(false);
    }

    internal static bool ValidGameActivityKind(string? kind) => kind is "added" or "first_played" or "played";
}
