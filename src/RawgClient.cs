#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LGLauncher;

internal enum RawgMode { Disabled, Fallback, Preferred }

[DataContract]
internal sealed record RawgMetadata(
    [property: DataMember] int Id,
    [property: DataMember] string Title,
    [property: DataMember] string Name,
    [property: DataMember] List<string> Genres,
    [property: DataMember] List<string> Tags,
    [property: DataMember(EmitDefaultValue = false)] RawgDetails? Details = null);

[DataContract]
internal sealed record RawgDetails(
    [property: DataMember] DateTime? Released,
    [property: DataMember] List<string> Developers,
    [property: DataMember] List<string> Publishers);

internal sealed class RawgClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Page(GameResult[]? Results);
    private sealed record Term(string? Name, string? Language);
    private sealed record GameResult(int Id, string? Name, string? Released, Term[]? Genres, Term[]? Tags);
    private sealed record DetailsResult(int Id, string? Released, bool Tba, Term[]? Developers, Term[]? Publishers);
    internal sealed record Match(RawgMetadata Metadata, string? Released);

    internal async Task ValidateAsync(string key, CancellationToken token) =>
        _ = await SearchPage("page_size=1", key, token);

    internal async Task<Match[]> SearchAsync(string title, string key, CancellationToken token)
    {
        if (String.IsNullOrWhiteSpace(title) || title.Length > 256) return [];
        var games = await SearchPage("page_size=40&search=" + Uri.EscapeDataString(title.Trim()), key, token);
        return games.Where(game => game is { Id: > 0 } && !String.IsNullOrWhiteSpace(game.Name))
            .OrderByDescending(game => String.Equals(game.Name!.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase))
            .DistinctBy(game => game.Id)
            .Select(game => new Match(new RawgMetadata(game.Id, title, game.Name!, Names(game.Genres), Names(game.Tags)), game.Released))
            .ToArray();
    }

    internal async Task<RawgMetadata> WithDetailsAsync(RawgMetadata match, string key, CancellationToken token)
    {
        var result = await Request<DetailsResult>("/" + match.Id.ToString(CultureInfo.InvariantCulture) + "?", key, token);
        if (result.Id != match.Id) throw new InvalidDataException("RAWG returned a different game.");
        DateTime? released = !result.Tba && DateTime.TryParseExact(result.Released, "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
        return match with { Details = new RawgDetails(released, Names(result.Developers), Names(result.Publishers)) };
    }

    internal static RawgMetadata? ExactMatch(IEnumerable<Match> matches, string title)
    {
        var exact = matches.Where(match => String.Equals(match.Metadata.Name.Trim(), title.Trim(),
            StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return exact.Length == 1 ? exact[0].Metadata : null;
    }

    private static List<string> Names(Term[]? terms) => (terms ?? [])
        .Where(term => term != null && (term.Language is null or "eng" or "en") && !String.IsNullOrWhiteSpace(term.Name))
        .Select(term => term.Name!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private async Task<GameResult[]> SearchPage(string query, string key, CancellationToken token) =>
        (await Request<Page>("?" + query + "&", key, token)).Results ?? throw new InvalidDataException("Missing RAWG results.");

    private async Task<T> Request<T>(string path, string key, CancellationToken token) where T : class
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        // RAWG requires a query key. Never surface the request URI or response body in errors.
        var url = "https://api.rawg.io/api/games" + path + "key=" + Uri.EscapeDataString(key);
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("RAWG request failed.", null, response.StatusCode);
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, timeout.Token);
        var content = await response.Content.ReadAsByteArrayAsync(timeout.Token);
        return JsonSerializer.Deserialize<T>(content, Json) ?? throw new InvalidDataException("Missing RAWG response.");
    }
}
