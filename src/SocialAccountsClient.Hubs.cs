#nullable enable

using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed record CommunityGame(Guid Id, uint? SteamAppId, string Title, string? Description,
    DateOnly? ReleaseDate, string? Platform, string[]? Aliases = null, int? ReleaseYear = null, bool HasBanner = false, bool HasLogo = false);
internal sealed record CommunityGameResult(CommunityGame? Game);
internal sealed record CommunityGameList(CommunityGame[] Games);
internal sealed record CommunitySubmission(Guid SubmissionId);
internal sealed record CommunityPost(Guid Id, Guid GameId, Guid AuthorId, string Username, string Kind,
    string Title, string Body, string Visibility, DateTimeOffset CreatedAt, bool CanManage, int ImageCount,
    CommunityPollOption[]? Options, int? ViewerVote);
internal sealed record CommunityPollOption(string Label, int Votes);
internal sealed record CommunityPostList(CommunityPost[] Posts, string? NextBefore);
internal sealed record CommunityPostResult(CommunityPost Post, CommunityComment[]? Comments);
internal sealed record CommunityComment(Guid Id, Guid AuthorId, string Username, string Body, DateTimeOffset CreatedAt);
internal sealed record CommunityMedia(string MediaType, string Data);
internal sealed record CommunityReview(Guid Id, Guid GameId, Guid AuthorId, string Username, bool CanManage,
    string Visibility, CommunityReviewRevision Revision, long? CurrentPlaySeconds, DateTimeOffset? CurrentPlaytimeUpdatedAt,
    bool ShareCurrentPlaytime = false);
internal sealed record CommunityReviewRevision(Guid Id, DateTimeOffset CreatedAt, string Title, string Body,
    string Verdict, string? Specs, string? Source, long? ReviewPlaySeconds, long? CurrentPlaySeconds);
internal sealed record CommunityReviewList(CommunityReview[] Reviews, CommunityReviewSummary Summary, string? NextBefore);
internal sealed record CommunityReviewSummary(int Recommended, int Mixed, int NotRecommended);
internal sealed record CommunityReviewResult(CommunityReview? Review);
internal sealed record CommunityReviewHistory(CommunityReviewRevision[] Revisions, string? NextBefore = null);
internal sealed record CommunityDiscussion(CommunityPost? Post, CommunityReview? Review, CommunityComment[] Comments);
internal sealed record CommunityAcknowledgement;
internal sealed record CommunityProfileResult(CommunityProfile Profile);
internal sealed record CommunityProfile(Guid Id, string Username, string Bio, CommunityMedia? Avatar,
    bool Own, string? PlayedAudience, string? ActivityAudience, string? FriendsAudience, CommunityPlayedGame[]? RecentlyPlayed,
    CommunityProfileActivity[]? Activity, CommunityProfileFriend[]? Friends, bool? CanViewRecentlyPlayed = null,
    bool? CanViewActivity = null, bool? CanViewFriends = null, CommunityProfileCommunity[]? ActiveCommunities = null);
internal sealed record CommunityProfileCommunity(Guid GameId, string Title, uint? SteamAppId = null);
internal sealed record CommunityPlayedGame(Guid GameId, string Title, DateTimeOffset PlayedAt, uint? SteamAppId = null,
    long? TwoWeekPlaySeconds = null, Guid? ReviewId = null);
internal sealed record CommunityProfileActivity(Guid GameId, Guid PostId, string Title, string Kind, DateTimeOffset CreatedAt,
    string? ActivityKind = null);
internal sealed record CommunityProfileFriend(Guid Id, string Username);

internal sealed partial class SocialAccountsClient
{
    internal async Task<T> CommunityCommand<T>(SocialSession session, string area, object command, CancellationToken token) where T : class
    {
        if (area is not ("catalogue" or "posts" or "reviews")) throw new ArgumentOutOfRangeException(nameof(area));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        using var response = await Send(HttpMethod.Post, "v1/community/" + area, null, deadline.Token, session,
            command, completion: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return new CommunityAcknowledgement() as T ?? throw new InvalidDataException("The community response was empty.");
        const int dataLimit = 1_600_000;
        if (response.Content.Headers.ContentLength > dataLimit) throw new InvalidDataException("The community response is too large.");
        await response.Content.LoadIntoBufferAsync(dataLimit, deadline.Token).ConfigureAwait(false);
        return await Read<T>(response, deadline.Token).ConfigureAwait(false);
    }
}
