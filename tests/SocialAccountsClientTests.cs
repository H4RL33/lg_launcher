using System;
using System.Collections.Generic;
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

internal static class SocialAccountsClientTests
{
    private const string ProofVectorChallenge = "ABEiM0RVZneImaq7zN3u_wCw5i6iAQAA.m-wpiB9wcE213-0ZRrGFJU5YE1fBqEoCsnVGsG7E7nM";

    internal static async Task Run(Action<bool, string> check)
    {
        check(SocialAccountsClient.NormalizeUin("0027-4183-0049-5310") == "0027418300495310" &&
            SocialAccountsClient.NormalizeUin("0027418300495310") == "0027418300495310" &&
            SocialAccountsClient.NormalizeUin("0027 4183 0049 5310") == null &&
            SocialAccountsClient.NormalizeUin("００２７-４１８３-００４９-５３１０") == null,
            "Social sign-in preserves leading zeroes and accepts only the two ASCII formats");
        check(SocialAccountsClient.NormalizeFriendCode(" 012345678 ") == "012345678" &&
            SocialAccountsClient.NormalizeFriendCode("01234-678") == null &&
            SocialAccountsClient.NormalizeFriendCode("01234567\u0668") == null &&
            SocialAccountsClient.NormalizeFriendCode("l-0123456789ABCDEF0123456789ABCDEF") == "L-0123456789abcdef0123456789abcdef" &&
            SocialAccountsClient.NormalizeFriendCode("0027418300495310") == null,
            "Friend codes accept nine ASCII digits and previously shared aliases");
        check(SocialAccountsClient.ParseEndpoint("http://service.example.test") == null &&
            SocialAccountsClient.ParseEndpoint("https://user:secret@service.example.test") == null &&
            SocialAccountsClient.ParseEndpoint("https://service.example.test/social")?.AbsolutePath == "/social/",
            "Social accounts require a clean HTTPS service address");

        using var fixture = new SocialAccountsFixture(null, () => "0027418300495310");
        using var client = new SocialAccountsClient(new Uri("https://social.fixture/"), fixture);
        var token = CancellationToken.None;
        check(fixture.RequestCount == 0, "Social account client construction does not contact the service");
        var offer = await client.BeginEnrollment(token);
        check(offer.Uin == "0027-4183-0049-5310", "Social enrollment displays four groups with leading zeroes");
        await Reject(() => client.SignIn(offer.Uin, token), HttpStatusCode.Unauthorized,
            "An issued number cannot sign in before activation");
        var session = await client.Activate(offer, token);
        var profile = await client.GetProfile(session, token);
        check(profile.FriendCode is { Length: 9 } && profile.FriendCode.All(char.IsAsciiDigit),
            "The account has a separate shareable friend code");

        var edited = await client.SaveProfile(session, profile.Revision, "Cafe\u0301", new string('a', 300), token);
        var usage = await client.GetStorageUsage(session, token);
        check(usage is { UsedBytes: 305, LimitBytes: 1_000_000_000 },
            "Account storage reports saved UTF-8 bytes against exactly one decimal gigabyte");
        check(edited.Username == "Café" && edited.Bio.Length == 300 && edited.Revision != profile.Revision,
            "Social profile changes normalize text and return a new revision");
        await Reject(() => client.SaveProfile(session, profile.Revision, "Stale", "", token),
            HttpStatusCode.PreconditionFailed, "Social profile saves reject a stale revision");
        await Reject(() => client.SaveProfile(session, edited.Revision, "Name", new string('a', 301), token),
            HttpStatusCode.UnprocessableEntity, "Social profile saves enforce the bio limit");
        await client.SignOut(session, token);
        await Reject(() => client.GetStorageUsage(session, token), HttpStatusCode.Unauthorized,
            "A revoked session cannot read private storage usage");
        await Reject(() => client.GetProfile(session, token), HttpStatusCode.Unauthorized, "Signing out revokes the account session");

        var recovered = await client.SignIn("0027418300495310", token);
        var reopened = await client.GetProfile(recovered, token);
        check(reopened.FriendCode == profile.FriendCode && reopened.Username == edited.Username && reopened.Bio == edited.Bio,
            "Signing in again returns the same account and profile");
        var grouped = await client.SignIn(offer.Uin, token);
        check((await client.GetProfile(grouped, token)).FriendCode == profile.FriendCode,
            "The copied grouped number signs in to the same account");
        await Reject(() => client.Activate(offer, token), HttpStatusCode.Unauthorized, "A consumed enrollment offer cannot create another session");
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var unknown = attempt % 2 == 0 ? "8827-4183-0049-5310" : "8827418300495310";
            await Reject(() => client.SignIn(unknown, token), HttpStatusCode.Unauthorized,
                "An unknown number receives the generic sign-in failure");
        }
        await Reject(() => client.SignIn("8827-4183-0049-5310", token), HttpStatusCode.TooManyRequests,
            "The fixture throttles both spellings of the same unknown number under a single limit");
        await CheckProofWork(check);
        await CheckAvatars(check);
        await CheckFriends(check);

