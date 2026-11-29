#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LGLauncher;

internal enum LauncherNotificationKind
{
    Transfer,
    Discovery,
    Update,
    Rss
}

internal sealed record LauncherNotification(LauncherNotificationKind Kind, string Key, string Title, string Detail,
    string? Target = null, DateTimeOffset Created = default, bool Read = false);

internal sealed class LauncherNotifications
{
    private const int HistoryLimit = 100;
    private const int SeenLimit = 2048;
    private const long MaximumFileBytes = 8 * 1024 * 1024;
    private static readonly Regex Words = new(@"[\p{L}\p{M}\p{N}]+", RegexOptions.NonBacktracking);
    private readonly string _path;
    private State _state;

    private sealed record State(LauncherNotification[] Items, string[] Seen, Dictionary<Guid, string[]> ObservedRss);

    internal LauncherNotifications(string path)
    {
        _path = path;
        _state = Read(path);
    }

    internal IReadOnlyList<LauncherNotification> Items => _state.Items;

    internal string[]? ObservedRss(Guid feed) => _state.ObservedRss.GetValueOrDefault(feed);

    internal List<LauncherNotification> Add(IEnumerable<LauncherNotification> candidates, Guid? feed = null,
        string[]? observed = null)
    {
        var seen = _state.Seen.ToHashSet(StringComparer.Ordinal);
        var created = DateTimeOffset.UtcNow;
        var added = candidates.Where(item => seen.Add(item.Key)).Take(HistoryLimit)
            .Select(item => item with
            {
                Created = created,
                Title = Limit(item.Title, 256),
                Detail = Limit(item.Detail, 512),
                Target = item.Target is { Length: <= 4096 } ? item.Target : null
            }).ToList();
        var feeds = _state.ObservedRss;
        if (feed is { } id && observed != null &&
            (!feeds.TryGetValue(id, out var previous) || !previous.SequenceEqual(observed)))
            feeds = new(feeds) { [id] = observed };
        if (added.Count == 0 && ReferenceEquals(feeds, _state.ObservedRss)) return added;

        var items = added.Concat(_state.Items).Take(HistoryLimit).ToArray();
        var keys = added.Select(item => item.Key).Concat(_state.Seen).Take(SeenLimit).ToArray();
        Save(new(items, keys, feeds));
        return added;
    }

    internal void MarkRead(string? key = null)
    {
        if (!_state.Items.Any(item => !item.Read && (key == null || item.Key == key))) return;
        Save(_state with
        {
            Items = _state.Items.Select(item => key == null || item.Key == key ? item with { Read = true } : item).ToArray()
        });
    }

    internal static string Key(LauncherNotificationKind kind, params string?[] parts) =>
        kind + ":" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)));

    internal static string[] MatchGameTitles(string text, IEnumerable<string> titles)
    {
        var normalized = NormalizeWords(text);
        var body = " " + normalized + " ";
        var capitalizedWords = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => Char.IsUpper(word[0])).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return titles.Where(title =>
        {
            var phrase = NormalizeWords(title);
            if (phrase.Length < 3) return false;
            // Capitalization helps distinguish one-word titles from ordinary words in the article.
            return phrase.Contains(' ')
                ? body.Contains(" " + phrase + " ", StringComparison.OrdinalIgnoreCase)
                : capitalizedWords.Contains(phrase);
        }).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string NormalizeWords(string value) =>
        String.Join(" ", Words.Matches(value.Normalize(NormalizationForm.FormKC)).Select(word => word.Value));

    private static string Limit(string value, int limit) =>
        value.Length <= limit ? value : value[..(limit - (Char.IsHighSurrogate(value[limit - 1]) ? 1 : 0))];

    private static State Read(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length <= MaximumFileBytes && JsonSerializer.Deserialize<State>(stream) is { } saved &&
                saved.Items != null && saved.Seen != null)
            {
                var items = saved.Items.Where(item => item != null && !String.IsNullOrWhiteSpace(item.Key))
                    .Take(HistoryLimit).ToArray();
                var keys = items.Select(item => item.Key).Concat(saved.Seen).Where(key => !String.IsNullOrWhiteSpace(key))
                    .Distinct(StringComparer.Ordinal).Take(SeenLimit).ToArray();
                return new(items, keys, saved.ObservedRss ?? []);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new([], [], []);
    }

    private void Save(State next)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, next);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
            _state = next;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
