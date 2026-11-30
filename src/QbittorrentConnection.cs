#nullable enable

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal enum QbittorrentConnectionStatus
{
    Connected,
    InvalidAddress,
    MissingCredentials,
    AuthenticationFailed,
    AuthenticationDisabled,
    Redirected,
    UnexpectedResponse,
    ConnectionFailed,
    TimedOut
}

internal sealed record QbittorrentConnectionResult(
    QbittorrentConnectionStatus Status, Version? ApplicationVersion = null, Version? WebApiVersion = null);

internal static class QbittorrentConnection
{
    private const int MaximumResponseBytes = 1024;

    internal static Uri? ParseAddress(string? address)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            return null;

        var canSendCredentials = uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback);
        if (!canSendCredentials) return null;
        return uri.AbsolutePath.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");
    }

    internal static async Task<QbittorrentConnectionResult> CheckAsync(string? address, string? username, string? password,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (ParseAddress(address) is not { } endpoint) return new(QbittorrentConnectionStatus.InvalidAddress);
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return new(QbittorrentConnectionStatus.MissingCredentials);

        var cookies = new CookieContainer();
        using var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            CookieContainer = cookies,
            UseProxy = !endpoint.IsLoopback
        })
        {
            BaseAddress = endpoint,
            MaxResponseContentBufferSize = MaximumResponseBytes,
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.Referrer = endpoint;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var token = deadline.Token;
        var issuedCookie = false;
        try
        {
            var versionAddress = new Uri(endpoint, "api/v2/app/version");
            using (var anonymous = await client.GetAsync(versionAddress, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false))
            {
                if (anonymous.IsSuccessStatusCode) return new(QbittorrentConnectionStatus.AuthenticationDisabled);
                var anonymousFailure = Failure(anonymous);
                if (anonymousFailure != QbittorrentConnectionStatus.AuthenticationFailed)
                    return new(anonymousFailure ?? QbittorrentConnectionStatus.UnexpectedResponse);
            }

            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = username,
                ["password"] = password
            });
            using var signIn = new HttpRequestMessage(HttpMethod.Post, "api/v2/auth/login") { Content = form };
            // A session can be issued in the headers before the server finishes its response body.
            using var login = await client.SendAsync(signIn, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            issuedCookie = login.Headers.Contains("Set-Cookie") && cookies.GetCookies(versionAddress).Count > 0;
            if (Failure(login) is { } loginFailure) return new(loginFailure);
            if (!issuedCookie) return new(QbittorrentConnectionStatus.AuthenticationFailed);
            if (login.StatusCode == HttpStatusCode.OK)
            {
                await login.Content.LoadIntoBufferAsync(MaximumResponseBytes, token).ConfigureAwait(false);
                if (await ReadText(login, token).ConfigureAwait(false) != "Ok.")
                    return new(QbittorrentConnectionStatus.AuthenticationFailed);
            }
            else if (login.StatusCode != HttpStatusCode.NoContent)
                return new(QbittorrentConnectionStatus.UnexpectedResponse);

            using var application = await client.GetAsync(versionAddress, token).ConfigureAwait(false);
            if (Failure(application) is { } applicationFailure) return new(applicationFailure);
            var versionText = await ReadText(application, token).ConfigureAwait(false);
            if (versionText.StartsWith('v')) versionText = versionText[1..];
            if (!Version.TryParse(versionText, out var version)) return new(QbittorrentConnectionStatus.UnexpectedResponse);

            using var webApi = await client.GetAsync("api/v2/app/webapiVersion", token).ConfigureAwait(false);
            if (Failure(webApi) is { } webApiFailure) return new(webApiFailure);
            var apiText = await ReadText(webApi, token).ConfigureAwait(false);
            return Version.TryParse(apiText, out var apiVersion)
                ? new(QbittorrentConnectionStatus.Connected, version, apiVersion)
                : new(QbittorrentConnectionStatus.UnexpectedResponse);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(QbittorrentConnectionStatus.TimedOut);
        }
        catch (HttpRequestException)
        {
            return new(QbittorrentConnectionStatus.ConnectionFailed);
        }
        finally
        {
            if (issuedCookie) await EndSession(client).ConfigureAwait(false);
        }
    }

    private static async Task<string> ReadText(HttpResponseMessage response, CancellationToken token) =>
        Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false)).Trim();

    private static QbittorrentConnectionStatus? Failure(HttpResponseMessage response) => response.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => QbittorrentConnectionStatus.AuthenticationFailed,
        >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => QbittorrentConnectionStatus.Redirected,
        _ => response.IsSuccessStatusCode ? null : QbittorrentConnectionStatus.UnexpectedResponse
    };

    private static async Task EndSession(HttpClient client)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            using var logout = await client.PostAsync("api/v2/auth/logout", null, deadline.Token).ConfigureAwait(false);
        }
        catch (HttpRequestException) { }
        catch (OperationCanceledException) { }
    }
}
