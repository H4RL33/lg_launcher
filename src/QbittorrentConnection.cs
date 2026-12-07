#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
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
        using var client = CreateClient(endpoint, cookies, MaximumResponseBytes, Timeout.InfiniteTimeSpan);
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

            using var form = Credentials(username, password);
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

    internal static HttpClient CreateClient(Uri endpoint, CookieContainer cookies, int responseLimit, TimeSpan timeout)
    {
        var client = new HttpClient(new HttpClientHandler
        {
            AllowAutoRedirect = false,
            CookieContainer = cookies,
            UseProxy = !endpoint.IsLoopback
        })
        {
            BaseAddress = endpoint,
            MaxResponseContentBufferSize = responseLimit,
            Timeout = timeout
        };
        client.DefaultRequestHeaders.Referrer = endpoint;
        return client;
    }

    internal static FormUrlEncodedContent Credentials(string username, string password) => new(new Dictionary<string, string>
    {
        ["username"] = username,
        ["password"] = password
    });

    internal static async Task<string> ReadText(HttpResponseMessage response, CancellationToken token) =>
        Encoding.ASCII.GetString(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false)).Trim();

    private static QbittorrentConnectionStatus? Failure(HttpResponseMessage response) => response.StatusCode switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => QbittorrentConnectionStatus.AuthenticationFailed,
        >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest => QbittorrentConnectionStatus.Redirected,
        _ => response.IsSuccessStatusCode ? null : QbittorrentConnectionStatus.UnexpectedResponse
    };

    internal static async Task EndSession(HttpClient client)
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

internal sealed record QbittorrentTorrent(
    [property: JsonPropertyName("hash")] string Hash,
    [property: JsonPropertyName("tags")] string? Tags,
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("save_path")] string? SavePath,
    [property: JsonPropertyName("content_path")] string? ContentPath,
    [property: JsonPropertyName("state")] string? State,
    [property: JsonPropertyName("progress")] double Progress,
    [property: JsonPropertyName("total_size")] long TotalSize,
    [property: JsonPropertyName("dlspeed")] long DownloadRate,
    [property: JsonPropertyName("upspeed")] long UploadRate,
    [property: JsonPropertyName("ratio")] double Ratio,
    [property: JsonPropertyName("num_seeds")] int ConnectedSeeds,
    [property: JsonPropertyName("num_leechs")] int ConnectedPeers,
    [property: JsonPropertyName("num_complete")] int TotalSeeds,
    [property: JsonPropertyName("num_incomplete")] int TotalPeers)
{
    internal bool HasTag(string tag) => Tags?.Split(',', StringSplitOptions.TrimEntries).Contains(tag, StringComparer.Ordinal) == true;
}

internal sealed class QbittorrentRequestRejectedException(string message) : IOException(message);

internal sealed class QbittorrentTransferSession : IAsyncDisposable
{
    private const int MaximumResponseBytes = 4 * 1024 * 1024;
    private readonly HttpClient _client;

    private QbittorrentTransferSession(HttpClient client) => _client = client;

    internal static async Task<QbittorrentTransferSession> ConnectAsync(Uri endpoint, string username, string password,
        CancellationToken token)
    {
        var cookies = new CookieContainer();
        var client = QbittorrentConnection.CreateClient(endpoint, cookies, MaximumResponseBytes, TimeSpan.FromSeconds(10));
        var issuedCookie = false;
        try
        {
            using var form = QbittorrentConnection.Credentials(username, password);
            using var response = await client.PostAsync("api/v2/auth/login", form, token).ConfigureAwait(false);
            issuedCookie = response.Headers.Contains("Set-Cookie") && cookies.GetCookies(new Uri(endpoint, "api/v2/torrents/info")).Count > 0;
            var signedIn = response.StatusCode == HttpStatusCode.NoContent ||
                response.StatusCode == HttpStatusCode.OK && await QbittorrentConnection.ReadText(response, token).ConfigureAwait(false) == "Ok.";
            if (!signedIn || !issuedCookie) throw new IOException("qBittorrent rejected the saved sign-in.");
            return new(client);
        }
        catch
        {
            if (issuedCookie) await QbittorrentConnection.EndSession(client).ConfigureAwait(false);
            client.Dispose();
            throw;
        }
    }

