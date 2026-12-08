using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LGLauncher;

internal static class CommunityClientTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        var transport = new Fixture();
        using var client = new SocialAccountsClient(new Uri("https://example.test/social/"), transport);
        var session = new SocialSession { AccessToken = new string('a', 64), ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
        var submitted = await client.CommunityCommand<CommunitySubmission>(session, "catalogue",
            new { action = "submit", title = "Fixture game" }, CancellationToken.None);
        check(submitted.SubmissionId == Fixture.Submission, "The community client accepts an authenticated catalogue submission");
        await client.CommunityCommand<CommunityAcknowledgement>(session, "reviews",
            new { action = "sync", gameId = Fixture.Submission, seconds = 100L }, CancellationToken.None);
        check(transport.SyncRequests == 1, "Review playtime sync accepts an empty acknowledgement over the authenticated service");
        try
        {
            await client.CommunityCommand<CommunityProfileResult>(session, "posts", new { action = "profile" }, CancellationToken.None);
            check(false, "An unavailable hosted community route reports its service error");
        }
        catch (SocialAccountException error)
        {
            check(error.IsUnknownRoute, "The community client distinguishes an undeployed route from a missing post or player");
        }
    }

    private sealed class Fixture : HttpMessageHandler
    {
        internal static readonly Guid Submission = new("002bfd2f-d28c-4d66-85bb-43f6ea875bf3");
        internal int SyncRequests { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Method != HttpMethod.Post || request.Headers.Authorization?.Scheme != "Bearer" || request.Content == null)
                throw new InvalidOperationException("Missing authenticated community command.");

            var json = await request.Content.ReadAsStringAsync(token);
            if (request.RequestUri?.AbsolutePath == "/social/v1/community/catalogue" && json.Contains("Fixture game", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Created)
                {
                    Content = new StringContent($$"""{"submissionId":"{{Submission}}"}""")
                };
            if (request.RequestUri?.AbsolutePath == "/social/v1/community/reviews" && json.Contains("seconds\":100", StringComparison.Ordinal))
            {
                SyncRequests++;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (request.RequestUri?.AbsolutePath == "/social/v1/community/posts")
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("""{"code":"unknown_route"}""", System.Text.Encoding.UTF8, "application/json")
                };
            throw new InvalidOperationException("Unexpected community fixture request.");
        }
    }
}
