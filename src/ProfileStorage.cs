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
    internal static ProfileStorage? Measure(string profile, LibraryDirectory library, IReadOnlyList<GamePaths> games,
        CancellationToken token = default, Func<string, string>? resolveVolume = null,
        Func<string, (long Capacity, long Free)>? measureVolume = null, IReadOnlyList<LibraryDirectory>? libraries = null,
        ProfileStorage? cached = null)
    {
        token.ThrowIfCancellationRequested();
        var watched = Normalize(library.Path);
        if (watched == null || !Directory.Exists(watched)) return null;
        var mountPoints = MountPoints();
        resolveVolume ??= path => VolumeRoot(path, mountPoints);
        measureVolume ??= ReadCapacity;
        var volume = resolveVolume(watched);
        try
        {
            var (capacity, free) = measureVolume(volume);
            // The caller tracks directory changes. Space used by unrelated files can still change between visits.
            if (cached is { IsPartial: false, Other: > 0 } && free >= 0 && free <= capacity)
            {
                var measured = cached.Installed + cached.Archives + cached.Assets + cached.Launcher;
                if (capacity == measured + cached.Other + cached.Free && capacity - free >= measured)
                    return cached with { Other = capacity - free - measured, Free = free };
            }
            var scanner = new StorageScan(volume, mountPoints, resolveVolume, token);
            var nested = new HashSet<string>(PathComparer);
            var nestedGames = new HashSet<string>(PathComparer);
            foreach (var other in libraries ?? [])
            {
                if (other == library || Normalize(other.Path) is not { } child || !Contains(watched, child)) continue;
                if (!PathComparer.Equals(watched, child))
                {
                    nested.Add(child);
                    if (!other.IsArchive) nestedGames.Add(child);
                }
                else if (other.IsArchive && !library.IsArchive) nested.Add(child);
            }
            return MeasureDirectory(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)), watched, library.IsArchive,
                games, scanner, volume, capacity, free, nested, nestedGames, token);
        }
        catch (Exception error) when (IsFileError(error)) { return null; }
    }

    private static ProfileStorage MeasureDirectory(string profile, string watched, bool archiveLibrary,
        IReadOnlyList<GamePaths> games, StorageScan scanner, string volume, long capacity, long free,
        HashSet<string> nested, HashSet<string> nestedGames, CancellationToken token)
    {
        var archiveFiles = new HashSet<string>(PathComparer);
        long archiveBytes = 0;
        var installedFiles = new HashSet<string>(PathComparer);
        var candidates = new HashSet<string>(PathComparer);
        long installed = 0, assets = 0, launcher = 0;

        foreach (var game in games)
        {
            token.ThrowIfCancellationRequested();
            if (Normalize(game.Archive) is { } archive && Contains(watched, archive) &&
                !archiveFiles.Contains(archive) && scanner.OpenFile(archive) is { } found)
            {
                archiveFiles.Add(archive);
                if (!UnderAny(archive, nested)) archiveBytes = Add(archiveBytes, scanner.Length(found));
            }
            if (archiveLibrary || !game.IsInstalled || Normalize(game.Executable) is not { } executable ||
                !Contains(watched, executable) || UnderAny(executable, nestedGames) || scanner.OpenFile(executable) == null ||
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
        if (!archiveLibrary && scanner.OnVolume(profile) && scanner.HasNoLinks(profile))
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
            foreach (var file in scanner.Files(folder, nestedGames))
            {
                if (!archiveFiles.Contains(file.FullName))
                    installed = Add(installed, scanner.Length(file));
            }
        }

        // Logical lengths may exceed the allocated size of sparse or compressed files.
        free = Math.Clamp(free, 0, capacity);
        var remaining = capacity - free;
        installed = Take(ref remaining, installed);
        var archives = Take(ref remaining, archiveBytes);
        assets = Take(ref remaining, assets);
        launcher = Take(ref remaining, launcher);
        return new(installed, archives, assets, launcher, remaining, free, scanner.IsPartial);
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

    internal static long AvailableBytes(string directory)
    {
        if (!Directory.Exists(directory)) throw new IOException("The destination library is unavailable.");
        if (!OperatingSystem.IsWindows()) return new DriveInfo(VolumeRoot(directory, MountPoints())).AvailableFreeSpace;
        var path = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        if (!GetDiskFreeSpaceEx(path, out var available, out _, out _))
            throw new IOException("Could not check available space in the library.", new Win32Exception(Marshal.GetLastWin32Error()));
        return available;
    }

    internal static bool SameVolume(string source, string destination)
    {
        var mounts = MountPoints();
        return PathComparer.Equals(VolumeRoot(source, mounts), VolumeRoot(destination, mounts));
    }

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
