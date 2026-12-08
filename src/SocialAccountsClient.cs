#nullable enable

using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed class SocialEnrollment
{
    public required string Uin { get; init; }
    public required string EnrollmentToken { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
}

internal sealed class SocialSession
{
    public required string AccessToken { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
}

internal sealed record SocialProfile(string Username, string Bio, string FriendCode, EntityTagHeaderValue Revision)
{
    internal bool HasAvatar { get; init; }
    internal string? NotificationIdentity { get; init; }
}

internal sealed record SocialAvatarUpdate(byte[]? Pixels);
internal sealed record SocialStorageUsage(long UsedBytes, long LimitBytes);

internal sealed class SocialAccountException(HttpStatusCode status, TimeSpan? retryAfter, string? code = null)
    : Exception("The Social Tools service rejected the request.")
{
    internal HttpStatusCode Status { get; } = status;
    internal TimeSpan? RetryAfter { get; } = retryAfter;
    internal bool IsUnknownRoute => Status == HttpStatusCode.NotFound && code == "unknown_route";
    internal bool IsStorageQuotaExceeded => Status == HttpStatusCode.Conflict &&
        code is "storage_quota_exceeded" or "screenshot_quota_exceeded";
    internal bool IsSessionLimitReached => Status == HttpStatusCode.Conflict && code == "session_limit_reached";
}

internal sealed partial class SocialAccountsClient : IDisposable
{
    internal const int AvatarSideLength = 128;
    internal const int AvatarPixelBytes = AvatarSideLength * AvatarSideLength * 4;
    internal const int AvatarFileLimit = 100_000;
    internal const long AccountStorageLimitBytes = 1_000_000_000;
    private const string AvatarMediaType = "application/octet-stream";
    internal const string FriendCodeFormatHeader = "X-Loosey-Friend-Code";
    internal const string NumericFriendCodeFormat = "9-digit";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;

    internal SocialAccountsClient(Uri endpoint, HttpMessageHandler? transport = null, bool rememberSessions = false)
    {
        if (ParseEndpoint(endpoint.AbsoluteUri) is not { } address)
            throw new ArgumentException("A valid HTTPS service address is required.", nameof(endpoint));
        _http = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            BaseAddress = address,
            MaxResponseContentBufferSize = 16 * 1024,
            Timeout = TimeSpan.FromSeconds(12)
        };
        _http.DefaultRequestHeaders.Add(FriendCodeFormatHeader, NumericFriendCodeFormat);
        if (rememberSessions) _http.DefaultRequestHeaders.Add("X-Loosey-Remember-Session", "1");
    }

    internal static Uri? ParseEndpoint(string? value)
    {
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var endpoint) || endpoint.Scheme != Uri.UriSchemeHttps ||
            endpoint.Host.Length == 0 || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
            return null;
        return endpoint.AbsolutePath.EndsWith('/') ? endpoint : new Uri(endpoint.AbsoluteUri + "/");
    }

    internal static string? NormalizeUin(string? value)
    {
        if (value is { Length: 19 } && value[4] == '-' && value[9] == '-' && value[14] == '-')
            value = value.Replace("-", "", StringComparison.Ordinal);
        return value is { Length: 16 } && value.All(char.IsAsciiDigit) ? value : null;
    }

    internal async Task<SocialEnrollment> BeginEnrollment(CancellationToken token, IProgress<int>? proofProgress = null)
    {
        var proof = await SolveRequestedProof("reserve", uin: null, proofProgress, token).ConfigureAwait(false);
        object body = proof is null ? new { } : new { proof };
        using var response = await Send(HttpMethod.Post, "v1/registrations", HttpStatusCode.Created,
            token, body: body).ConfigureAwait(false);
        var offer = await Read<SocialEnrollment>(response, token).ConfigureAwait(false);
        if (NormalizeUin(offer.Uin) is not { } digits || !ValidToken(offer.EnrollmentToken) || offer.ExpiresAt == default)
            throw new InvalidDataException("The service returned an invalid enrollment offer.");
        return new SocialEnrollment
        {
            Uin = $"{digits[..4]}-{digits[4..8]}-{digits[8..12]}-{digits[12..]}",
            EnrollmentToken = offer.EnrollmentToken,
            ExpiresAt = offer.ExpiresAt
        };
    }

    internal Task<SocialSession> Activate(SocialEnrollment offer, CancellationToken token) =>
        ReadSession("v1/registrations/activate", HttpStatusCode.Created,
            new { uin = NormalizeUin(offer.Uin), enrollmentToken = offer.EnrollmentToken }, token);

    internal async Task<SocialSession> SignIn(string uin, CancellationToken token, IProgress<int>? proofProgress = null)
    {
        var digits = NormalizeUin(uin) ?? throw new ArgumentException("Enter a valid sign-in number.", nameof(uin));
        var proof = await SolveRequestedProof("signin", digits, proofProgress, token).ConfigureAwait(false);
        object body = proof is null ? new { uin = digits } : new { uin = digits, proof };
        return await ReadSession("v1/sessions", HttpStatusCode.OK, body, token).ConfigureAwait(false);
    }

    internal async Task SignOut(SocialSession session, CancellationToken token)
    {
        using var response = await Send(HttpMethod.Delete, "v1/session", HttpStatusCode.NoContent, token, session).ConfigureAwait(false);
    }

    internal async Task<SocialProfile> GetProfile(SocialSession session, CancellationToken token)
    {
        using var response = await Send(HttpMethod.Get, "v1/me", HttpStatusCode.OK, token, session).ConfigureAwait(false);
        return await ReadProfile(response, token).ConfigureAwait(false);
    }

    internal async Task<SocialStorageUsage> GetStorageUsage(SocialSession session, CancellationToken token)
    {
        using var response = await Send(HttpMethod.Get, "v1/me/storage", HttpStatusCode.OK, token, session).ConfigureAwait(false);
        var usage = await Read<StorageResponse>(response, token).ConfigureAwait(false);
        if (usage is not { UsedBytes: >= 0, LimitBytes: AccountStorageLimitBytes })
        {
            throw new InvalidDataException("The service returned invalid account storage usage.");
        }
        return new SocialStorageUsage(usage.UsedBytes, usage.LimitBytes);
    }

    internal async Task<SocialProfile> SaveProfile(SocialSession session, EntityTagHeaderValue revision, string username, string bio,
        CancellationToken token, SocialAvatarUpdate? avatar = null)
    {
        if (avatar?.Pixels is { Length: not AvatarPixelBytes })
            throw new ArgumentException("An avatar must contain the complete square pixel data.", nameof(avatar));

        object body = avatar is null ? new { username, bio } : new { username, bio, avatar = avatar.Pixels };
        using var response = await Send(HttpMethod.Patch, "v1/me", HttpStatusCode.OK,
            token, session, body, revision).ConfigureAwait(false);
        return await ReadProfile(response, token).ConfigureAwait(false);
    }

    internal Task<byte[]?> GetAvatar(SocialSession session, CancellationToken token) =>
        ReadAvatar("v1/me/avatar", session, token);

    private async Task<byte[]?> ReadAvatar(string path, SocialSession session, CancellationToken token)
    {
        // Headers-only completion keeps the larger avatar outside the shared JSON buffer.
        // Keep the same request deadline while reading the fixed-length body.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        try
        {
            using var response = await Send(HttpMethod.Get, path, HttpStatusCode.OK,
                deadline.Token, session, completion: HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            var headers = response.Content.Headers;
            if (!string.Equals(headers.ContentType?.MediaType, AvatarMediaType, StringComparison.OrdinalIgnoreCase) ||
                headers.ContentLength is not (null or AvatarPixelBytes))
            {
                throw new InvalidDataException("The service returned an invalid avatar.");
            }

            using var stream = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var pixels = new byte[AvatarPixelBytes];
            var length = await stream.ReadAtLeastAsync(pixels, pixels.Length, throwOnEndOfStream: false,
                cancellationToken: deadline.Token).ConfigureAwait(false);
            if (length != pixels.Length || await stream.ReadAsync(new byte[1], deadline.Token).ConfigureAwait(false) != 0)
                throw new InvalidDataException("The service returned an invalid avatar.");
            return pixels;
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public void Dispose() => _http.Dispose();

    private async Task<SocialSession> ReadSession(string path, HttpStatusCode expected, object body, CancellationToken token)
    {
        using var response = await Send(HttpMethod.Post, path, expected, token, body: body).ConfigureAwait(false);
        var session = await Read<SocialSession>(response, token).ConfigureAwait(false);
        if (!IsValidSession(session))
            throw new InvalidDataException("The service returned an invalid session.");
        return session;
    }

    internal static bool IsValidSession(SocialSession session) =>
        ValidToken(session.AccessToken) && session.ExpiresAt != default;

    private static bool ValidToken(string? token) => token is { Length: >= 32 and <= 512 } &&
        token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or '~' or '+' or '/' or '=');

    private static async Task<SocialProfile> ReadProfile(HttpResponseMessage response, CancellationToken token)
    {
        var profile = await Read<ProfileResponse>(response, token).ConfigureAwait(false);
        if (profile.Username == null || profile.Bio == null || NormalizeFriendCode(profile.FriendCode) is not { } friendCode ||
            (profile.NotificationIdentity != null && NormalizeFriendCode(profile.NotificationIdentity) is not { Length: 18 or 34 }) ||
            response.Headers.ETag is not { IsWeak: false } revision || revision == EntityTagHeaderValue.Any)
            throw new InvalidDataException("The service returned an invalid profile.");
        return new SocialProfile(profile.Username, profile.Bio, friendCode, revision)
        {
            HasAvatar = profile.HasAvatar,
            NotificationIdentity = profile.NotificationIdentity
        };
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string path, HttpStatusCode? expected, CancellationToken token,
        SocialSession? session = null, object? body = null, EntityTagHeaderValue? revision = null,
        HttpCompletionOption completion = HttpCompletionOption.ResponseContentRead, Guid? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body != null) request.Content = body as HttpContent ?? JsonContent.Create(body, body.GetType(), options: Json);
        if (session != null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (revision != null) request.Headers.IfMatch.Add(revision);
        if (idempotencyKey is { } key) request.Headers.Add("Idempotency-Key", key.ToString("D"));
        var response = await _http.SendAsync(request, completion, token).ConfigureAwait(false);
        if (response.StatusCode == expected || (expected == null && response.IsSuccessStatusCode)) return response;
        using (response)
        {
            var code = response.StatusCode == HttpStatusCode.Conflict || (expected == null && response.StatusCode == HttpStatusCode.NotFound)
                ? await ReadErrorCode(response, token).ConfigureAwait(false) : null;
            throw new SocialAccountException(response.StatusCode, response.Headers.RetryAfter?.Delta, code);
        }
    }

    private async Task<string?> ReadErrorCode(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentType?.MediaType != "application/json") return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_http.Timeout);
        try
        {
            await response.Content.LoadIntoBufferAsync(2048, deadline.Token).ConfigureAwait(false);
            return (await Read<ErrorResponse>(response, deadline.Token).ConfigureAwait(false)).Code;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or InvalidDataException ||
            error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<T> Read<T>(HttpResponseMessage response, CancellationToken token) where T : class
    {
        try
        {
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("The service returned an empty response.");
        }
        catch (JsonException)
        {
            throw new InvalidDataException("The service returned an invalid response.");
        }
    }

    private sealed class ProfileResponse
    {
        public required string Username { get; init; }
        public required string Bio { get; init; }
        public required string FriendCode { get; init; }
        public string? NotificationIdentity { get; init; }
        public bool HasAvatar { get; init; }
    }

    private sealed record ErrorResponse(string? Code);

    private sealed class StorageResponse
    {
        public required long UsedBytes { get; init; }
        public required long LimitBytes { get; init; }
    }
}
