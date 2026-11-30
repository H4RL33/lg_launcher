using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal static class SocialAccountsClientTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        check(SocialAccountsClient.NormalizeUin("0027-4183-0049-5310") == "0027418300495310" &&
            SocialAccountsClient.NormalizeUin("0027418300495310") == "0027418300495310" &&
            SocialAccountsClient.NormalizeUin("0027 4183 0049 5310") == null &&
            SocialAccountsClient.NormalizeUin("００２７-４１８３-００４９-５３１０") == null,
            "Social sign-in preserves leading zeroes and accepts only the two ASCII formats");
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
        check(profile.FriendCode != offer.Uin && SocialAccountsClient.NormalizeUin(profile.FriendCode) == null,
            "The account has a separate shareable friend code");

        var edited = await client.SaveProfile(session, profile.Revision, "Cafe\u0301", new string('a', 300), token);
        check(edited.Username == "Café" && edited.Bio.Length == 300 && edited.Revision != profile.Revision,
            "Social profile changes normalize text and return a new revision");
        await Reject(() => client.SaveProfile(session, profile.Revision, "Stale", "", token),
            HttpStatusCode.PreconditionFailed, "Social profile saves reject a stale revision");
        await Reject(() => client.SaveProfile(session, edited.Revision, "Name", new string('a', 301), token),
            HttpStatusCode.UnprocessableEntity, "Social profile saves enforce the bio limit");
        await client.SignOut(session, token);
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
