using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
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
