#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal sealed partial class SocialAccountsFixture : HttpMessageHandler
{
    private const int MaxConcurrentRequests = 8;
    private const int MaxCredentialBodyBytes = 512;
    private const int MaxProfileBodyBytes = 128 * 1024;
    private const int MaxReservations = 16;
    private const int MaxAccounts = 64;
    private const int MaxSessions = 128;
    private const int MaxCandidates = 32;
    private const int AllocationAttempts = 8;
    private const int GlobalAttempts = 64;
    private const int EnrollmentAttempts = 10;
    private const int CandidateAttempts = 5;
    private static readonly TimeSpan AdmissionWindow = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan ReservationLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SessionIdleLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(24);

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private readonly Func<string> _generateUin;
    private readonly byte[] _verificationKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _candidateKey = RandomNumberGenerator.GetBytes(32);
    private readonly byte[] _missingEnrollmentDigest = RandomNumberGenerator.GetBytes(32);
    private readonly Dictionary<string, Guid> _credentials = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, Account> _accounts = new();
    private readonly HashSet<string> _friendCodes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Reservation> _reservations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttemptWindow> _candidates = new(StringComparer.Ordinal);
    private readonly AttemptWindow _globalAttempts = new();
    private readonly AttemptWindow _issuanceAttempts = new();
    private readonly AttemptWindow _activationAttempts = new();
    private int _requestCount;
    private int _inFlight;
    private int _dropActivationResponse;
    private int _dropProfileResponse;

    internal SocialAccountsFixture(TimeProvider? clock = null) : this(clock, GenerateUin) { }

    internal SocialAccountsFixture(TimeProvider? clock, Func<string> generateUin)
    {
        _clock = clock ?? TimeProvider.System;
        _generateUin = generateUin ?? throw new ArgumentNullException(nameof(generateUin));
    }

    internal int RequestCount => Volatile.Read(ref _requestCount);

    internal void DropNextActivationResponse() => Interlocked.Exchange(ref _dropActivationResponse, 1);

    internal void DropNextProfileResponse() => Interlocked.Exchange(ref _dropProfileResponse, 1);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!RequireProofOfWork && request.Method == HttpMethod.Post && request.RequestUri is
            { Scheme: "https", Query.Length: 0, Fragment.Length: 0, AbsolutePath: "/v1/challenges" })
        {
            // Treat an unsupported discovery probe as outside the legacy fixture's account request count.
            return Error(HttpStatusCode.NotFound, "unknown_route");
        }

        Interlocked.Increment(ref _requestCount);
        var inFlight = Interlocked.Increment(ref _inFlight);
        try
        {
            if (inFlight > MaxConcurrentRequests)
                return Throttled(TimeSpan.FromSeconds(1));
            if (request.RequestUri is not { Scheme: "https", Query.Length: 0, Fragment.Length: 0 } uri)
                return Error(HttpStatusCode.NotFound, "unknown_route");

            var route = (request.Method.Method, uri.AbsolutePath);
            var credentialRequest = route is ("POST", "/v1/registrations" or "/v1/registrations/activate" or "/v1/sessions");
            var challengeRequest = route is ("POST", "/v1/challenges");
            var proofSubmission = RequireProofOfWork && route is ("POST", "/v1/registrations" or "/v1/sessions");
            var profilePatch = route is ("PATCH", "/v1/me");
            var friendPost = route is ("POST", "/v1/friends/requests" or "/v1/friends/accept" or "/v1/friends/remove" or "/v1/friends/sync");
            var hasBody = credentialRequest || challengeRequest || profilePatch || friendPost;
            var maxBytes = profilePatch ? MaxProfileBodyBytes : friendPost ? 4096 : proofSubmission ? 2048 : MaxCredentialBodyBytes;
            if (hasBody && request.Content?.Headers.ContentLength > maxBytes)
                return Error(HttpStatusCode.RequestEntityTooLarge, "body_too_large");
            using var document = hasBody
                ? await ReadJsonAsync(request.Content, maxBytes, cancellationToken).ConfigureAwait(false)
                : null;
            if (proofSubmission && document?.RootElement is { ValueKind: JsonValueKind.Object } body &&
                body.TryGetProperty("proof", out _) && Interlocked.Exchange(ref _proofSubmissionGate, null) is { } gate)
            {
                await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var now = _clock.GetUtcNow();
                if (credentialRequest && !_globalAttempts.TrySpend(now, GlobalAttempts))
                    return Throttled(_globalAttempts.ExpiresAt - now);

                var response = route switch
                {
                    ("POST", "/v1/challenges") => IssueProofChallenge(document, now),
                    ("POST", "/v1/registrations") => Reserve(document, now),
                    ("POST", "/v1/registrations/activate") => Authenticate(document, now, activate: true),
                    ("POST", "/v1/sessions") => Authenticate(document, now, activate: false),
                    ("DELETE", "/v1/session") => Revoke(request),
                    ("GET", "/v1/me/storage") => AccountStorage(request, now),
                    ("GET", "/v1/me/avatar") => Profile(request, document, now, getAvatar: true),
                    ("GET" or "PATCH", "/v1/me") => Profile(request, document, now),
                    _ when friendPost => HandleFriendPost(request, uri.AbsolutePath, document, now),
                    ("GET", _) when ParseFriendAvatarPath(uri.AbsolutePath) is { } relationshipId =>
                        FriendAvatar(request, relationshipId, now),
                    _ => Error(HttpStatusCode.NotFound, "unknown_route")
                };
                var droppedActivation = route is ("POST", "/v1/registrations/activate") &&
                    response.StatusCode == HttpStatusCode.Created && Interlocked.Exchange(ref _dropActivationResponse, 0) != 0;
                var droppedProfileSave = profilePatch && response.StatusCode == HttpStatusCode.OK &&
                    Interlocked.Exchange(ref _dropProfileResponse, 0) != 0;
                if (droppedActivation || droppedProfileSave)
                {
                    response.Dispose();
                    throw new HttpRequestException("The account fixture dropped a successful response.");
                }
                return response;
            }
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return Error(HttpStatusCode.RequestEntityTooLarge, "body_too_large");
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private HttpResponseMessage Reserve(JsonDocument? document, DateTimeOffset now)
    {
        if (!_issuanceAttempts.TrySpend(now, EnrollmentAttempts))
            return Throttled(_issuanceAttempts.ExpiresAt - now);
        if ((RequireProofOfWork ? ReadFields(document, "proof") : ReadFields(document)) is null)
            return Error(HttpStatusCode.UnprocessableEntity, "invalid_registration");
        if (RequireProofOfWork && !VerifyProof(document, "reserve", uin: null, now))
            return Error(HttpStatusCode.Conflict, "invalid_proof");

        foreach (var entry in _reservations)
            if (entry.Value.ExpiresAt <= now)
                _reservations.Remove(entry.Key);
        if (_reservations.Count >= MaxReservations || _accounts.Count >= MaxAccounts)
            return Unavailable();

        for (var attempt = 0; attempt < AllocationAttempts; attempt++)
        {
            var digits = _generateUin();
            if (digits.Length != 16 || CanonicalUin(digits) is null)
                return Unavailable();
            var verifier = UinDigest(_verificationKey, "social-uin:", digits);
            if (_credentials.ContainsKey(verifier) || _reservations.ContainsKey(verifier))
                continue;

            var enrollmentToken = NewToken();
            var expiresAt = now + ReservationLifetime;
            _reservations.Add(verifier, new Reservation(TokenDigest(enrollmentToken), expiresAt));
            var uin = $"{digits[..4]}-{digits[4..8]}-{digits[8..12]}-{digits[12..]}";
            return Json(HttpStatusCode.Created, new { uin, enrollmentToken, expiresAt });
        }

        return Unavailable();
    }

    private HttpResponseMessage Authenticate(JsonDocument? document, DateTimeOffset now, bool activate)
    {
        if (activate && !_activationAttempts.TrySpend(now, EnrollmentAttempts))
            return Throttled(_activationAttempts.ExpiresAt - now);

        var fields = activate ? ReadFields(document, "uin", "enrollmentToken") :
            RequireProofOfWork ? ReadFields(document, "uin", "proof") : ReadFields(document, "uin");
        var digits = CanonicalUin(fields?.GetValueOrDefault("uin"));
        if (digits is null)
            return InvalidCredentials();
        if (!activate && RequireProofOfWork && !VerifyProof(document, "signin", digits, now))
            return Error(HttpStatusCode.Conflict, "invalid_proof");
        var retry = CandidateRetry(digits, now);
        if (retry > TimeSpan.Zero)
            return Throttled(retry);

        var verifier = UinDigest(_verificationKey, "social-uin:", digits);
        if (!activate)
            return _credentials.TryGetValue(verifier, out var accountId)
                ? IssueSession(accountId, now, HttpStatusCode.OK)
                : InvalidCredentials();

        var enrollmentToken = fields?.GetValueOrDefault("enrollmentToken");
        if (!HasTokenShape(enrollmentToken))
            return InvalidCredentials();
        _reservations.TryGetValue(verifier, out var reservation);
        var matches = CryptographicOperations.FixedTimeEquals(TokenDigest(enrollmentToken), reservation?.Digest ?? _missingEnrollmentDigest);
        if (!matches || reservation is null || reservation.ExpiresAt <= now)
            return InvalidCredentials();
        if (_accounts.Count >= MaxAccounts)
            return Unavailable();

        for (var attempt = 0; attempt < AllocationAttempts; attempt++)
        {
            var friendCode = RandomNumberGenerator.GetInt32(100_000_000, 1_000_000_000)
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            var identity = Guid.NewGuid();
            if (_friendCodes.Contains(friendCode) || _accounts.ContainsKey(identity))
                continue;

            var response = IssueSession(identity, now, HttpStatusCode.Created);
            if (response.StatusCode == HttpStatusCode.Created)
            {
                _reservations.Remove(verifier);
                _credentials.Add(verifier, identity);
                _accounts.Add(identity, new Account(friendCode));
                _friendCodes.Add(friendCode);
            }

            return response;
        }

        return Unavailable();
    }

    private TimeSpan CandidateRetry(string digits, DateTimeOffset now)
    {
        var key = UinDigest(_candidateKey, "social-candidate:", digits);
        if (!_candidates.TryGetValue(key, out var window))
        {
            foreach (var entry in _candidates)
                if (entry.Value.ExpiresAt <= now)
                    _candidates.Remove(entry.Key);
            if (_candidates.Count >= MaxCandidates)
                return _candidates.Values.Min(candidate => candidate.ExpiresAt) - now;

            window = new AttemptWindow();
            _candidates.Add(key, window);
        }

        return window.TrySpend(now, CandidateAttempts) ? TimeSpan.Zero : window.ExpiresAt - now;
    }

    private HttpResponseMessage IssueSession(Guid accountId, DateTimeOffset now, HttpStatusCode status)
    {
        foreach (var entry in _sessions)
            if (entry.Value.IsExpired(now))
                _sessions.Remove(entry.Key);
        if (_sessions.Count >= MaxSessions)
            return Unavailable();

        for (var attempt = 0; attempt < AllocationAttempts; attempt++)
        {
            var accessToken = NewToken();
            var expiresAt = now + SessionLifetime;
            var session = new Session(accountId, now + SessionIdleLifetime, expiresAt);
            if (_sessions.TryAdd(Convert.ToHexString(TokenDigest(accessToken)), session))
                return Json(status, new { accessToken, expiresAt });
        }

        return Unavailable();
    }

    private HttpResponseMessage Revoke(HttpRequestMessage request)
    {
        var digest = BearerDigest(request);
        if (digest is null)
            return InvalidSession();
        _sessions.Remove(digest);
        return NoStore(new HttpResponseMessage(HttpStatusCode.NoContent));
    }

    private HttpResponseMessage AccountStorage(HttpRequestMessage request, DateTimeOffset now)
    {
        if (RefreshSession(request, now) is not { } session) return InvalidSession();
        var account = _accounts[session.AccountId];
        var profileBytes = Encoding.UTF8.GetByteCount(account.Username) + Encoding.UTF8.GetByteCount(account.Bio);
        return Json(HttpStatusCode.OK, new
        {
            usedBytes = profileBytes + (account.Avatar?.Length ?? 0),
            limitBytes = SocialAccountsClient.AccountStorageLimitBytes
        });
    }

    private HttpResponseMessage Profile(HttpRequestMessage request, JsonDocument? document, DateTimeOffset now, bool getAvatar = false)
    {
        if (RefreshSession(request, now) is not { } session)
            return InvalidSession();

        var account = _accounts[session.AccountId];
        if (getAvatar)
            return Avatar(account.Avatar);

        if (request.Method == HttpMethod.Patch)
        {
            if (!request.Headers.Contains("If-Match"))
                return Error(HttpStatusCode.PreconditionRequired, "precondition_required");
            var revisions = request.Headers.IfMatch;
            if (revisions.Count != 1 || !account.Revision.Equals(revisions.First()))
                return Error(HttpStatusCode.PreconditionFailed, "revision_conflict");

            var fields = ReadFields(document, "username", "bio", "avatar");
            if (fields is null)
                return Error(HttpStatusCode.UnprocessableEntity, "invalid_profile");
            var username = fields.TryGetValue("username", out var enteredName) ? NormalizeProfileText(enteredName, bio: false) : account.Username;
            if (username is null)
                return InvalidProfileField("username");
            var bio = fields.TryGetValue("bio", out var enteredBio) ? NormalizeProfileText(enteredBio, bio: true) : account.Bio;
            if (bio is null)
                return InvalidProfileField("bio");

            var avatar = account.Avatar;
            if (fields.TryGetValue("avatar", out var encodedAvatar))
            {
                avatar = null;
                if (encodedAvatar != null)
                {
                    avatar = new byte[SocialAccountsClient.AvatarPixelBytes];
                    if (!Convert.TryFromBase64String(encodedAvatar, avatar, out var length) ||
                        length != avatar.Length || Convert.ToBase64String(avatar) != encodedAvatar)
                    {
                        return InvalidProfileField("avatar");
                    }
                }
            }

            if (username != account.Username || bio != account.Bio || !avatar.AsSpan().SequenceEqual(account.Avatar.AsSpan()))
            {
                account.Username = username;
                account.Bio = bio;
                account.Avatar = avatar;
                account.Revision = NewRevision();
            }
        }

        var response = Json(HttpStatusCode.OK,
            new
            {
                username = account.Username,
                bio = account.Bio,
                hasAvatar = account.Avatar != null,
                friendCode = account.FriendCode,
                notificationIdentity = account.NotificationIdentity
            });
        response.Headers.ETag = account.Revision;
        return response;
    }

    private Session? RefreshSession(HttpRequestMessage request, DateTimeOffset now)
    {
        var digest = BearerDigest(request);
        if (digest is null || !_sessions.TryGetValue(digest, out var session))
            return null;
        if (session.IsExpired(now))
        {
            _sessions.Remove(digest);
            return null;
        }

        session.IdleUntil = now + SessionIdleLifetime;
        return session;
    }

    private static HttpResponseMessage Avatar(byte[]? pixels)
    {
        if (pixels is null)
            return Error(HttpStatusCode.NotFound, "avatar_not_found");
        var content = new ByteArrayContent(pixels);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return NoStore(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private static async Task<JsonDocument?> ReadJsonAsync(HttpContent? content, int maxBytes, CancellationToken cancellationToken)
    {
        if (content is null)
            return null;
        await content.LoadIntoBufferAsync(maxBytes, cancellationToken).ConfigureAwait(false);
        var mediaType = content.Headers.ContentType;
        if (!string.Equals(mediaType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            return null;
        if (mediaType?.CharSet is { } charset && !string.Equals(charset.Trim('"'), "utf-8", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, new JsonDocumentOptions { MaxDepth = 4 }, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Dictionary<string, string?>? ReadFields(JsonDocument? document, params string[] allowed)
    {
        if (document?.RootElement is not { ValueKind: JsonValueKind.Object } root)
            return null;

        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        try
        {
            foreach (var property in root.EnumerateObject())
            {
                if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                    return null;
                var kind = property.Value.ValueKind;
                var nullAvatar = property.NameEquals("avatar") && kind == JsonValueKind.Null;
                var objectProof = property.NameEquals("proof") && kind == JsonValueKind.Object;
                if (kind != JsonValueKind.String && !nullAvatar && !objectProof)
                    return null;
                if (!fields.TryAdd(property.Name, objectProof ? null : property.Value.GetString()))
                    return null;
            }
        }
        catch (InvalidOperationException)
        {
            return null; // JSON may contain an escaped unpaired surrogate that fails on string decoding.
        }
        return fields;
    }

    private static string? NormalizeProfileText(string? text, bool bio)
    {
        if (text is null)
            return null;
        if (bio)
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        text = text.Normalize(NormalizationForm.FormC);
        if (text.Any(character => (char.IsControl(character) && !(bio && character == '\n')) || (!bio && character is '\u2028' or '\u2029')))
            return null;
        return Encoding.UTF8.GetByteCount(text) <= (bio ? 4096 : 256) && new StringInfo(text).LengthInTextElements <= (bio ? 300 : 32)
            ? text
            : null;
    }

    private static string GenerateUin() => string.Create(16, 0, static (digits, _) =>
    {
        for (var index = 0; index < digits.Length; index++)
            digits[index] = (char)('0' + RandomNumberGenerator.GetInt32(10));
    });

    private static string? CanonicalUin(string? uin)
    {
        if (uin is { Length: 19 } && uin[4] == '-' && uin[9] == '-' && uin[14] == '-')
            uin = uin.Replace("-", "", StringComparison.Ordinal);
        return uin is { Length: 16 } && uin.All(char.IsAsciiDigit) ? uin : null;
    }

    private static string UinDigest(byte[] key, string domain, string digits) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.ASCII.GetBytes(domain + digits)));

    private static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static byte[] TokenDigest(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));
    private static EntityTagHeaderValue NewRevision() => new($"\"{Guid.NewGuid():N}\"");

    private static bool HasTokenShape([NotNullWhen(true)] string? token) =>
        token is { Length: 64 } && token.All(Uri.IsHexDigit);

    private static string? BearerDigest(HttpRequestMessage request) =>
        request.Headers.Authorization is { Parameter: var token } authorization &&
        authorization.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase) && HasTokenShape(token)
            ? Convert.ToHexString(TokenDigest(token))
            : null;

    private static HttpResponseMessage InvalidCredentials() => Error(HttpStatusCode.Unauthorized, "invalid_credentials");
    private static HttpResponseMessage InvalidSession() => Error(HttpStatusCode.Unauthorized, "invalid_session");
    private static HttpResponseMessage Unavailable() => Error(HttpStatusCode.ServiceUnavailable, "unavailable");
    private static HttpResponseMessage InvalidProfileField(string field) => Json(HttpStatusCode.UnprocessableEntity, new { code = "invalid_profile", field });
    private static HttpResponseMessage Error(HttpStatusCode status, string code) => Json(status, new { code });

    private static HttpResponseMessage Throttled(TimeSpan retry)
    {
        var response = Error(HttpStatusCode.TooManyRequests, "rate_limited");
        response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(Math.Ceiling(retry.TotalSeconds)));
        return response;
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T content) =>
        NoStore(new HttpResponseMessage(status) { Content = JsonContent.Create(content) });

    private static HttpResponseMessage NoStore(HttpResponseMessage response)
    {
        response.Headers.CacheControl = new CacheControlHeaderValue { NoStore = true };
        return response;
    }

    private sealed record Reservation(byte[] Digest, DateTimeOffset ExpiresAt);

    private sealed class Session(Guid accountId, DateTimeOffset idleUntil, DateTimeOffset expiresAt)
    {
        internal Guid AccountId { get; } = accountId;
        internal DateTimeOffset IdleUntil { get; set; } = idleUntil;
        internal PresencePublication? Presence { get; set; }
        internal bool IsExpired(DateTimeOffset now) => now >= IdleUntil || now >= expiresAt;
    }

    private sealed class Account(string friendCode)
    {
        internal string FriendCode { get; } = friendCode;
        internal string NotificationIdentity { get; } = "L-" + Guid.NewGuid().ToString("N");
        internal string Username { get; set; } = "";
        internal string Bio { get; set; } = "";
        internal byte[]? Avatar { get; set; }
        internal EntityTagHeaderValue Revision { get; set; } = NewRevision();
    }

    private sealed class AttemptWindow
    {
        private int _count;
        internal DateTimeOffset ExpiresAt { get; private set; }

        internal bool TrySpend(DateTimeOffset now, int limit)
        {
            if (ExpiresAt <= now)
            {
                ExpiresAt = now + AdmissionWindow;
                _count = 0;
            }

            if (_count >= limit)
                return false;
            _count++;
            return true;
        }
    }
}
