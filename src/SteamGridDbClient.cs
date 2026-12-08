#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal enum SteamGridDbKind { Portrait, Backdrop, Logo, Icon }

internal sealed record SteamGridDbGame(int Id, string Name);

internal sealed record SteamGridDbArtwork(int Id, int Score, int Width, int Height, Uri Image, Uri Thumbnail, string? Author);

internal sealed class SteamGridDbClient(HttpClient http)
{
    private static readonly Uri Api = new("https://www.steamgriddb.com/api/v2/");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal const string KeyPage = "https://www.steamgriddb.com/profile/preferences/api";

    internal async Task<SteamGridDbGame[]> SearchAsync(string title, string key, CancellationToken token)
    {
        var games = await GetAsync<SteamGridDbGame>("search/autocomplete/" + Uri.EscapeDataString(title), key, token);
        return games.Where(game => game is { Id: > 0 } && !String.IsNullOrWhiteSpace(game.Name)).Take(30).ToArray();
    }

    internal async Task<SteamGridDbArtwork[]> ArtworkAsync(SteamGridDbKind kind, int gameId, bool useSteamId, string key,
        CancellationToken token)
    {
        var endpoint = kind switch
        {
            SteamGridDbKind.Portrait => "grids",
            SteamGridDbKind.Backdrop => "heroes",
            SteamGridDbKind.Icon => "icons",
            _ => "logos"
        };
        var platform = useSteamId ? "steam" : "game";
        var path = $"{endpoint}/{platform}/{gameId.ToString(CultureInfo.InvariantCulture)}?types=static&nsfw=false&epilepsy=false";
        var results = await GetAsync<ArtworkResponse>(path, key, token);
        var artwork = new List<SteamGridDbArtwork>();
        foreach (var result in results)
        {
            if (result is not { Id: > 0, Width: > 0, Height: > 0 } || result.Nsfw || result.Epilepsy ||
                (kind == SteamGridDbKind.Portrait && result.Width >= result.Height) ||
                (kind == SteamGridDbKind.Icon && result.Width != result.Height) ||
                !TryImageUri(result.Url, out var image) || !TryImageUri(result.Thumb, out var thumbnail))
                continue;

            artwork.Add(new(result.Id, result.Score, result.Width, result.Height, image, thumbnail, result.Author?.Name));
        }
        return OrderArtwork(artwork.DistinctBy(item => item.Id), largest: false);
    }

    internal static SteamGridDbArtwork[] OrderArtwork(IEnumerable<SteamGridDbArtwork> artwork, bool largest) =>
        (largest ? artwork.OrderByDescending(item => (long)item.Width * item.Height).ThenByDescending(item => item.Score)
            : artwork.OrderByDescending(item => item.Score))
        .ThenBy(item => item.Id).ToArray();

    internal async Task CopyImageAsync(Uri image, Stream destination, int maxBytes, CancellationToken token)
    {
        if (!IsImageUri(image)) throw new InvalidDataException("SteamGridDB returned an invalid artwork address.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(25));
        using var reply = await http.GetAsync(image, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        reply.EnsureSuccessStatusCode();
        await CopyLimited(reply.Content, destination, maxBytes, timeout.Token);
    }

    private async Task<T[]> GetAsync<T>(string path, string key, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var reply = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (reply.StatusCode == HttpStatusCode.NotFound) return [];
        if (reply.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new InvalidDataException("SteamGridDB rejected the API key. Update it in Storage → Artwork.");
        if (reply.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidDataException("SteamGridDB is receiving too many requests. Try again shortly.");
        reply.EnsureSuccessStatusCode();

        using var content = new MemoryStream();
        await CopyLimited(reply.Content, content, 8 * 1024 * 1024, timeout.Token);
        content.Position = 0;
        try
        {
            var result = await JsonSerializer.DeserializeAsync<ApiResponse<T>>(content, Json, timeout.Token);
            if (result is { Success: true, Data: { } data }) return data;
            throw new InvalidDataException("SteamGridDB did not return artwork results.");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("SteamGridDB returned an unreadable response.", error);
        }
    }

    private static async Task CopyLimited(HttpContent content, Stream destination, int limit, CancellationToken token)
    {
        if (content.Headers.ContentLength > limit) throw new InvalidDataException("The SteamGridDB download is too large.");
        await using var input = await content.ReadAsStreamAsync(token);
        var buffer = new byte[32 * 1024];
        var remaining = limit;
        int read;
        while ((read = await input.ReadAsync(buffer.AsMemory(), token)) > 0)
        {
            remaining -= read;
            if (remaining < 0) throw new InvalidDataException("The SteamGridDB download is too large.");
            await destination.WriteAsync(buffer.AsMemory(0, read), token);
        }
    }

    private static bool TryImageUri(string? value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && IsImageUri(parsed))
        {
            uri = parsed;
            return true;
        }
        uri = Api;
        return false;
    }

    private static bool IsImageUri(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        (uri.Host is "cdn.steamgriddb.com" or "cdn2.steamgriddb.com" ||
            (uri.Host == "s3.amazonaws.com" && uri.AbsolutePath.StartsWith("/steamgriddb/", StringComparison.Ordinal)));

    private sealed record ApiResponse<T>(bool Success, T[]? Data);

    private sealed record ArtworkResponse(int Id, int Score, int Width, int Height, string? Url, string? Thumb,
        bool Nsfw, bool Epilepsy, ArtworkAuthor? Author);

    private sealed record ArtworkAuthor(string? Name);
}
