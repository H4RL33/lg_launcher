using System.Buffers;
using System.Buffers.Binary;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LzmaNet;
using SharpCompress.Common;

namespace LGLauncher;

internal static class GameArchive
{
    private const int LegacyVersion = 1;
    private const int PermissionsVersion = 2;
    private const int ZoneIdentifierVersion = 3;
    private const int BufferSize = 128 * 1024;
    private const int ManifestLimit = 64 * 1024 * 1024;
    private const int EntryLimit = 250_000;
    private const string ManifestName = "loosey-archive.json";
    private const string GameRoot = "game";
    private const string ModsRoot = "managed-mods";
    private static readonly SemaphoreSlim Operation = new(1);
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³",
    };

    internal sealed record Entry(string Name, bool Directory, long Length, string? Digest,
        long Created, long Modified, long Accessed, FileAttributes Attributes,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AccessControl = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ZoneIdentifier = null);

    internal sealed record Manifest(int Version, ArchiveAlgorithm Algorithm, string Executable, List<Entry> Entries);

    internal sealed record CreatedArchive(long OriginalSize, string? AccessControlDigest, Manifest VerifiedManifest,
        GameArchiveIdentity Identity);

    public static async Task<CreatedArchive> CreateAsync(
        string source, string executableRelative, string archivePath, ArchiveAlgorithm algorithm,
        ArchiveEffort effort, string? modData, IProgress<int>? progress, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint = null, bool allowGameOwnerReplacement = false,
        int memoryMiB = GameArchiveCompression.DefaultMemoryMiB,
        IProgress<(long Written, long EstimatedTotal)>? frames = null)
    {
        CreatedArchive? result = null;
        await RunAsync(async () =>
        {
            if (checkpoint != null) await checkpoint(token);
            var roots = Roots(source, modData);
            var outputPath = Path.GetFullPath(archivePath);
            foreach (var root in roots.Values)
                RequireSeparate(root, outputPath);
            RequireNewPath(outputPath);

            var executable = GameRoot + "/" + executableRelative.Replace('\\', '/');
            ValidateName(executable);
            var entries = await ScanAsync(roots, token, checkpoint, allowGameOwnerReplacement);
            if (!entries.Any(entry => PathComparer.Equals(entry.Name, executable) && !entry.Directory))
                throw new InvalidDataException("The game executable is missing from the archive source.");

            progress?.Report(5);
            entries = await HashSourcesAsync(roots, entries, new ProgressRange(progress, 5, 29, entries), token, checkpoint);
            var metadataDigest = MetadataDigest(entries, token);
            var version = entries.Any(entry => entry.ZoneIdentifier != null) ? ZoneIdentifierVersion
                : metadataDigest != null ? PermissionsVersion : LegacyVersion;
            var manifest = new Manifest(version, algorithm, executable, entries);
            var metadataPath = Path.Combine(Path.GetDirectoryName(outputPath)!, $".loosey-archive-{Guid.NewGuid():N}.manifest");
            await using var metadata = new FileStream(metadataPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                BufferSize, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            await JsonSerializer.SerializeAsync(metadata, manifest, cancellationToken: token);
            if (metadata.Length > ManifestLimit)
                throw new InvalidDataException("The game archive metadata is too large.");
            metadata.Position = 0;

            var created = false;
            try
            {
                await using (var output = OpenFile(outputPath, FileMode.CreateNew, FileAccess.Write))
                {
                    created = true;
                    // Account for a PAX header, its metadata block and the entry header for each item.
                    static long TarBytes(long bytes) => 1536 + ((bytes + 511) / 512) * 512;
                    var compressionBytes = TarBytes(metadata.Length) + entries.Sum(entry => TarBytes(entry.Length)) + 1024;
                    frames?.Report((0, compressionBytes));
                    long compressed = 0;
                    var compressionPercent = 29;
                    await GameArchiveCompression.WriteAsync(output, algorithm, effort, async (stream, writeToken) =>
                    {
                        await using var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true);
                        await writer.WriteEntryAsync(MakeTarEntry(ManifestName, false, DateTime.UnixEpoch, metadata), writeToken);
                        foreach (var entry in entries)
                        {
                            writeToken.ThrowIfCancellationRequested();
                            var path = Resolve(roots, entry.Name);
                            EnsureRealPath(path);
                            await using var file = entry.Directory ? null : OpenFile(path, FileMode.Open, FileAccess.Read);
                            if (file != null)
                                GameArchiveFileSystem.ValidateFileHandle(path, file.SafeFileHandle, entry.Length);

                            var modified = new DateTime(Math.Max(DateTime.UnixEpoch.Ticks, entry.Modified), DateTimeKind.Utc);
                            var tarEntry = MakeTarEntry(entry.Name, entry.Directory, modified, file);
                            await writer.WriteEntryAsync(tarEntry, writeToken);
                        }
                    }, token, checkpoint ?? (_ => Task.CompletedTask), memoryMiB, frameBytes =>
                    {
                        compressed += frameBytes;
                        frames?.Report((compressed, compressionBytes));
                        var percent = 29 + (int)(44 * Math.Min(1, compressed / (double)compressionBytes));
                        if (percent == compressionPercent) return;
                        compressionPercent = percent;
                        progress?.Report(percent);
                    }, estimatedBytes: compressionBytes);
                    await output.FlushAsync(token);
                    output.Flush(flushToDisk: true);
                }

                progress?.Report(74);
                var identity = GameArchiveIdentity.Read(outputPath);
                var verified = await ReadAsync(outputPath, null, progress, 74, token, checkpoint: checkpoint,
                    decodeMemoryMiB: memoryMiB);
                if (GameArchiveIdentity.Read(outputPath) != identity || verified.Algorithm != algorithm ||
                    verified.Executable != executable || !verified.Entries.SequenceEqual(entries))
                    throw new InvalidDataException("The compressed archive does not match the installation that was read.");
                result = new(OriginalGameBytes(verified), metadataDigest, verified, identity);
            }
            catch
            {
                if (created)
                    File.Delete(outputPath);
                throw;
            }
        }, token);
        return result!;
    }

    public static async Task<long> ReadOriginalSizeAsync(string path, CancellationToken token)
    {
        long originalSize = 0;
        await RunAsync(async () =>
        {
            EnsureRealPath(path);
            await using var input = OpenFile(path, FileMode.Open, FileAccess.Read);
            await using var decoded = GameArchiveCompression.OpenReader(input, out var algorithm, token);
            using var boundedTar = new GameArchiveTarStream(decoded);
            using var reader = new TarReader(boundedTar, leaveOpen: true);
            originalSize = OriginalGameBytes(await ReadManifestAsync(reader, algorithm, token));
        }, token);
        return originalSize;
    }

    private static long OriginalGameBytes(Manifest manifest)
    {
        try
        {
            return manifest.Entries.Where(entry => entry.Name.StartsWith(GameRoot + "/", StringComparison.Ordinal))
                .Sum(entry => entry.Length);
        }
        catch (OverflowException error)
        {
            throw new InvalidDataException("The archive reports an invalid original size.", error);
        }
    }

    public static Task ExtractAsync(string archivePath, string destination, string? modDataDestination,
        IProgress<int>? progress, CancellationToken token, ArchiveAlgorithm? expectedAlgorithm = null,
        Func<CancellationToken, Task>? checkpoint = null, string? expectedAccessControlDigest = null,
        int decodeMemoryMiB = GameArchiveCompression.DefaultMemoryMiB) => RunAsync(async () =>
        {
            var sourcePath = Path.GetFullPath(archivePath);
            var roots = Roots(destination, modDataDestination);
            foreach (var root in roots.Values)
            {
                RequireSeparate(root, sourcePath);
                RequireNewPath(root);
            }

            await ReadAsync(sourcePath, roots, progress, 0, token, expectedAlgorithm, checkpoint, expectedAccessControlDigest,
                decodeMemoryMiB);
        }, token);

    public static Task ValidateSourceAsync(string source, CancellationToken token, Func<CancellationToken, Task>? checkpoint = null,
        bool allowGameOwnerReplacement = false) =>
        RunAsync(() => ScanAsync(Roots(source, null), token, checkpoint, allowGameOwnerReplacement), token);

    public static Task VerifySourceAsync(string archivePath, string source, string? modData, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint = null, bool allowGameOwnerReplacement = false) =>
        RunAsync(async () =>
        {
            var manifest = await ReadAsync(archivePath, null, null, 0, token, checkpoint: checkpoint);
            await VerifySourceAsync(manifest, source, modData, token, checkpoint, allowGameOwnerReplacement);
        }, token);

    internal static async Task VerifySourceAsync(Manifest manifest, string source, string? modData, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint, bool allowGameOwnerReplacement)
    {
        var roots = Roots(source, modData);
        var entries = await HashSourcesAsync(roots, await ScanAsync(roots, token, checkpoint, allowGameOwnerReplacement),
            null, token, checkpoint);
        var expected = manifest.Entries.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        if (entries.Count != expected.Count || entries.Any(entry =>
                !expected.TryGetValue(entry.Name, out var previous) || previous with { Accessed = entry.Accessed } != entry))
            throw new InvalidDataException("The installation changed while the archive was being created.");

        if (!OperatingSystem.IsWindows())
            return;

        // Sharing on the main stream does not prevent edits to its named streams during a hashing pause.
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            var path = Resolve(roots, entry.Name);
            EnsureRealPath(path);
            if (GameArchiveFileSystem.ReadZoneIdentifier(path) != entry.ZoneIdentifier)
                throw new InvalidDataException($"The installation's Windows download marker changed: {path}");
        }
    }

    private static async Task RunAsync(Func<Task> action, CancellationToken token)
    {
        await Operation.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await Task.Run(action, token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is SharpCompressException or LzmaException)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("The game archive codec could not process the compressed data.", error);
        }
        catch (Exception error) when (error is FormatException or OverflowException)
        {
            throw new InvalidDataException("The game archive contains invalid metadata.", error);
        }
        finally
        {
            Operation.Release();
        }
    }

    private static async Task<List<Entry>> ScanAsync(Dictionary<string, string> roots, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint, bool allowGameOwnerReplacement)
    {
        var entries = new List<Entry>();
        var pending = new Stack<(string Name, string Path)>(roots.Reverse().Select(root => (root.Key, root.Value)));
        var seen = new HashSet<string>(PathComparer);
        var remainingZoneIdentifierBytes = ManifestLimit;
        foreach (var root in roots.Values)
            EnsureRealPath(root);
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            if (checkpoint != null) await checkpoint(token);
            ValidateName(item.Name);
            if (!seen.Add(item.Name) || entries.Count >= EntryLimit)
                throw new InvalidDataException($"The archive contains too many paths or conflicting names: {item.Path}");

            var attributes = GameArchiveFileSystem.PortableAttributes(File.GetAttributes(item.Path));
            var directory = attributes.HasFlag(FileAttributes.Directory);
            var replaceOwner = allowGameOwnerReplacement &&
                (item.Name == GameRoot || item.Name.StartsWith(GameRoot + "/", StringComparison.Ordinal));
            var (access, zoneIdentifier) = GameArchiveFileSystem.ValidateSource(item.Path, directory, attributes, replaceOwner);
            remainingZoneIdentifierBytes -= zoneIdentifier?.Length ?? 0;
            if (remainingZoneIdentifierBytes < 0)
                throw new InvalidDataException("The game archive contains too much Windows download marker data.");
            if (roots.ContainsKey(item.Name) && !directory)
                throw new InvalidDataException($"The archive source is not a directory: {item.Path}");

            var length = directory ? 0 : new FileInfo(item.Path).Length;
            entries.Add(new Entry(item.Name, directory, length, null, File.GetCreationTimeUtc(item.Path).Ticks,
                File.GetLastWriteTimeUtc(item.Path).Ticks, File.GetLastAccessTimeUtc(item.Path).Ticks, attributes, access, zoneIdentifier));

            if (directory)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(item.Path))
                {
                    token.ThrowIfCancellationRequested();
                    if (checkpoint != null) await checkpoint(token);
                    var name = Path.GetFileName(child);
                    if (entries.Count + pending.Count >= EntryLimit)
                        throw new InvalidDataException($"The archive contains too many paths: {item.Path}");
                    pending.Push((item.Name + "/" + name, child));
                }
            }
        }
        return entries;
    }

    private static async Task<List<Entry>> HashSourcesAsync(Dictionary<string, string> roots, List<Entry> entries,
        ProgressRange? progress, CancellationToken token, Func<CancellationToken, Task>? checkpoint = null)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            for (var index = 0; index < entries.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (checkpoint != null) await checkpoint(token);
                var entry = entries[index];
                if (!entry.Directory)
                {
                    var path = Resolve(roots, entry.Name);
                    EnsureRealPath(path);
                    await using var input = OpenFile(path, FileMode.Open, FileAccess.Read);
                    GameArchiveFileSystem.ValidateFileHandle(path, input.SafeFileHandle, entry.Length);
                    var digest = await HashCopyAsync(input, null, buffer, entry.Length, progress, token, checkpoint);
                    entries[index] = entry with { Digest = digest };
                }
                progress?.Advance(0);
            }

            return entries;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<Manifest> ReadAsync(string archivePath, Dictionary<string, string>? roots,
        IProgress<int>? progress, int progressStart, CancellationToken token, ArchiveAlgorithm? expectedAlgorithm = null,
        Func<CancellationToken, Task>? checkpoint = null, string? expectedAccessControlDigest = null,
        int decodeMemoryMiB = GameArchiveCompression.DefaultMemoryMiB)
    {
        if (checkpoint != null) await checkpoint(token);
        EnsureRealPath(archivePath);
        await using var input = OpenFile(archivePath, FileMode.Open, FileAccess.Read);
        await using var decoded = GameArchiveCompression.OpenReader(input, out var algorithm, token, checkpoint, decodeMemoryMiB);
        if (expectedAlgorithm is { } expected && algorithm != expected)
            throw new InvalidDataException("The archive compression format does not match its library record.");
        using var boundedTar = new GameArchiveTarStream(decoded);
        using var reader = new TarReader(boundedTar, leaveOpen: true);
        var manifest = await ReadManifestAsync(reader, algorithm, token);
        if (roots != null && manifest.Entries.Any(entry => entry.Name == ModsRoot) && !roots.ContainsKey(ModsRoot))
            throw new InvalidDataException("The archive contains managed mods and needs a staging folder for them.");
        if (roots != null && !StringComparer.OrdinalIgnoreCase.Equals(
            MetadataDigest(manifest.Entries, token), expectedAccessControlDigest))
            throw new InvalidDataException("The archive's Windows metadata does not match the saved library record.");

        var directories = new List<(string Path, Entry Entry)>();
        var verificationProgress = new ProgressRange(progress, progressStart, 99, manifest.Entries);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            foreach (var entry in manifest.Entries)
            {
                boundedTar.ExpectEntry(entry.Length);
                var stored = await reader.GetNextEntryAsync(cancellationToken: token);
                var validType = entry.Directory ? TarEntryType.Directory : TarEntryType.RegularFile;
                var name = stored?.Name;
                if (entry.Directory && name?.EndsWith('/') == true)
                    name = name[..^1];
                if (stored == null || name != entry.Name || stored.EntryType != validType || stored.Length != entry.Length)
                    throw new InvalidDataException($"The archive entry does not match its manifest: {entry.Name}");

                var path = roots == null ? null : Resolve(roots, entry.Name);
                if (path != null)
                    RequireNewPath(path);

                if (entry.Directory)
                {
                    if (path != null)
                    {
                        Directory.CreateDirectory(path);
                        directories.Add((path, entry));
                    }
                }
                else
                {
                    await using (var target = path == null ? null : OpenFile(path, FileMode.CreateNew, FileAccess.Write))
                    {
                        var data = stored.DataStream;
                        var digest = await HashCopyAsync(data ?? Stream.Null, target, buffer, entry.Length,
                            verificationProgress, token);
                        if (!StringComparer.Ordinal.Equals(digest, entry.Digest))
                            throw new InvalidDataException($"The archive entry failed its SHA-256 check: {entry.Name}");
                        token.ThrowIfCancellationRequested();
                        target?.Flush(flushToDisk: true);
                    }
                    if (path != null)
                        RestoreMetadata(path, entry);
                }

                verificationProgress.Advance(0);
            }

            boundedTar.ExpectEntry();
            if (await reader.GetNextEntryAsync(cancellationToken: token) != null)
                throw new InvalidDataException("The archive contains files outside its manifest.");
            await ValidateTrailerAsync(decoded, buffer, token);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        for (var index = directories.Count - 1; index >= 0; index--)
            RestoreMetadata(directories[index].Path, directories[index].Entry);

        if (roots != null && expectedAccessControlDigest != null)
        {
            // Finish content verification first. Set parent permissions before their children's
            // so Windows can propagate inherited rules before individual DACLs are verified.
            foreach (var entry in manifest.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (checkpoint != null) await checkpoint(token);
                if (entry.AccessControl is { } access)
                    GameArchiveAccessControl.Restore(Resolve(roots, entry.Name), entry.Directory, access);
            }
        }

        progress?.Report(100);
        return manifest;
    }

    private static async Task<Manifest> ReadManifestAsync(TarReader reader, ArchiveAlgorithm algorithm, CancellationToken token)
    {
        var metadata = await reader.GetNextEntryAsync(cancellationToken: token);
        if (metadata == null || metadata.Name != ManifestName || metadata.EntryType != TarEntryType.RegularFile ||
            metadata.Length <= 0 || metadata.Length > ManifestLimit || metadata.DataStream == null)
            throw new InvalidDataException("This file does not contain a supported Loosey Launcher archive manifest.");

        Manifest? manifest;
        try
        {
            manifest = await JsonSerializer.DeserializeAsync<Manifest>(metadata.DataStream, cancellationToken: token);
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("The game archive manifest is damaged.", error);
        }

        if (manifest == null || manifest.Version is not (LegacyVersion or PermissionsVersion or ZoneIdentifierVersion) ||
            manifest.Algorithm != algorithm ||
            manifest.Entries == null || manifest.Entries.Count == 0 || manifest.Entries.Count > EntryLimit ||
            string.IsNullOrWhiteSpace(manifest.Executable))
            throw new InvalidDataException("The game archive uses an unsupported manifest version or algorithm.");

        ValidateName(manifest.Executable);
        if (!manifest.Executable.StartsWith(GameRoot + "/", StringComparison.Ordinal))
            throw new InvalidDataException("The archive executable is outside the game directory.");

        var seen = new Dictionary<string, Entry>(PathComparer);
        var hasAccessControl = false;
        var hasZoneIdentifier = false;
        foreach (var entry in manifest.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry == null || string.IsNullOrWhiteSpace(entry.Name))
                throw new InvalidDataException("The archive contains missing entry metadata.");
            ValidateName(entry.Name);

            var separator = entry.Name.LastIndexOf('/');
            var validParent = separator == -1
                ? entry.Directory && entry.Name is GameRoot or ModsRoot
                : seen.TryGetValue(entry.Name[..separator], out var parent) && parent.Directory &&
                  StringComparer.Ordinal.Equals(parent.Name, entry.Name[..separator]);
            if (!validParent || !seen.TryAdd(entry.Name, entry) || !ValidMetadata(entry))
                throw new InvalidDataException($"The archive contains invalid or conflicting entry metadata: {entry.Name}");

            if (entry.AccessControl is { } access)
            {
                if (manifest.Version < PermissionsVersion)
                    throw new InvalidDataException("An older game archive cannot contain explicit access permissions.");
                GameArchiveAccessControl.Validate(access, entry.Directory);
                hasAccessControl = true;
            }
            if (entry.ZoneIdentifier is { } zoneIdentifier)
            {
                if (manifest.Version != ZoneIdentifierVersion)
                    throw new InvalidDataException("An older game archive cannot contain a Windows download marker.");
                GameArchiveFileSystem.DecodeZoneIdentifier(zoneIdentifier);
                hasZoneIdentifier = true;
            }
        }

        if (manifest.Version == PermissionsVersion && !hasAccessControl)
            throw new InvalidDataException("The game archive is missing its access permissions.");
        if (manifest.Version == ZoneIdentifierVersion && !hasZoneIdentifier)
            throw new InvalidDataException("The game archive is missing its Windows download markers.");
        if (!seen.TryGetValue(manifest.Executable, out var executable) || executable.Directory)
            throw new InvalidDataException("The archive does not contain its recorded executable.");

        return manifest;
    }

    // The library stores this as AccessControlDigest. Keep the existing ACL records byte-for-byte compatible.
    private static string? MetadataDigest(List<Entry> entries, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var found = false;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.AccessControl is { } access)
            {
                found = true;
                hash.AppendData(entry.Directory ? "D"u8 : "F"u8);
                AppendField(hash, entry.Name);
                AppendField(hash, access);
            }
            if (entry.ZoneIdentifier is { } zoneIdentifier)
            {
                found = true;
                hash.AppendData(entry.Directory ? "d"u8 : "f"u8);
                AppendField(hash, entry.Name);
                AppendField(hash, zoneIdentifier);
            }
        }
        return found ? Convert.ToHexString(hash.GetHashAndReset()) : null;

        static void AppendField(IncrementalHash hash, string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            Span<byte> length = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
            hash.AppendData(length);
            hash.AppendData(bytes);
        }
    }

    private static bool ValidMetadata(Entry entry) =>
        ValidFileTime(entry.Created) && ValidFileTime(entry.Modified) && ValidFileTime(entry.Accessed) &&
        (entry.Attributes & ~GameArchiveFileSystem.SupportedAttributes) == 0 &&
        entry.Attributes.HasFlag(FileAttributes.Directory) == entry.Directory &&
        (entry.Directory
            ? entry.Length == 0 && entry.Digest == null
            : entry.Length >= 0 && entry.Digest?.Length == 64 && entry.Digest.All(Uri.IsHexDigit));

    private static bool ValidFileTime(long ticks) =>
        ticks >= DateTime.FromFileTimeUtc(0).Ticks && ticks <= DateTime.MaxValue.Ticks;

    private static async Task<string> HashCopyAsync(Stream input, Stream? output, byte[] buffer, long length,
        ProgressRange? progress, CancellationToken token, Func<CancellationToken, Task>? checkpoint = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long copied = 0;
        while (copied < length)
        {
            if (checkpoint != null) await checkpoint(token);
            var count = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length - copied)), token);
            if (count == 0)
                throw new InvalidDataException("The archive or installation file ended unexpectedly.");
            if (output != null)
                await output.WriteAsync(buffer.AsMemory(0, count), token);
            hash.AppendData(buffer, 0, count);
            copied += count;
            progress?.Bytes(count);
        }
        if (await input.ReadAsync(buffer.AsMemory(0, 1), token) != 0)
            throw new InvalidDataException("The archive or installation file changed length.");
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static async Task ValidateTrailerAsync(Stream input, byte[] buffer, CancellationToken token)
    {
        const int maximumPadding = 20 * 1024;
        var padding = 0;
        while (true)
        {
            var count = await input.ReadAsync(buffer.AsMemory(0, maximumPadding + 1), token);
            if (count == 0)
                return;
            padding += count;
            if (padding > maximumPadding || buffer.AsSpan(0, count).ContainsAnyExcept((byte)0))
                throw new InvalidDataException("The game archive contains unexpected trailing data.");
        }
    }

    private static void RestoreMetadata(string path, Entry entry)
    {
        if (entry.ZoneIdentifier is { } zoneIdentifier)
            GameArchiveFileSystem.RestoreZoneIdentifier(path, zoneIdentifier);
        var created = new DateTime(entry.Created, DateTimeKind.Utc);
        var modified = new DateTime(entry.Modified, DateTimeKind.Utc);
        var accessed = new DateTime(entry.Accessed, DateTimeKind.Utc);
        if (entry.Directory)
        {
            Directory.SetCreationTimeUtc(path, created);
            Directory.SetLastWriteTimeUtc(path, modified);
            Directory.SetLastAccessTimeUtc(path, accessed);
        }
        else
        {
            File.SetCreationTimeUtc(path, created);
            File.SetLastWriteTimeUtc(path, modified);
            File.SetLastAccessTimeUtc(path, accessed);
        }
        var attributes = entry.Attributes & ~FileAttributes.Directory;
        File.SetAttributes(path, attributes == 0 ? FileAttributes.Normal : attributes);
        FileSystemInfo restored = entry.Directory ? new DirectoryInfo(path) : new FileInfo(path);
        if (entry.Directory && restored.LastAccessTimeUtc != accessed)
        {
            // A watcher can enumerate a freshly created directory between metadata writes.
            Directory.SetLastAccessTimeUtc(path, accessed);
            restored.Refresh();
        }
        if (restored.CreationTimeUtc != created || restored.LastWriteTimeUtc != modified ||
            GameArchiveFileSystem.PortableAttributes(restored.Attributes) != entry.Attributes)
            throw new IOException($"The destination could not preserve the archived timestamps or attributes: {path}");
        if (restored.LastAccessTimeUtc != accessed)
            throw new IOException($"The destination could not preserve the archived access time: {path}");
    }

    private static PaxTarEntry MakeTarEntry(string name, bool directory, DateTime modified, Stream? stream)
    {
        var entry = new PaxTarEntry(directory ? TarEntryType.Directory : TarEntryType.RegularFile, name)
        {
            UserName = "loosey",
            GroupName = "loosey",
            ModificationTime = modified
        };
        if (stream != null)
            entry.DataStream = stream;
        return entry;
    }

    private static Dictionary<string, string> Roots(string game, string? mods)
    {
        var roots = new Dictionary<string, string>(StringComparer.Ordinal) { [GameRoot] = FullPath(game) };
        if (mods != null)
        {
            var modRoot = FullPath(mods);
            RequireSeparate(roots[GameRoot], modRoot);
            roots[ModsRoot] = modRoot;
        }
        return roots;
    }

    private static string Resolve(Dictionary<string, string> roots, string name)
    {
        var separator = name.IndexOf('/');
        var prefix = separator < 0 ? name : name[..separator];
        if (!roots.TryGetValue(prefix, out var root))
            throw new InvalidDataException($"The archive contains an unexpected root: {name}");
        if (separator < 0)
            return root;
        var path = Path.GetFullPath(Path.Combine(root, name[(separator + 1)..]));
        if (!Within(path, root) || PathComparer.Equals(path, root))
            throw new InvalidDataException($"The archive contains an unsafe path: {name}");
        return path;
    }

    private static void ValidateName(string name)
    {
        if (name.Length > 32_767)
            throw new InvalidDataException("The archive contains a path that is too long.");

        foreach (var part in name.Split('/'))
        {
            var basename = part.Split('.', 2)[0].TrimEnd(' ');
            if (part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') || ReservedNames.Contains(basename) ||
                part.Any(character => character < ' ' || "<>:\"\\|?*".Contains(character)))
                throw new InvalidDataException($"The archive contains an unsafe Windows path: {name}");
        }
    }

    private static void RequireSeparate(string first, string second)
    {
        if (Within(first, second) || Within(second, first))
            throw new IOException($"Archive paths overlap: {first} and {second}");
    }

    private static bool Within(string path, string parent) => PathComparer.Equals(path, parent) ||
        path.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static void RequireNewPath(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent == null)
            throw new IOException($"A new archive path needs a parent directory: {path}");
        EnsureRealPath(parent);
        if (Path.Exists(path))
            throw new IOException($"The archive destination already exists: {path}");
    }

    private static void EnsureRealPath(string path)
    {
        for (string? current = FullPath(path); current != null; current = Path.GetDirectoryName(current))
        {
            if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException($"Archive paths cannot contain a reparse point: {current}");
        }
    }

    private static FileStream OpenFile(string path, FileMode mode, FileAccess access) =>
        new(path, mode, access, access == FileAccess.Read ? FileShare.Read : FileShare.None, BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    private sealed class ProgressRange(IProgress<int>? progress, int from, int to, List<Entry> entries)
    {
        private readonly double total = Math.Max(1, entries.Sum(entry => (double)entry.Length + 1));
        private double completed;
        private int last = from - 1;

        public void Advance(long length) => Bytes(length + 1);

        public void Bytes(long length)
        {
            completed += length;
            var value = Math.Min(to, from + (int)((to - from) * (completed / total)));
            if (value > last)
            {
                progress?.Report(value);
                last = value;
            }
        }
    }
}