        async Task Reject(Func<Task> run, HttpStatusCode status, string message)
        {
            try
            {
                await run();
                check(false, message);
            }
            catch (SocialAccountException error) when (error.Status == status)
            {
                check(true, message);
            }
        }
    }

    private static async Task CheckProofWork(Action<bool, string> check)
    {
        var endpoint = new Uri("https://social.fixture/");
        var token = CancellationToken.None;
        using var fixture = new ProofVectorFixture();
        using var client = new SocialAccountsClient(endpoint, fixture);
        var stages = new List<int>();
        await client.BeginEnrollment(token, new InlineProgress(stages.Add));
        check(fixture.ChallengeBody == "{\"action\":\"reserve\"}" && fixture.SubmittedBody is not null,
            "Enrollment requests a proof challenge before making the reservation");
        using var submitted = JsonDocument.Parse(fixture.SubmittedBody);
        var proof = submitted.RootElement.GetProperty("proof");
        // The Node crypto vector at a 2^62 threshold has one-digit counters.
        var expectedStamps = "02024021600554252521215172000167".Select(counter => new string('0', 15) + counter);
        check(proof.GetProperty("challenge").GetString() == ProofVectorChallenge &&
            proof.GetProperty("stamps").EnumerateArray().Select(stamp => stamp.GetString()).SequenceEqual(expectedStamps),
            "The complete chained proof matches the independent SHA-256 vector");
        check(stages.SequenceEqual(Enumerable.Range(0, 33)), "The proof worker reports progress once for every completed stage");

        using var enabled = new SocialAccountsFixture(null, () => "0027418300495310") { RequireProofOfWork = true };
        using var enabledClient = new SocialAccountsClient(endpoint, enabled);
        var proofCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var submissionGate = enabled.HoldNextProofSubmission();
        var enrollment = enabledClient.BeginEnrollment(token, new InlineProgress(stage =>
        {
            if (stage == 32) proofCompleted.TrySetResult();
        }));
        try
        {
            await proofCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            check(!enrollment.IsCompleted, "The proof fixture can hold submission once the solver reports completion");
        }
        finally
        {
            submissionGate.TrySetResult();
        }
        var offer = await enrollment;
        await enabledClient.Activate(offer, token);
        await enabledClient.SignIn(offer.Uin, token);
        check(enabled.RequestCount == 5 && offer.Uin == "0027-4183-0049-5310",
            "Proof-backed reservation and grouped sign-in use one challenge each while activation stays unchanged");

        using var legacy = new ProofVectorFixture(challengeStatus: HttpStatusCode.NotFound);
        using var legacyClient = new SocialAccountsClient(endpoint, legacy);
        stages.Clear();
        await legacyClient.BeginEnrollment(token, new InlineProgress(stages.Add));
        check(legacy.ChallengeBody is not null && legacy.SubmittedBody == "{}" && stages.Count == 0,
            "A missing challenge endpoint preserves the legacy enrollment body");

        await CheckProofFailures(endpoint, check);
        await CheckProofCancellation(endpoint, check);
    }

    private static async Task CheckProofFailures(Uri endpoint, Action<bool, string> check)
    {
        var token = CancellationToken.None;
        foreach (var status in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable })
        {
            using var unavailable = new ProofVectorFixture(challengeStatus: status);
            using var unavailableClient = new SocialAccountsClient(endpoint, unavailable);
            try
            {
                await unavailableClient.BeginEnrollment(token);
                check(false, "A failed challenge cannot submit credentials without a proof");
            }
            catch (SocialAccountException error) when (error.Status == status)
            {
                check(unavailable.SubmittedBody is null && error.RetryAfter == TimeSpan.FromSeconds(7),
                    "Challenge failures preserve the status and retry delay without submitting credentials");
            }
        }

        var valid = new FixtureChallenge();
        var invalid = new object[]
        {
            valid with { Version = 2 }, valid with { Stages = 31 }, valid with { ExpiresIn = 121 },
            valid with { Seed = valid.Seed.ToUpperInvariant() }, valid with { Threshold = "6999999999999" },
            valid with { Threshold = "18446744073709551616" }, valid with { Threshold = "07000000000000" },
            valid with { Challenge = "YQ.Yg.Yw" }, valid with { Challenge = "YQ." + new string('A', 512) },
            valid with { Challenge = ProofVectorChallenge.Remove(5, 1) },
            valid with { Challenge = ProofVectorChallenge[..^1] },
            valid with { Challenge = "+" + ProofVectorChallenge[1..] },
            valid with { Seed = "01112233445566778899aabbccddeeff" },
            new { Version = "1", valid.Challenge, valid.Seed, valid.Threshold, valid.Stages, valid.ExpiresIn }
        };
        foreach (var challenge in invalid)
        {
            using var malformed = new ProofVectorFixture(challenge);
            using var malformedClient = new SocialAccountsClient(endpoint, malformed);
            try
            {
                await malformedClient.BeginEnrollment(token);
                check(false, "The client must reject malformed or out-of-bounds proof challenges");
            }
            catch (InvalidDataException)
            {
                check(malformed.SubmittedBody is null, "A malformed or out-of-bounds challenge stops before proof submission");
            }
        }

        using var stale = new ProofVectorFixture(valid with { ExpiresIn = 1 }, responseDelay: TimeSpan.FromMilliseconds(1100));
        using var staleClient = new SocialAccountsClient(endpoint, stale);
        try
        {
            await staleClient.BeginEnrollment(token);
            check(false, "The client must reject a challenge that arrived too late");
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.Conflict)
        {
            check(stale.SubmittedBody is null, "Challenge lifetime includes the time spent receiving the challenge");
        }

        using var rejected = new ProofVectorFixture(submissionStatus: HttpStatusCode.Conflict);
        using var rejectedClient = new SocialAccountsClient(endpoint, rejected);
        try
        {
            await rejectedClient.BeginEnrollment(token);
            check(false, "A proof rejection must be surfaced as a conflict");
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.Conflict)
        {
            check(rejected.SubmissionCount == 1 && rejected.SubmittedBody is not null,
                "A rejected proof stops enrollment without a fallback submission");
        }
    }

    private static async Task CheckProofCancellation(Uri endpoint, Action<bool, string> check)
    {
        using var canceled = new CancellationTokenSource();
        using var cancelFixture = new ProofVectorFixture();
        using var cancelClient = new SocialAccountsClient(endpoint, cancelFixture);
        var stages = new List<int>();
        try
        {
            await cancelClient.BeginEnrollment(canceled.Token, new InlineProgress(stage =>
            {
                stages.Add(stage);
                if (stage == 1) canceled.Cancel();
            }));
            check(false, "Canceling the proof worker must interrupt enrollment");
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested)
        {
            check(cancelFixture.SubmittedBody is null && stages.SequenceEqual([0, 1]),
                "Cancellation interrupts proof work before a credential request is submitted");
        }
    }

    private sealed class InlineProgress(Action<int> receive) : IProgress<int>
    {
        public void Report(int value) => receive(value);
    }

    private sealed record FixtureChallenge(int Version = 1, string Challenge = ProofVectorChallenge,
        string Seed = "00112233445566778899aabbccddeeff", string Threshold = "4611686018427387904",
        int Stages = 32, int ExpiresIn = 120);

    private sealed class ProofVectorFixture(object challenge = null, HttpStatusCode challengeStatus = HttpStatusCode.OK,
        TimeSpan responseDelay = default, HttpStatusCode submissionStatus = HttpStatusCode.Created) : HttpMessageHandler
    {
        internal string ChallengeBody { get; private set; }
        internal string SubmittedBody { get; private set; }
        internal int SubmissionCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content.ReadAsStringAsync(cancellationToken);
            if (request.RequestUri.AbsolutePath == "/v1/challenges")
            {
                ChallengeBody = body;
                if (responseDelay != default) await Task.Delay(responseDelay, cancellationToken);
                var response = new HttpResponseMessage(challengeStatus)
                {
                    Content = JsonContent.Create(challenge ?? new FixtureChallenge())
                };
                response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
                return response;
            }
            SubmittedBody = body;
            SubmissionCount++;
            return new HttpResponseMessage(submissionStatus)
            {
                Content = JsonContent.Create(new
                {
                    uin = "0027418300495310",
                    enrollmentToken = new string('A', 64),
                    expiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
                })
            };
        }
    }

    private static async Task CheckFriends(Action<bool, string> check)
    {
        var clock = new FriendClock();
        using var client = new SocialAccountsClient(new Uri("https://social.fixture/"), new SocialAccountsFixture(clock));
        var token = CancellationToken.None;
        var first = await client.Activate(await client.BeginEnrollment(token), token);
        var secondOffer = await client.BeginEnrollment(token);
        var second = await client.Activate(secondOffer, token);
        var other = await client.Activate(await client.BeginEnrollment(token), token);
        var firstProfile = await client.GetProfile(first, token);
        var secondProfile = await client.GetProfile(second, token);
        var pixels = new byte[SocialAccountsClient.AvatarPixelBytes];
        Array.Fill(pixels, (byte)27);
        var firstPixels = new byte[SocialAccountsClient.AvatarPixelBytes];
        Array.Fill(firstPixels, (byte)91);
        firstProfile = await client.SaveProfile(first, firstProfile.Revision, "First player", "", token, new SocialAvatarUpdate(firstPixels));
        secondProfile = await client.SaveProfile(second, secondProfile.Revision, "Co-op player", "", token, new SocialAvatarUpdate(pixels));

        var online = new SocialPresence("online");
        await client.SendFriendRequest(first, secondProfile.FriendCode.ToLowerInvariant(), token);
        await client.SendFriendRequest(first, secondProfile.FriendCode, token);
        var outgoing = await client.SyncFriends(first, online, token);
        var incoming = await client.SyncFriends(second, online, token);
        check(outgoing.Friends.Length == 0 && outgoing.Outgoing.Length == 1 &&
            incoming.Incoming.Length == 1 && outgoing.Outgoing[0].Id == incoming.Incoming[0].Id,
            "Friend requests are private and retries preserve one relationship");

        var relationship = incoming.Incoming[0].Id;
        check(outgoing.Outgoing[0].HasAvatar && outgoing.Outgoing[0].AvatarRevision.HasValue &&
            incoming.Incoming[0].HasAvatar && incoming.Incoming[0].AvatarRevision.HasValue,
            "Both pending request rows carry their peer's avatar revision");
        check((await client.GetFriendAvatar(first, relationship, token)).AsSpan().SequenceEqual(pixels) &&
            (await client.GetFriendAvatar(second, relationship, token)).AsSpan().SequenceEqual(firstPixels) &&
            await client.GetFriendAvatar(other, relationship, token) is null,
            "A pending request grants avatar access to its participants only");
        var repeatedRequest = await client.SyncFriends(second, online, token);
        check(outgoing.RequestEvents.Length == 0 && (await client.SyncFriends(other, online, token)).RequestEvents.Length == 0 &&
            incoming.RequestEvents.SequenceEqual([new SocialFriendRequestEvent(relationship, "incoming", "First player")]) &&
            repeatedRequest.RequestEvents.SequenceEqual(incoming.RequestEvents),
            "Only the recipient receives a stable incoming friend request event from the first sync");
        try
        {
            await client.AcceptFriendRequest(first, relationship, token);
            check(false, "Only a request recipient can accept");
        }
        catch (SocialAccountException)
        {
            check(true, "Only a request recipient can accept");
        }

        await client.RemoveFriend(second, relationship, token);
        check((await client.SyncFriends(first, online, token)).RequestEvents.Length == 0 &&
            (await client.SyncFriends(second, online, token)).RequestEvents.Length == 0 &&
            await client.GetFriendAvatar(first, relationship, token) is null &&
            await client.GetFriendAvatar(second, relationship, token) is null,
            "Declining a request generates no alert and revokes access to both pending avatars");
        await client.SendFriendRequest(first, secondProfile.FriendCode, token);
        relationship = (await client.SyncFriends(second, online, token)).Incoming.Single().Id;

        var earlyActivity = new SocialPresence("playing", "Before acceptance", Guid.NewGuid());
        await client.SyncFriends(second, earlyActivity, token);
        var pending = await client.SyncFriends(first, online, token);
        check(pending.Friends.Length == 0 && pending.Events.Length == 0, "Pending requests keep game activity private");
        clock.Advance(TimeSpan.FromSeconds(1));
        await client.AcceptFriendRequest(second, relationship, token);
        var accepted = await client.SyncFriends(first, online, token);
        check(accepted.Friends.Length == 1 && accepted.Friends[0].Username == "Co-op player" &&
            accepted.Friends[0].Status == "playing" && accepted.Events.Length == 0,
            "An accepted friend can see current presence without an earlier launch event");
        check(accepted.RequestEvents.SequenceEqual([new SocialFriendRequestEvent(relationship, "accepted", "Co-op player")]) &&
            (await client.SyncFriends(second, earlyActivity, token)).RequestEvents.Length == 0,
            "Only the request sender receives an acceptance event");
        check((await client.GetFriendAvatar(first, relationship, token)).AsSpan().SequenceEqual(pixels),
            "Accepted friends continue to receive the friend's avatar");

        clock.Advance(TimeSpan.FromSeconds(1));
        var activity = new SocialPresence("playing", "Fixture Game", Guid.NewGuid());
        await client.SyncFriends(second, activity, token);
        var playing = await client.SyncFriends(first, online, token);
        await client.SyncFriends(second, activity, token);
        var repeated = await client.SyncFriends(first, online, token);
        check(playing.Friends[0].Game == "Fixture Game" && playing.Events.Length == 1 &&
            playing.Events[0].FriendId == relationship && repeated.Events.Length == 1 &&
            repeated.Events[0].Id == playing.Events[0].Id, "A play session has one stable notification identity");

        await client.SyncFriends(second, new SocialPresence("away"), token);
        check((await client.SyncFriends(first, online, token)).Friends[0].Status == "away",
            "Inactive friends appear away");
        clock.Advance(TimeSpan.FromSeconds(91));
        check((await client.SyncFriends(first, online, token)).Friends[0].Status == "offline",
            "Presence expires when the friend's launcher stops syncing");
        await client.SyncFriends(second, new SocialPresence("offline"), token);
        var hidden = await client.SyncFriends(first, online, token);
        check(hidden.Friends[0].Status == "offline" && hidden.Friends[0].Game is null && hidden.Events.Length == 0,
            "Turning off activity sharing hides presence and previous launch events");

        await client.RemoveFriend(first, relationship, token);
        await client.RemoveFriend(first, relationship, token);
        var removed = await client.SyncFriends(second, online, token);
        check(removed.Friends.Length == 0 && removed.Events.Length == 0 &&
            (await client.SyncFriends(first, online, token)).RequestEvents.Length == 0 &&
            await client.GetFriendAvatar(first, relationship, token) is null,
            "Removing a friend revokes reciprocal presence, avatar access, and future acceptance delivery");

        await client.SendFriendRequest(first, secondProfile.FriendCode, token);
        clock.Advance(TimeSpan.FromDays(7));
        second = await client.SignIn(secondOffer.Uin, token);
        var agedRequest = await client.SyncFriends(second, online, token);
        check(agedRequest.Incoming.Length == 1 && agedRequest.RequestEvents.Length == 0,
            "Pending requests remain available after their notification delivery window expires");

        var emojiName = string.Concat(Enumerable.Repeat("\U0001F680", 32));
        var roster = Enumerable.Range(0, 64).Select(index => new SocialFriend(Guid.NewGuid(), emojiName,
            $"L-{index:x32}", "offline", null, false, null)).ToArray();
        var requests = Enumerable.Range(0, 32).Select(index => new SocialFriendRequest(Guid.NewGuid(), emojiName,
            $"L-{index:x32}")).ToArray();
        var requestEvents = roster.Select(friend => new SocialFriendRequestEvent(friend.Id, "accepted", emojiName))
            .Concat(requests.Select(request => new SocialFriendRequestEvent(request.Id, "incoming", emojiName))).ToArray();
        var oversizedProfile = new SocialFriendsSnapshot(roster, requests, [], []) { RequestEvents = requestEvents };
        using var rosterClient = new SocialAccountsClient(new Uri("https://social.fixture/"), new FriendRosterFixture(oversizedProfile));
        var full = await rosterClient.SyncFriends(first, online, token);
        check(full.Friends.Length == roster.Length && full.RequestEvents.Length == requestEvents.Length,
            "A full Unicode friends list and its request events fit the dedicated response buffer");

        var legacyResponse = new
        {
            friends = Array.Empty<SocialFriend>(),
            incoming = new[] { new { Id = relationship, Username = "First player", firstProfile.FriendCode } },
            outgoing = Array.Empty<SocialFriendRequest>(),
            events = Array.Empty<SocialFriendActivity>()
        };
        using var legacyClient = new SocialAccountsClient(new Uri("https://social.fixture/"), new FriendRosterFixture(legacyResponse));
        var legacy = await legacyClient.SyncFriends(second, online, token);
        check(legacy.RequestEvents.Length == 0 && legacy.Incoming is [{ HasAvatar: false, AvatarRevision: null }],
            "Older friends responses default to no request events and no pending avatar metadata");
    }

    private sealed class FriendClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        internal void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class FriendRosterFixture(object snapshot) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(snapshot) });
    }

    private static async Task CheckAvatars(Action<bool, string> check)
    {
        using var fixture = new SocialAccountsFixture();
        var endpoint = new Uri("https://social.fixture/");
        using var client = new SocialAccountsClient(endpoint, fixture);
        var token = CancellationToken.None;
        var session = await client.Activate(await client.BeginEnrollment(token), token);
        var profile = await client.GetProfile(session, token);
        check(!profile.HasAvatar && await client.GetAvatar(session, token) is null, "A new profile has no avatar");

        var pixels = new byte[SocialAccountsClient.AvatarPixelBytes];
        Array.Fill(pixels, (byte)231);
        var updated = await client.SaveProfile(session, profile.Revision, "Player", "About me", token, new SocialAvatarUpdate(pixels));
        check(updated.HasAvatar && updated.Revision != profile.Revision && updated.Username == "Player" && updated.Bio == "About me",
            "Avatar and text edits share one profile revision");
        check((await client.GetAvatar(session, token)).AsSpan().SequenceEqual(pixels), "The avatar route returns every pixel");

        var requestCount = fixture.RequestCount;
        try
        {
            await client.SaveProfile(session, updated.Revision, "Player", "About me", token, new SocialAvatarUpdate(new byte[1]));
            check(false, "The client rejects incorrectly sized avatar uploads");
        }
        catch (ArgumentException)
        {
            check(fixture.RequestCount == requestCount, "The client rejects incorrectly sized avatar uploads before sending");
        }

        try
        {
            await client.SaveProfile(session, profile.Revision, "Stale", "Stale", token, new SocialAvatarUpdate(null));
            check(false, "A stale edit cannot remove an avatar");
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.PreconditionFailed)
        {
            check(true, "A stale edit cannot remove an avatar");
        }
        var textOnly = await client.SaveProfile(session, updated.Revision, "Player", "New bio", token);
        check(textOnly.HasAvatar && (await client.GetAvatar(session, token)).AsSpan().SequenceEqual(pixels),
            "Text-only edits preserve the avatar");

        var other = await client.Activate(await client.BeginEnrollment(token), token);
        check(await client.GetAvatar(other, token) is null, "Avatar retrieval is scoped to the signed-in account");
        var removed = await client.SaveProfile(session, textOnly.Revision, "Player", "New bio", token, new SocialAvatarUpdate(null));
        check(!removed.HasAvatar && removed.Revision != textOnly.Revision && await client.GetAvatar(session, token) is null,
            "An explicit avatar removal clears the image and updates the revision");
        await client.SignOut(session, token);
        try
        {
            await client.GetAvatar(session, token);
            check(false, "A revoked session cannot read an avatar");
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            check(true, "A revoked session cannot read an avatar");
        }

        await RejectAvatarResponse("image/png", SocialAccountsClient.AvatarPixelBytes, "Avatar reads require the expected media type");
        await RejectAvatarResponse("application/octet-stream", SocialAccountsClient.AvatarPixelBytes - 1, "Truncated avatars are rejected");
        await RejectAvatarResponse("application/octet-stream", SocialAccountsClient.AvatarPixelBytes + 1, "Oversized avatar bodies are rejected");

        async Task RejectAvatarResponse(string mediaType, int size, string message)
        {
            using var testClient = new SocialAccountsClient(endpoint, new AvatarResponseFixture(mediaType, size));
            try
            {
                await testClient.GetAvatar(other, token);
                check(false, message);
            }
            catch (InvalidDataException)
            {
                check(true, message);
            }
        }
    }

    private sealed class AvatarResponseFixture(string mediaType, int size) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = new StreamContent(new MemoryStream(new byte[size]));
            content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
            content.Headers.ContentLength = SocialAccountsClient.AvatarPixelBytes;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
