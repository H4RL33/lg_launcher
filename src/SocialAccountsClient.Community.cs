#nullable enable

using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed record CommunityScreenshot(Guid Id, string Kind, uint SteamAppId, string Username,
    string Visibility, string MediaType, int SizeBytes, DateTimeOffset CreatedAt, bool CanManage);

internal sealed record CommunityScreenshotPage(CommunityScreenshot[] Screenshots, string? NextBefore);

internal sealed record CommunityScreenshotNotice(Guid Id, string Kind, uint SteamAppId, string Username, DateTimeOffset CreatedAt);
internal sealed record CommunityShareNotice(Guid Id, Guid GameId, Guid PostId, string Kind, string Username);

internal sealed partial class SocialAccountsClient
{
    private sealed record CommunityNotifications(CommunityScreenshotNotice[] Notifications);
    private sealed record CommunityShares(CommunityShareNotice[] Events);

    internal const int MaxSharedScreenshotBytes = 6_000_000;
    internal const string AvifMediaType = "image/avif";
    internal const string JpegXrMediaType = "image/jxr";
    private const int MaxCommunityResponseBytes = 128 * 1024;

    internal async Task<CommunityScreenshotPage> GetCommunityScreenshots(SocialSession session, uint appId,
        string? before, CancellationToken token)
    {
        var path = ScreenshotPath(appId);
        if (before != null)
        {
            path += "?before=" + Uri.EscapeDataString(before);
        }

        var result = await ReadCommunity<CommunityScreenshotPage>(HttpMethod.Get, path, HttpStatusCode.OK,
            session, null, token).ConfigureAwait(false);
        if (result.Screenshots is not { Length: <= 64 } || result.NextBefore is { Length: > 160 or 0 } ||
            result.Screenshots.Any(screenshot => !ValidScreenshot(screenshot, appId)))
        {
            throw new InvalidDataException("The service returned an invalid screenshot list.");
        }
        return result;
    }

    internal async Task<CommunityScreenshot> PostCommunityScreenshot(SocialSession session, uint appId,
        byte[] encoded, string mediaType, string visibility, bool notify, Guid uploadId, CancellationToken token)
    {
        if (encoded.Length is <= 0 or > MaxSharedScreenshotBytes || !ValidScreenshotMedia(mediaType) ||
            !ValidScreenshotVisibility(visibility))
        {
            throw new ArgumentException("The screenshot exceeds the supported format or size limits.", nameof(encoded));
        }
        var path = ScreenshotPath(appId) + $"?visibility={visibility}&notifyFriends={(notify ? "true" : "false")}";
        using var content = new ByteArrayContent(encoded);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        var posted = await ReadCommunity<CommunityScreenshot>(HttpMethod.Post, path, HttpStatusCode.Created,
            session, content, token, RequireFriendId(uploadId)).ConfigureAwait(false);
        if (!ValidScreenshot(posted, appId))
        {
            throw new InvalidDataException("The service returned an invalid screenshot.");
        }
        return posted;
    }

