using System.Globalization;
using System.Security.Cryptography;

namespace LGLauncher;

internal sealed class GameAssetCleanup
{
    private readonly LibraryStore _store;
    private readonly ArtworkOptimizer _optimizer;
    private readonly string _root;
    private readonly HashSet<string> _managed = new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTime _started = DateTime.UtcNow;
    private readonly HashSet<int> _knownSteam = [];
    private readonly SemaphoreSlim _worker = new(1);
    private readonly Dictionary<string, (long Size, long Stamp, string Hash)> _digests = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _media = [];
    private HashSet<string> _backdrops = [];
    private HashSet<int> _steam = [];
    private bool _checkBackup;
    private bool _initialized;
    private bool _paused;
    private CancellationTokenSource? _pending;

    internal GameAssetCleanup(LibraryStore store, ArtworkOptimizer optimizer)
    {
        _store = store;
        _optimizer = optimizer;
        _root = Path.GetDirectoryName(store.ArtworkDirectory)!;
        // Snapshot pre-existing imports before the first editor opens. Later imports become
        // candidates only after a successful save, so a concurrent save cannot erase staged files.
        try
        {
            if (ArtworkOptimizer.RegularDirectory(store.ArtworkDirectory))
                Collect(Path.Combine(store.ArtworkDirectory, "custom"), name => store.CustomArtworkPath(Path.GetFileNameWithoutExtension(name)));
            Collect(Path.Combine(_root, "music"), store.ThemeMusicPath);
        }
        catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { }

        void Collect(string directory, Func<string, string?> resolve)
        {
            if (!ArtworkOptimizer.RegularDirectory(directory)) return;
            foreach (var path in Directory.EnumerateFiles(directory))
                if (StringComparer.OrdinalIgnoreCase.Equals(path, resolve(Path.GetFileName(path)))) _managed.Add(path);
        }
    }

    private IEnumerable<string> Media(IEnumerable<Game> games)
    {
        foreach (var game in games)
        {
            if (_store.CustomArtworkPath(game.CustomArtworkId) is { } backdrop) yield return backdrop;
            if (_store.CustomArtworkPath(game.CustomPortraitId) is { } portrait) yield return portrait;
            if (_store.CustomArtworkPath(game.CustomLogoId) is { } logo) yield return logo;
            if (_store.CustomArtworkPath(game.CustomIconId) is { } icon) yield return icon;
            if (_store.ThemeMusicPath(game.ThemeMusicFile) is { } music) yield return music;
        }
    }

    internal Task Saved(Library library)
    {
        var media = Media(library.Games).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var backdrops = library.Games.Select(game => _store.CustomArtworkPath(game.CustomArtworkId))
            .OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var steam = library.Games.Select(game => game.SteamId).Where(id => id > 0).ToHashSet();
        var changed = !_media.SetEquals(media) || !_steam.SetEquals(steam) || !_backdrops.SetEquals(backdrops);
        if (_initialized && !changed && !_checkBackup) return Task.CompletedTask;
        _checkBackup = changed || !_initialized;
        _initialized = true;
        _managed.UnionWith(media);
        _knownSteam.UnionWith(steam);
        _media = media;
        _steam = steam;
        _backdrops = backdrops;
        return Schedule();
    }

    internal void SetPaused(bool paused)
    {
        if (_paused == paused) return;
        _paused = paused;
        if (paused) _pending?.Cancel();
        else _ = Schedule();
    }

    internal Task Schedule()
    {
        if (!_initialized || _paused) return Task.CompletedTask;
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = new CancellationTokenSource();
        var token = _pending.Token;
        var candidates = _managed.Except(_media, StringComparer.OrdinalIgnoreCase).ToArray();
        var steam = _steam;
        var retired = _knownSteam.Except(steam).ToHashSet();
        var backdrops = _backdrops;
        return Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token);
                await _worker.WaitAsync(token);
                try
                {
                    if (candidates.Length > 0)
                    {
                        var backup = new LibraryStore(_root).ReadRecoveryCopy();
                        var protectedFiles = Media(backup.Games ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        foreach (var path in candidates)
                        {
                            token.ThrowIfCancellationRequested();
                            if (!protectedFiles.Contains(path)) TryDelete(path);
                        }
                    }
                    token.ThrowIfCancellationRequested();
                    _optimizer.RemoveUnusedDownloads(steam, retired, _started, token);
                    PruneDepth(steam, backdrops, token);
                }
                finally { _worker.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { }
        });
    }

    private void TryDelete(string path)
    {
        try { if (RegularFile(path)) File.Delete(path); }
        catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { }
    }

    private bool RegularFile(string path) =>
        (Path.GetDirectoryName(path) == Path.Combine(_root, "music") || ArtworkOptimizer.RegularDirectory(_store.ArtworkDirectory)) &&
        ArtworkOptimizer.RegularDirectory(Path.GetDirectoryName(path)!) &&
        File.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private void PruneDepth(HashSet<int> steam, HashSet<string> backdrops, CancellationToken token)
    {
        var directory = Path.Combine(_store.ArtworkDirectory, "depth");
        var maps = Path.Combine(directory, "maps-v1");
        if (!ArtworkOptimizer.RegularDirectory(_store.ArtworkDirectory) ||
            !ArtworkOptimizer.RegularDirectory(directory) || !ArtworkOptimizer.RegularDirectory(maps)) return;
        var unused = Directory.EnumerateFiles(maps).Where(path =>
            (path.EndsWith(".depth", StringComparison.OrdinalIgnoreCase) ||
             path.EndsWith(ArtworkDepthCache.Extension, StringComparison.OrdinalIgnoreCase)) &&
            Path.GetFileNameWithoutExtension(path) is { Length: 64 } name && name.All(Uri.IsHexDigit))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(backdrops, StringComparer.OrdinalIgnoreCase);
        foreach (var id in steam)
        {
            var file = id.ToString(CultureInfo.InvariantCulture) + ".jpg";
            sources.Add(Path.Combine(_store.ArtworkDirectory, "backdrops", file));
            sources.Add(Path.Combine(_store.ArtworkDirectory, file));
        }
        foreach (var path in sources)
        {
            if (unused.Count == 0) return;
            token.ThrowIfCancellationRequested();
            if (!RegularFile(path)) continue;
            var file = new FileInfo(path);
            if (!_digests.TryGetValue(path, out var entry) || entry.Stamp != file.LastWriteTimeUtc.Ticks || entry.Size != file.Length)
            {
                using var input = File.OpenRead(path);
                entry = (file.Length, file.LastWriteTimeUtc.Ticks, Convert.ToHexString(SHA256.HashData(input)));
                _digests[path] = entry;
            }
            unused.Remove(Path.Combine(maps, entry.Hash + ".depth"));
            unused.Remove(Path.Combine(maps, entry.Hash + ArtworkDepthCache.Extension));
        }
        foreach (var path in unused)
        {
            token.ThrowIfCancellationRequested();
            TryDelete(path);
        }
    }
}
