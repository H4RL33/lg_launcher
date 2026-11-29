using System;
using System.Collections.Generic;
using System.IO;
using System.ComponentModel;
using System.Linq;
using System.Runtime.InteropServices;

namespace LGLauncher;

internal sealed record ProfileStorage(long Launcher, long Assets, long Other, long Free)
{
    internal static ProfileStorage Measure(string profile)
    {
        var directory = new DirectoryInfo(profile);
        while (!directory.Exists && directory.Parent != null) directory = directory.Parent;
        if (OperatingSystem.IsWindows())
        {
            // Resolve the directory itself, including UNC paths and volumes mounted within another drive.
            if (!GetDiskFreeSpaceEx(directory.FullName, out _, out var capacity, out var free))
                throw new IOException("The profile volume is unavailable.", new Win32Exception(Marshal.GetLastWin32Error()));
            return Measure(profile, capacity, free);
        }
        var drive = DriveInfo.GetDrives().Where(candidate =>
        {
            var relative = Path.GetRelativePath(candidate.Name, directory.FullName);
            return relative != ".." && !relative.StartsWith("../", StringComparison.Ordinal) && !Path.IsPathRooted(relative);
        }).MaxBy(candidate => candidate.Name.Length) ?? new DriveInfo(Path.GetPathRoot(directory.FullName));
        return Measure(profile, drive.TotalSize, drive.TotalFreeSpace);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out long available, out long capacity, out long free);

    internal static ProfileStorage Measure(string profile, long capacity, long free)
    {
        long launcher = 0;
        long assets = 0;
        var pending = new Stack<(DirectoryInfo Directory, bool IsMedia)>();
        var root = new DirectoryInfo(profile);
        if (root.Exists) pending.Push((root, false));
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        while (pending.TryPop(out var item))
        {
            foreach (var entry in item.Directory.EnumerateFileSystemInfos("*", options))
            {
                if (entry is DirectoryInfo directory)
                {
                    var media = item.Directory == root &&
                        (directory.Name.Equals("artwork", StringComparison.OrdinalIgnoreCase) ||
                         directory.Name.Equals("music", StringComparison.OrdinalIgnoreCase));
                    pending.Push((directory, item.IsMedia || media));
                }
                else if (entry is FileInfo file)
                {
                    if (item.IsMedia) assets += file.Length;
                    else launcher += file.Length;
                }
            }
        }
        // Sizes can change during a scan and sparse or compressed files can exceed their allocated size.
        free = Math.Clamp(free, 0, capacity);
        var used = capacity - free;
        assets = Math.Min(assets, used);
        launcher = Math.Min(launcher, used - assets);
        return new(launcher, assets, used - assets - launcher, free);
    }
}