    internal async Task<byte[]> GetCommunityScreenshotImage(SocialSession session, CommunityScreenshot screenshot,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        var path = ScreenshotPath(screenshot.SteamAppId, screenshot.Id) + "/image";
        using var response = await Send(HttpMethod.Get, path, HttpStatusCode.OK, deadline.Token, session,
            completion: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        var headers = response.Content.Headers;
        if (!ValidScreenshot(screenshot, screenshot.SteamAppId) || headers.ContentType?.MediaType != screenshot.MediaType ||
            headers.ContentLength is { } contentLength && contentLength != screenshot.SizeBytes)
        {
            throw new InvalidDataException("The service returned an invalid screenshot image.");
        }
        await response.Content.LoadIntoBufferAsync(screenshot.SizeBytes, deadline.Token).ConfigureAwait(false);
        var encoded = await response.Content.ReadAsByteArrayAsync(deadline.Token).ConfigureAwait(false);
        if (encoded.Length != screenshot.SizeBytes)
        {
            throw new InvalidDataException("The service returned an incomplete screenshot image.");
        }
        return encoded;
    }

    internal async Task SetCommunityScreenshotVisibility(SocialSession session, CommunityScreenshot screenshot,
        string visibility, CancellationToken token)
    {
        if (!ValidScreenshotVisibility(visibility))
        {
            throw new ArgumentException("Choose a screenshot visibility.", nameof(visibility));
        }
        var path = ScreenshotPath(screenshot.SteamAppId, screenshot.Id);
        await ReadCommunity<CommunityScreenshot>(HttpMethod.Patch, path, HttpStatusCode.OK,
            session, new { visibility }, token).ConfigureAwait(false);
    }

    internal async Task DeleteCommunityScreenshot(SocialSession session, CommunityScreenshot screenshot, CancellationToken token)
    {
        using var response = await Send(HttpMethod.Delete, ScreenshotPath(screenshot.SteamAppId, screenshot.Id),
            HttpStatusCode.NoContent, token, session).ConfigureAwait(false);
    }

    internal async Task<CommunityScreenshotNotice[]> GetCommunityScreenshotNotices(SocialSession session, CancellationToken token)
    {
        var result = await ReadCommunity<CommunityNotifications>(HttpMethod.Get, "v1/community/screenshot-notifications",
            HttpStatusCode.OK, session, null, token).ConfigureAwait(false);
        if (result.Notifications is not { Length: <= 64 } || result.Notifications.Any(notice => notice is not
            { Kind: "screenshot", SteamAppId: > 0, Username: not null } || notice.Id == Guid.Empty || notice.CreatedAt == default))
        {
            throw new InvalidDataException("The service returned invalid screenshot notifications.");
        }
        return result.Notifications;
    }

    internal async Task ShareCommunityPost(SocialSession session, Guid relationshipId, Guid postId, bool review,
        CancellationToken token)
    {
        if (relationshipId == Guid.Empty || postId == Guid.Empty)
            throw new ArgumentException("A shared post needs a recipient and a post ID.");
        using var response = await Send(HttpMethod.Post, "v1/community/shares", HttpStatusCode.NoContent, token, session,
            new { action = "send", relationshipId, postId, kind = review ? "review" : "post" }).ConfigureAwait(false);
    }

    internal async Task<CommunityShareNotice[]> GetCommunityShareNotices(SocialSession session, CancellationToken token)
    {
        var result = await ReadCommunity<CommunityShares>(HttpMethod.Post, "v1/community/shares", HttpStatusCode.OK,
            session, new { action = "list" }, token).ConfigureAwait(false);
        if (result.Events is not { Length: <= 100 } || result.Events.Any(item => item is not
            { Kind: "post" or "review", Username: not null } || item.Id == Guid.Empty ||
            item.GameId == Guid.Empty || item.PostId == Guid.Empty))
        {
            throw new InvalidDataException("The service returned invalid shared posts.");
        }
        return result.Events;
    }

    private async Task<T> ReadCommunity<T>(HttpMethod method, string path, HttpStatusCode expected, SocialSession session,
        object? body, CancellationToken token, Guid? idempotencyKey = null) where T : class
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        using var response = await Send(method, path, expected, deadline.Token, session, body,
            completion: HttpCompletionOption.ResponseHeadersRead, idempotencyKey: idempotencyKey).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(MaxCommunityResponseBytes, deadline.Token).ConfigureAwait(false);
        return await Read<T>(response, deadline.Token).ConfigureAwait(false);
    }

    private static string ScreenshotPath(uint appId, Guid? id = null)
    {
        if (appId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(appId));
        }
        var path = "v1/community/games/" + appId.ToString(CultureInfo.InvariantCulture) + "/screenshots";
        return id.HasValue ? path + "/" + RequireFriendId(id.Value).ToString("D") : path;
    }

    private static bool ValidScreenshot(CommunityScreenshot? screenshot, uint appId) =>
        screenshot is { Kind: "screenshot", Username: not null, SizeBytes: > 0 and <= MaxSharedScreenshotBytes } &&
        screenshot.Id != Guid.Empty && screenshot.SteamAppId == appId && screenshot.CreatedAt != default &&
        ValidScreenshotVisibility(screenshot.Visibility) && ValidScreenshotMedia(screenshot.MediaType);

    private static bool ValidScreenshotVisibility(string visibility) => visibility is "friends" or "public";
    private static bool ValidScreenshotMedia(string mediaType) => mediaType is AvifMediaType or JpegXrMediaType;
}
