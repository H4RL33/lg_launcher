#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace LGLauncher;

internal sealed record ProfileStorage(long Installed, long Archives, long Assets, long Launcher, long Other, long Free, bool IsPartial)
{
    private const int MaximumEntries = 250_000;
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    private static readonly EnumerationOptions ScanOptions = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };

    internal readonly record struct GamePaths(string? Executable, string? Archive, bool IsInstalled);
    internal sealed record ArchiveVolume(string Root, long Archives, long Other, long Free);
    internal IReadOnlyList<ArchiveVolume> ArchiveVolumes { get; init; } = [];

    internal static ProfileStorage Measure(string profile, string? watchedFolder, IReadOnlyList<GamePaths> games, CancellationToken token = default)
    {
        var directory = new DirectoryInfo(profile);
        while (!directory.Exists && directory.Parent != null)
            directory = directory.Parent;

        var mountPoints = MountPoints();
        var (capacity, free) = ReadCapacity(VolumeRoot(directory.FullName, mountPoints));
        return Measure(profile, watchedFolder, games, capacity, free, token);
    }

    internal static ProfileStorage Measure(string profile, string? watchedFolder, IReadOnlyList<GamePaths> games,
        long capacity, long free, CancellationToken token = default, Func<string, string>? resolveVolume = null,
        Func<string, (long Capacity, long Free)>? measureVolume = null)
    {
        profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile));
        var watched = Normalize(watchedFolder);
        var mountPoints = MountPoints();
        resolveVolume ??= path => VolumeRoot(path, mountPoints);
        measureVolume ??= ReadCapacity;
        var volume = resolveVolume(profile);
        var scanner = new StorageScan(volume, mountPoints, resolveVolume, token);
        var archiveFiles = new HashSet<string>(PathComparer);
        var archiveSizes = new Dictionary<string, long>(PathComparer);
        var installedFiles = new HashSet<string>(PathComparer);
        var candidates = new HashSet<string>(PathComparer);
        long installed = 0, assets = 0, launcher = 0;

        foreach (var game in games)
        {
            token.ThrowIfCancellationRequested();
            if (Normalize(game.Archive) is { } archive && !archiveFiles.Contains(archive) &&
                scanner.OpenArchive(archive) is { } found)
            {
                archiveFiles.Add(archive);
                archiveSizes[found.Volume] = Add(archiveSizes.GetValueOrDefault(found.Volume), scanner.Length(found.File));
            }
            if (!game.IsInstalled || Normalize(game.Executable) is not { } executable || scanner.OpenFile(executable) == null ||
                Path.GetDirectoryName(executable) is not { } executableFolder)
                continue;

            var folder = InstalledFolder(executableFolder, watched, volume);
            if (!PathComparer.Equals(folder, executableFolder) && (!scanner.OnVolume(folder) || !scanner.HasNoLinks(folder)))
                folder = executableFolder;
            // A loose executable in a shared folder only owns its own file.
            if (PathComparer.Equals(folder, watched) || Contains(folder, profile) || PathComparer.Equals(folder, volume))
                installedFiles.Add(executable);
            else
                candidates.Add(folder);
        }

        var installedRoots = new HashSet<string>(PathComparer);
        foreach (var candidate in candidates.OrderBy(path => path.Length))
        {
            if (!UnderAny(candidate, installedRoots))
                installedRoots.Add(candidate);
        }
        foreach (var file in installedFiles)
        {
            if (!archiveFiles.Contains(file) && !UnderAny(file, installedRoots))
                installed = Add(installed, scanner.Length(new FileInfo(file)));
        }
        if (scanner.OnVolume(profile) && scanner.HasNoLinks(profile))
        {
            var artwork = Path.Combine(profile, "artwork");
            var music = Path.Combine(profile, "music");
            foreach (var file in scanner.Files(profile, installedRoots))
            {
                if (archiveFiles.Contains(file.FullName) || installedFiles.Contains(file.FullName))
                    continue;
                if (Contains(artwork, file.FullName) || Contains(music, file.FullName))
                    assets = Add(assets, scanner.Length(file));
                else
                    launcher = Add(launcher, scanner.Length(file));
            }
        }
        foreach (var folder in installedRoots)
        {
            foreach (var file in scanner.Files(folder))
            {
                if (!archiveFiles.Contains(file.FullName))
                    installed = Add(installed, scanner.Length(file));
            }
        }

        // Logical lengths may exceed the allocated size of sparse or compressed files.
        free = Math.Clamp(free, 0, capacity);
        var remaining = capacity - free;
        installed = Take(ref remaining, installed);
        var archives = Take(ref remaining, archiveSizes.GetValueOrDefault(volume));
        assets = Take(ref remaining, assets);
        launcher = Take(ref remaining, launcher);
        var archiveVolumes = new List<ArchiveVolume>();
        foreach (var entry in archiveSizes.OrderBy(entry => entry.Key, PathComparer))
        {
            token.ThrowIfCancellationRequested();
            if (PathComparer.Equals(entry.Key, volume)) continue;
            try
            {
                var (archiveCapacity, archiveFree) = measureVolume(entry.Key);
                archiveFree = Math.Clamp(archiveFree, 0, archiveCapacity);
                var archiveOther = archiveCapacity - archiveFree;
                var archiveBytes = Take(ref archiveOther, entry.Value);
                archiveVolumes.Add(new(entry.Key, archiveBytes, archiveOther, archiveFree));
            }
            catch (Exception error) when (IsFileError(error))
            {
                // A disconnected archive destination should not suppress the profile's usage.
            }
        }
        return new(installed, archives, assets, launcher, remaining, free, scanner.IsPartial) { ArchiveVolumes = archiveVolumes };
    }

    private static long Add(long total, long bytes) => total + Math.Min(bytes, long.MaxValue - total);

    private static long Take(ref long remaining, long bytes)
    {
        var measured = Math.Min(remaining, bytes);
        remaining -= measured;
        return measured;
    }

    private static string InstalledFolder(string executableFolder, string? watched, string volume)
    {
        if (watched == null || PathComparer.Equals(watched, volume) || !Contains(watched, executableFolder))
            return executableFolder;

        // Discovery treats the first folder beneath the watched directory as the game folder.
        var relative = Path.GetRelativePath(watched, executableFolder);
        var separator = relative.IndexOf(Path.DirectorySeparatorChar);
        return separator >= 0 ? Path.Combine(watched, relative[..separator]) : executableFolder;
    }

    private static bool UnderAny(string path, HashSet<string> parents)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if (parents.Contains(current))
                return true;
        }
        return false;
    }

    private static bool Contains(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }

    private static string? Normalize(string? path)
    {
        try
        {
            return path != null && Path.IsPathFullyQualified(path) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) : null;
        }
        catch (Exception error) when (IsFileError(error)) { return null; }
    }

    private static string[] MountPoints() =>
        OperatingSystem.IsWindows() ? [] : DriveInfo.GetDrives().Select(drive => drive.Name).ToArray();

    private static (long Capacity, long Free) ReadCapacity(string volume)
    {
        if (OperatingSystem.IsWindows())
        {
            var directory = Path.EndsInDirectorySeparator(volume) ? volume : volume + Path.DirectorySeparatorChar;
            if (!GetDiskFreeSpaceEx(directory, out _, out var capacity, out var free))
                throw new IOException("The volume is unavailable.", new Win32Exception(Marshal.GetLastWin32Error()));
            return (capacity, free);
        }

        var drive = new DriveInfo(volume);
        return (drive.TotalSize, drive.TotalFreeSpace);
    }

    private static string VolumeRoot(string path, IEnumerable<string> mountPoints)
    {
        if (OperatingSystem.IsWindows())
        {
            var volume = new StringBuilder(Math.Max(260, path.Length + 2));
            if (GetVolumePathName(path, volume, volume.Capacity))
                return Path.TrimEndingDirectorySeparator(volume.ToString());
            return Path.GetPathRoot(path)!;
        }

        return mountPoints.Where(mount => Contains(mount, path)).MaxBy(mount => mount.Length) ?? Path.GetPathRoot(path)!;
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out long available, out long capacity, out long free);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetVolumePathName(string path, StringBuilder volume, int volumeLength);

    private sealed class StorageScan(string volume, string[] mountPoints, Func<string, string> resolveVolume, CancellationToken token)
    {
        private readonly HashSet<string> _mountPoints = new(mountPoints, PathComparer);
        private int _remainingEntries = MaximumEntries;
        public bool IsPartial { get; private set; }

        public bool OnVolume(string path) => PathComparer.Equals(Path.GetPathRoot(volume), Path.GetPathRoot(path)) &&
            PathComparer.Equals(volume, resolveVolume(path));

        public bool HasNoLinks(string path) => HasNoLinks(path, volume);

        private static bool HasNoLinks(string path, string root)
        {
            try
            {
                for (string? current = path; !PathComparer.Equals(current, root); current = Path.GetDirectoryName(current))
                {
                    if (current == null || (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        return false;
                }
                return true;
            }
            catch (Exception error) when (IsFileError(error)) { return false; }
        }

        public FileInfo? OpenFile(string path) =>
            ConsumeEntry() && OnVolume(path) ? OpenRegularFile(path, volume) : null;

        public (FileInfo File, string Volume)? OpenArchive(string path)
        {
            if (!ConsumeEntry()) return null;
            var archiveVolume = resolveVolume(path);
            var file = OpenRegularFile(path, archiveVolume);
            return file == null ? null : (file, archiveVolume);
        }

        private static FileInfo? OpenRegularFile(string path, string root)
        {
            if (!HasNoLinks(path, root)) return null;
            var file = new FileInfo(path);
            return file.Exists ? file : null;
        }

        public long Length(FileInfo file)
        {
            try { return file.Length; }
            catch (Exception error) when (IsFileError(error)) { return 0; }
        }

        public IEnumerable<FileInfo> Files(string root, HashSet<string>? excludedFolders = null)
        {
            if (IsPartial)
                yield break;

            var pending = new Stack<DirectoryInfo>();
            pending.Push(new DirectoryInfo(root));
            while (pending.TryPop(out var directory))
            {
                token.ThrowIfCancellationRequested();
                using var entries = OpenEntries(directory);
                if (entries == null)
                    continue;
                while (TryRead(entries))
                {
                    if (!ConsumeEntry())
                        yield break;
                    if (entries.Current is FileInfo file)
                        yield return file;
                    else if (entries.Current is DirectoryInfo child && !_mountPoints.Contains(child.FullName) &&
                        excludedFolders?.Contains(child.FullName) != true)
                        pending.Push(child);
                }
            }
        }

        private bool ConsumeEntry()
        {
            token.ThrowIfCancellationRequested();
            if (_remainingEntries > 0)
            {
                _remainingEntries--;
                return true;
            }
            IsPartial = true;
            return false;
        }

        private IEnumerator<FileSystemInfo>? OpenEntries(DirectoryInfo directory)
        {
            try
            {
                if (!PathComparer.Equals(directory.FullName, volume) &&
                    (File.GetAttributes(directory.FullName) & FileAttributes.ReparsePoint) != 0)
                    return null;

                return directory.EnumerateFileSystemInfos("*", ScanOptions).GetEnumerator();
            }
            catch (Exception error) when (IsFileError(error)) { return null; }
        }

        private static bool TryRead(IEnumerator<FileSystemInfo> entries)
        {
            try { return entries.MoveNext(); }
            catch (Exception error) when (IsFileError(error)) { return false; }
        }
    }
}
