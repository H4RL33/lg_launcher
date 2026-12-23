using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace LGLauncher;

internal static class GameArchiveFiles
{
    internal static bool Contains(string folder, string path)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return target.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            target.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Overlaps(string first, string second) => Contains(first, second) || Contains(second, first);

    internal static void CheckAncestors(string path)
    {
        for (var current = new DirectoryInfo(path); current != null; current = current.Parent)
        {
            if (current.Exists && (current.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Folder links are unsupported: " + current.FullName);
        }
    }

    internal static void CopyDirectory(string source, string destination, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint = null, bool allowGameOwnerReplacement = false,
        Action<int>? reportBytes = null)
    {
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("The staging directory already exists.");
        var permissions = new List<(string Path, bool Directory, string Access)>();
        Copy(new DirectoryInfo(source), destination);
        foreach (var (path, directory, access) in permissions)
        {
            token.ThrowIfCancellationRequested();
            checkpoint?.Invoke(token).GetAwaiter().GetResult();
            GameArchiveAccessControl.Restore(path, directory, access);
        }

        void Copy(DirectoryInfo directory, string target)
        {
            token.ThrowIfCancellationRequested();
            checkpoint?.Invoke(token).GetAwaiter().GetResult();
            CheckEntry(directory);
            CollectPermissions(directory.FullName, target, directory: true);
            var directoryZone = GameArchiveFileSystem.ReadZoneIdentifier(directory.FullName);
            Directory.CreateDirectory(target);
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                checkpoint?.Invoke(token).GetAwaiter().GetResult();
                CheckEntry(item);
                var path = Path.Combine(target, item.Name);
                if (item is DirectoryInfo child)
                {
                    Copy(child, path);
                }
                else
                {
                    CollectPermissions(item.FullName, path, directory: false);
                    var fileZone = GameArchiveFileSystem.ReadZoneIdentifier(item.FullName);
                    using var input = File.OpenRead(item.FullName);
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    if (checkpoint == null && reportBytes == null) input.CopyToAsync(output, token).GetAwaiter().GetResult();
                    else ProcessFileChunksAsync(input, output.WriteAsync, checkpoint, token, reportBytes).GetAwaiter().GetResult();
                    output.Dispose();
                    if (fileZone != null)
                        GameArchiveFileSystem.RestoreZoneIdentifier(path, fileZone);
                    File.SetCreationTimeUtc(path, item.CreationTimeUtc);
                    File.SetLastWriteTimeUtc(path, item.LastWriteTimeUtc);
                    File.SetLastAccessTimeUtc(path, item.LastAccessTimeUtc);
                    File.SetAttributes(path, GameArchiveFileSystem.PortableAttributes(item.Attributes));
                }
            }
            if (directoryZone != null)
                GameArchiveFileSystem.RestoreZoneIdentifier(target, directoryZone);
            Directory.SetCreationTimeUtc(target, directory.CreationTimeUtc);
            Directory.SetLastWriteTimeUtc(target, directory.LastWriteTimeUtc);
            Directory.SetLastAccessTimeUtc(target, directory.LastAccessTimeUtc);
            File.SetAttributes(target, GameArchiveFileSystem.PortableAttributes(directory.Attributes));
        }

        void CollectPermissions(string sourcePath, string targetPath, bool directory)
        {
            if (GameArchiveAccessControl.ReadSource(sourcePath, directory, allowGameOwnerReplacement) is { } access)
                permissions.Add((targetPath, directory, access));
        }
    }

    internal static async Task<string> SnapshotAsync(string root, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint = null, bool allowGameOwnerReplacement = false,
        Action<int>? reportBytes = null)
    {
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var windowsPaths = OperatingSystem.IsWindows() ? new List<string>() : null;
        await AppendDirectory(new DirectoryInfo(root)).ConfigureAwait(false);
        if (windowsPaths != null)
        {
            foreach (var path in windowsPaths)
            {
                token.ThrowIfCancellationRequested();
                if (GameArchiveFileSystem.ReadZoneIdentifier(path) is { } zoneIdentifier)
                {
                    fingerprint.AppendData("\0Zone.Identifier\0"u8);
                    fingerprint.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        Path = Path.GetRelativePath(root, path),
                        ZoneIdentifier = zoneIdentifier
                    }));
                }
            }
        }
        return Convert.ToHexString(fingerprint.GetHashAndReset());

        async Task AppendDirectory(DirectoryInfo directory)
        {
            token.ThrowIfCancellationRequested();
            if (checkpoint != null) await checkpoint(token).ConfigureAwait(false);
            CheckEntry(directory);
            AppendInfo(directory);
            foreach (var item in directory.EnumerateFileSystemInfos().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                if (checkpoint != null) await checkpoint(token).ConfigureAwait(false);
                CheckEntry(item);
                if (item is DirectoryInfo child)
                {
                    await AppendDirectory(child).ConfigureAwait(false);
                }
                else
                {
                    AppendInfo(item);
                    using var input = File.OpenRead(item.FullName);
                    if (checkpoint == null && reportBytes == null)
                    {
                        fingerprint.AppendData(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                    }
                    else
                    {
                        using var fileHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                        await ProcessFileChunksAsync(input, (chunk, _) =>
                        {
                            fileHash.AppendData(chunk.Span);
                            return ValueTask.CompletedTask;
                        }, checkpoint, token, reportBytes).ConfigureAwait(false);
                        fingerprint.AppendData(fileHash.GetHashAndReset());
                    }
                }
            }
        }

        void AppendInfo(FileSystemInfo item)
        {
            windowsPaths?.Add(item.FullName);
            fingerprint.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
            {
                Path = Path.GetRelativePath(root, item.FullName),
                Attributes = GameArchiveFileSystem.PortableAttributes(item.Attributes),
                item.CreationTimeUtc,
                item.LastWriteTimeUtc,
                AccessControl = GameArchiveAccessControl.ReadSource(item.FullName, item is DirectoryInfo, allowGameOwnerReplacement)
            }));
        }
    }

    private static async Task ProcessFileChunksAsync(Stream input, Func<ReadOnlyMemory<byte>, CancellationToken, ValueTask> process,
        Func<CancellationToken, Task>? checkpoint, CancellationToken token, Action<int>? reportBytes)
    {
        const int bufferSize = 128 * 1024;
        var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
        try
        {
            while (true)
            {
                if (checkpoint != null) await checkpoint(token).ConfigureAwait(false);
                var read = await input.ReadAsync(buffer.AsMemory(0, bufferSize), token).ConfigureAwait(false);
                if (read == 0) return;
                await process(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                reportBytes?.Invoke(read);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private static void CheckEntry(FileSystemInfo item)
    {
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Links are unsupported: " + item.FullName);
    }

    internal static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path)) return;
        var directory = new DirectoryInfo(path);
        CheckEntry(directory);
        foreach (var item in directory.EnumerateFileSystemInfos())
        {
            CheckEntry(item);
            if (item is DirectoryInfo child)
            {
                DeleteDirectory(child.FullName);
            }
            else
            {
                if ((item.Attributes & FileAttributes.ReadOnly) != 0)
                    item.Attributes &= ~FileAttributes.ReadOnly;
                item.Delete();
            }
        }
        if ((directory.Attributes & FileAttributes.ReadOnly) != 0)
            directory.Attributes &= ~FileAttributes.ReadOnly;
        directory.Delete();
    }
}