    internal Task<QbittorrentTorrent[]> GetAsync(string[] hashes, CancellationToken token)
    {
        if (hashes.Length == 0 || hashes.Any(hash => !IsHash(hash)))
            throw new ArgumentException("qBittorrent requires explicit torrent hashes.", nameof(hashes));

        return ReadAsync<QbittorrentTorrent[]>("info?hashes=" + Uri.EscapeDataString(String.Join('|', hashes)), token);
    }

    internal static bool IsHash(string? hash) => hash is { Length: 40 or 64 } && hash.All(Uri.IsHexDigit);

    internal async Task EnsureCategoryAsync(string category, CancellationToken token)
    {
        if (category.Length == 0) return;
        var categories = await ReadAsync<Dictionary<string, JsonElement>>("categories", token).ConfigureAwait(false);
        if (categories.ContainsKey(category)) return;

        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["category"] = category, ["savePath"] = "" });
        using var response = await _client.PostAsync("api/v2/torrents/createCategory", content, token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return;
        if (response.StatusCode == HttpStatusCode.Conflict &&
            (await ReadAsync<Dictionary<string, JsonElement>>("categories", token).ConfigureAwait(false)).ContainsKey(category)) return;
        throw new IOException($"qBittorrent could not create category “{category}” (HTTP {(int)response.StatusCode}).");
    }

    internal async Task AddAsync(string? magnet, byte[]? descriptor, string savePath, string category,
        string ownershipTag, bool stopped, CancellationToken token, bool legacy = false)
    {
        using var content = new MultipartFormDataContent();
        if (descriptor != null) content.Add(new ByteArrayContent(descriptor), "torrents", "download.torrent");
        else content.Add(new StringContent(magnet ?? throw new ArgumentNullException(nameof(magnet))), "urls");
        content.Add(new StringContent(savePath), "savepath");
        content.Add(new StringContent("false"), "autoTMM");
        content.Add(new StringContent("false"), "useDownloadPath");
        content.Add(new StringContent("Original"), "contentLayout");
        content.Add(new StringContent(ownershipTag), "tags");
        content.Add(new StringContent(stopped ? "true" : "false"), legacy ? "paused" : "stopped");
        if (category.Length != 0) content.Add(new StringContent(category), "category");
        using var response = await _client.PostAsync("api/v2/torrents/add", content, token).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            if (body.Trim() == "Ok.") return;
            if (body.Trim() != "Fails.")
            {
                var result = JsonSerializer.Deserialize<QbittorrentAddResult>(body);
                if (result is { FailureCount: 0 } && (result.SuccessCount > 0 || result.PendingCount > 0)) return;
                if (result is not { FailureCount: > 0 })
                    throw new IOException("The WebUI responded without confirming the torrent submission.");
            }
        }
        else if ((int)response.StatusCode >= 500)
        {
            throw new IOException($"qBittorrent could not confirm the torrent (HTTP {(int)response.StatusCode}).");
        }

        var reason = category.Length == 0 ? "" : $" Check that category “{category}” is available.";
        throw new QbittorrentRequestRejectedException($"qBittorrent rejected the torrent (HTTP {(int)response.StatusCode}).{reason}");
    }

    internal async Task CommandAsync(string command, string hash, bool? deleteFiles, CancellationToken token)
    {
        if (!IsHash(hash)) throw new ArgumentException("Invalid qBittorrent hash.", nameof(hash));
        var fields = new Dictionary<string, string> { ["hashes"] = hash };
        if (deleteFiles.HasValue) fields["deleteFiles"] = deleteFiles.Value ? "true" : "false";
        using var content = new FormUrlEncodedContent(fields);
        using var response = await _client.PostAsync("api/v2/torrents/" + command, content, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"qBittorrent could not {command} the torrent (HTTP {(int)response.StatusCode}).");
    }

    private async Task<T> ReadAsync<T>(string request, CancellationToken token)
    {
        using var response = await _client.GetAsync("api/v2/torrents/" + request, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new IOException($"qBittorrent rejected the transfer request (HTTP {(int)response.StatusCode}).");
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new IOException("qBittorrent returned an empty transfer response.");
    }

    public async ValueTask DisposeAsync()
    {
        await QbittorrentConnection.EndSession(_client).ConfigureAwait(false);
        _client.Dispose();
    }

    private sealed record QbittorrentAddResult(
        [property: JsonPropertyName("success_count")] int SuccessCount,
        [property: JsonPropertyName("failure_count")] int FailureCount,
        [property: JsonPropertyName("pending_count")] int PendingCount);
}
