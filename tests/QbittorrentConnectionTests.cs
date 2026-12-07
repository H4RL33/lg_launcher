using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal static class QbittorrentConnectionTests
{
    internal static async Task Run(Action<bool, string> check)
    {
        check(QbittorrentConnection.ParseAddress("http://127.0.0.1:8080/proxy")?.AbsoluteUri ==
            "http://127.0.0.1:8080/proxy/" &&
            QbittorrentConnection.ParseAddress("http://[::1]:8080/") is { IsLoopback: true } &&
            QbittorrentConnection.ParseAddress("https://nas.example.net/qbt/")?.AbsolutePath == "/qbt/",
            "qBittorrent accepts loopback and HTTPS addresses with an optional proxy path");
        check(QbittorrentConnection.ParseAddress("http://192.168.1.2:8080") == null &&
            QbittorrentConnection.ParseAddress("https://user:pass@nas.example.net") == null &&
            QbittorrentConnection.ParseAddress("https://nas.example.net/?next=other") == null &&
            QbittorrentConnection.ParseAddress("https://nas.example.net/#section") == null,
            "qBittorrent rejects insecure remote addresses and URLs carrying credentials, queries, or fragments");

        foreach (var login in new[] { new Response("204 No Content", "", "Set-Cookie: QBT_SID_fixture=session; Path=/\r\n"),
            new Response("200 OK", "Ok.", "Set-Cookie: SID=session; Path=/\r\n") })
        {
            var requests = await Exchange(new Route[]
            {
                new("POST", "/proxy/api/v2/auth/login", login),
                new("GET", "/proxy/api/v2/app/version", new Response("200 OK", "v5.3.0", ContentType: "text/plain; charset=unknown-fixture")),
                new("GET", "/proxy/api/v2/app/webapiVersion", new Response("200 OK", "2.16.2")),
                new("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
            }, result => check(result is { Status: QbittorrentConnectionStatus.Connected } &&
                result.ApplicationVersion == new Version(5, 3, 0) && result.WebApiVersion == new Version(2, 16, 2),
                "qBittorrent reports the versions from an authenticated session"));
            check(requests[0].Body.Length == 0 && requests[0].Cookie.Length == 0 &&
                requests[1].Body == "username=fixture%2Btester&password=p%40ss+word%26" &&
                requests.TrueForAll(request => request.Referer == requests[0].Referer) &&
                requests[0].Referer.EndsWith("/proxy/", StringComparison.Ordinal) &&
                requests.GetRange(2, 3).TrueForAll(request => request.Cookie.EndsWith("=session", StringComparison.Ordinal)),
                "qBittorrent forwards encoded credentials once and reuses the server's cookie through logout");
        }

        foreach (var login in new[]
        {
            new Response("200 OK", "Fails."), new Response("401 Unauthorized", ""),
            new Response("403 Forbidden", ""), new Response("204 No Content", "")
        })
        {
            await Exchange(new[] { new Route("POST", "/proxy/api/v2/auth/login", login) },
                result => check(result.Status == QbittorrentConnectionStatus.AuthenticationFailed,
                    "qBittorrent surfaces rejected sign-in without repeating credentials"));
        }

        await Exchange(Array.Empty<Route>(),
            result => check(result.Status == QbittorrentConnectionStatus.AuthenticationDisabled,
                "qBittorrent sends no credentials when the WebUI allows anonymous access"),
            anonymousResponse: new Response("200 OK", "v5.3.0"));

        await Exchange(new[]
        {
            new Route("POST", "/proxy/api/v2/auth/login", new Response("200 OK", "Proxy error", "Set-Cookie: ProxyAffinity=fake; Path=/\r\n")),
            new Route("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
        }, result => check(result.Status == QbittorrentConnectionStatus.AuthenticationFailed,
            "qBittorrent does not accept an arbitrary 200 login response with a proxy cookie"));

        await Exchange(new[]
        {
            new Route("POST", "/proxy/api/v2/auth/login", new Response("204 No Content", "", "Set-Cookie: ProxyAffinity=fake; Path=/\r\n")),
            new Route("GET", "/proxy/api/v2/app/version", new Response("403 Forbidden", "")),
            new Route("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
        }, result => check(result.Status == QbittorrentConnectionStatus.AuthenticationFailed,
            "qBittorrent reports failure when the issued cookie cannot read the protected version"));

        await Exchange(new[] { new Route("POST", "/proxy/api/v2/auth/login",
            new Response("307 Temporary Redirect", "", "Location: /credential-target\r\n")) },
            result => check(result.Status == QbittorrentConnectionStatus.Redirected,
                "qBittorrent refuses to follow a redirect during sign-in"));

        await Exchange(new[]
        {
            new Route("POST", "/proxy/api/v2/auth/login", new Response("204 No Content", "", "Set-Cookie: SID=session; Path=/\r\n")),
            new Route("GET", "/proxy/api/v2/app/version", new Response("200 OK", "<html>Not qBittorrent</html>")),
            new Route("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
        }, result => check(result.Status == QbittorrentConnectionStatus.UnexpectedResponse,
            "qBittorrent rejects a non-version response and still ends the session"));

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        try
        {
            await QbittorrentConnection.CheckAsync("http://127.0.0.1:1/", "fixture", "secret", canceled.Token);
            check(false, "A canceled qBittorrent connection check throws");
        }
        catch (OperationCanceledException)
        {
            check(true, "A canceled qBittorrent check preserves caller cancellation");
        }
        await VerifyCancellationAfterLogin(check);
        await VerifyTransferRequests(check);
        await VerifyCategoryCreation(check);
    }

    private static async Task VerifyTransferRequests(Action<bool, string> check)
    {
        const string hash = "1234567890123456789012345678901234567890";
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/proxy/");
        var serve = Serve(server, new Route[]
        {
            new("POST", "/proxy/api/v2/auth/login", new Response("200 OK", "Ok.", "Set-Cookie: SID=session; Path=/\r\n")),
            new("GET", "/proxy/api/v2/torrents/categories", new Response("200 OK", "{\"existing\":{\"savePath\":\"/other\"}}")),
            new("POST", "/proxy/api/v2/torrents/add", new Response("200 OK", "Ok.")),
            new("POST", "/proxy/api/v2/torrents/add", new Response("200 OK",
                $"{{\"success_count\":1,\"failure_count\":0,\"pending_count\":0,\"added_torrent_ids\":[\"{hash}\"]}}")),
            new("GET", $"/proxy/api/v2/torrents/info?hashes={hash}",
                new Response("200 OK", $"[{{\"hash\":\"{hash}\",\"tags\":\"launcher-fixture\",\"content_path\":\"/games/demo\"}}]")),
            new("POST", "/proxy/api/v2/torrents/stop", new Response("200 OK", "")),
            new("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
        }, deadline.Token);
        await using (var session = await QbittorrentTransferSession.ConnectAsync(address, "tester", "secret", deadline.Token))
        {
            await session.EnsureCategoryAsync("existing", deadline.Token);
            await session.AddAsync("magnet:?xt=urn:btih:" + hash, null, "/games", "existing", "launcher-fixture", true, deadline.Token);
            await session.AddAsync(null, "test descriptor"u8.ToArray(), "/games", "", "launcher-fixture", false, deadline.Token);
            var torrents = await session.GetAsync([hash], deadline.Token);
            check(torrents.Length == 1 && torrents[0].HasTag("launcher-fixture") && torrents[0].ContentPath == "/games/demo",
                "qBittorrent reads launcher ownership and the server content path");
            await session.CommandAsync("stop", hash, null, deadline.Token);
        }
        var requests = await serve;
        check(requests[2].Body.Contains("name=savepath\r\n\r\n/games", StringComparison.Ordinal) &&
            requests[2].Body.Contains("name=autoTMM\r\n\r\nfalse", StringComparison.Ordinal) &&
            requests[2].Body.Contains("name=category\r\n\r\nexisting", StringComparison.Ordinal) &&
            requests[2].Body.Contains("name=stopped\r\n\r\ntrue", StringComparison.Ordinal) &&
            requests[3].Body.Contains("name=torrents; filename=download.torrent", StringComparison.Ordinal) &&
            requests[3].Body.Contains("\r\n\r\ntest descriptor\r\n", StringComparison.Ordinal) &&
            requests[5].Body == $"hashes={hash}",
            "qBittorrent reuses categories, disables automatic moves, and controls only the requested hash");
    }

    private static async Task VerifyCategoryCreation(Action<bool, string> check)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var address = new Uri($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/proxy/");
        var serve = Serve(server, new Route[]
        {
            new("POST", "/proxy/api/v2/auth/login", new Response("200 OK", "Ok.", "Set-Cookie: SID=session; Path=/\r\n")),
            new("GET", "/proxy/api/v2/torrents/categories", new Response("200 OK", "{}")),
            new("POST", "/proxy/api/v2/torrents/createCategory", new Response("200 OK", "")),
            new("GET", "/proxy/api/v2/torrents/categories", new Response("200 OK", "{}")),
            new("POST", "/proxy/api/v2/torrents/createCategory", new Response("409 Conflict", "")),
            new("GET", "/proxy/api/v2/torrents/categories", new Response("200 OK", "{}")),
            new("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
        }, deadline.Token);
        await using (var session = await QbittorrentTransferSession.ConnectAsync(address, "tester", "secret", deadline.Token))
        {
            await session.EnsureCategoryAsync("Loosey Launcher", deadline.Token);
            try
            {
                await session.EnsureCategoryAsync("Invalid", deadline.Token);
                check(false, "qBittorrent accepted a failed category creation.");
            }
            catch (IOException error)
            {
                check(error.Message.Contains("Invalid", StringComparison.Ordinal) && error.Message.Contains("409", StringComparison.Ordinal),
                    "qBittorrent surfaces the rejected category and WebUI response status");
            }
        }
        var requests = await serve;
        check(requests[2].Body == "category=Loosey+Launcher&savePath=",
            "qBittorrent creates a missing category without changing another category's settings");
    }

    private static async Task VerifyCancellationAfterLogin(Action<bool, string> check)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/proxy";
        var serve = Serve(server, new Route[]
        {
            AnonymousProbe(),
            new("POST", "/proxy/api/v2/auth/login", new Response("204 No Content", "", "Set-Cookie: SID=session; Path=/\r\n")),
            new("GET", "/proxy/api/v2/app/version", null, canceled.Cancel),
            new("POST", "/proxy/api/v2/auth/logout", new Response("204 No Content", ""))
        }, deadline.Token);
        try
        {
            await QbittorrentConnection.CheckAsync(address, "fixture", "secret", canceled.Token);
            check(false, "Closing a qBittorrent connection check cancels the active request");
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested && !deadline.IsCancellationRequested)
        {
            var requests = await serve;
            check(requests[^1].Cookie == "SID=session", "A qBittorrent check canceled after login still logs out the issued session");
        }
    }

    private static async Task<List<Request>> Exchange(Route[] routes, Action<QbittorrentConnectionResult> verify,
        Response anonymousResponse = null)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var address = $"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/proxy";
        var serve = Serve(server, [AnonymousProbe(anonymousResponse), .. routes], deadline.Token);
        var result = await QbittorrentConnection.CheckAsync(address, "fixture+tester", "p@ss word&", deadline.Token);
        verify(result);
        return await serve;
    }

    private static Route AnonymousProbe(Response response = null) =>
        new("GET", "/proxy/api/v2/app/version", response ?? new Response("403 Forbidden", ""));

    private static async Task<List<Request>> Serve(TcpListener server, Route[] routes, CancellationToken token)
    {
        var requests = new List<Request>();
        foreach (var route in routes)
        {
            using var client = await server.AcceptTcpClientAsync(token);
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            var line = await reader.ReadLineAsync(token);
            if (line != $"{route.Method} {route.Path} HTTP/1.1")
                throw new InvalidOperationException("Unexpected qBittorrent request target.");
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            while (await reader.ReadLineAsync(token) is { Length: > 0 } header)
            {
                var split = header.IndexOf(':');
                headers[header[..split]] = header[(split + 1)..].Trim();
            }
            var length = int.TryParse(headers.GetValueOrDefault("Content-Length"), out var size) ? size : 0;
            var body = new char[length];
            if (length > 0 && await reader.ReadBlockAsync(body, token) != length)
                throw new EndOfStreamException("The qBittorrent request ended before its complete body.");
            requests.Add(new Request(headers.GetValueOrDefault("Referer", ""), headers.GetValueOrDefault("Cookie", ""), new String(body)));

            if (route.Cancel is { } cancel)
            {
                cancel();
                continue;
            }
            var (status, payload, extra, contentType) = route.Response;
            var bytes = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\n{extra}Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n{payload}");
            await stream.WriteAsync(bytes, token);
        }
        return requests;
    }

    private sealed record Request(string Referer, string Cookie, string Body);
    private sealed record Response(string Status, string Body, string Headers = "", string ContentType = "text/plain");
    private sealed record Route(string Method, string Path, Response Response, Action Cancel = null);
}
