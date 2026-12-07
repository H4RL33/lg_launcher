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

    internal static void CopyDirectory(string source, string destination, CancellationToken token)
    {
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("The staging directory already exists.");
        Copy(new DirectoryInfo(source), destination);

        void Copy(DirectoryInfo directory, string target)
        {
            token.ThrowIfCancellationRequested();
            CheckEntry(directory);
            Directory.CreateDirectory(target);
            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                CheckEntry(item);
                var path = Path.Combine(target, item.Name);
                if (item is DirectoryInfo child)
                {
                    Copy(child, path);
                }
                else
                {
                    using var input = File.OpenRead(item.FullName);
                    using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    input.CopyToAsync(output, token).GetAwaiter().GetResult();
                    output.Dispose();
                    File.SetCreationTimeUtc(path, item.CreationTimeUtc);
                    File.SetLastWriteTimeUtc(path, item.LastWriteTimeUtc);
                    File.SetLastAccessTimeUtc(path, item.LastAccessTimeUtc);
                    File.SetAttributes(path, item.Attributes);
                }
            }
            Directory.SetCreationTimeUtc(target, directory.CreationTimeUtc);
            Directory.SetLastWriteTimeUtc(target, directory.LastWriteTimeUtc);
            Directory.SetLastAccessTimeUtc(target, directory.LastAccessTimeUtc);
            File.SetAttributes(target, directory.Attributes);
        }
    }

    internal static async Task<string> SnapshotAsync(string root, CancellationToken token)
    {
        using var fingerprint = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await AppendDirectory(new DirectoryInfo(root)).ConfigureAwait(false);
        return Convert.ToHexString(fingerprint.GetHashAndReset());

        async Task AppendDirectory(DirectoryInfo directory)
        {
            token.ThrowIfCancellationRequested();
            CheckEntry(directory);
            AppendInfo(directory);
            foreach (var item in directory.EnumerateFileSystemInfos().OrderBy(item => item.Name, StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                CheckEntry(item);
                if (item is DirectoryInfo child)
                {
                    await AppendDirectory(child).ConfigureAwait(false);
                }
                else
                {
                    AppendInfo(item);
                    using var input = File.OpenRead(item.FullName);
                    fingerprint.AppendData(await SHA256.HashDataAsync(input, token).ConfigureAwait(false));
                }
            }
        }

        void AppendInfo(FileSystemInfo item) => fingerprint.AppendData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Path = Path.GetRelativePath(root, item.FullName),
            item.Attributes,
            item.CreationTimeUtc,
            item.LastWriteTimeUtc
        }));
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
