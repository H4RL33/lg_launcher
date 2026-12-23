using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace LGLauncher;

internal static class GameArchiveFileSystem
{
    private const string ZoneIdentifierStream = ":Zone.Identifier:$DATA";
    private const int ZoneIdentifierLimit = 64 * 1024;

    // FILE_ATTRIBUTE_PINNED is a local storage preference. Keep offline and reparse checks intact.
    internal static FileAttributes PortableAttributes(FileAttributes attributes)
    {
        const FileAttributes pinned = (FileAttributes)0x80000;
        var portable = attributes & ~pinned;
        return portable == 0 ? FileAttributes.Normal : portable;
    }

    public const FileAttributes SupportedAttributes = FileAttributes.Archive | FileAttributes.Directory |
        FileAttributes.Hidden | FileAttributes.Normal | FileAttributes.NotContentIndexed |
        FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Temporary;

    public static (string? AccessControl, string? ZoneIdentifier) ValidateSource(
        string path, bool directory, FileAttributes attributes, bool allowGameOwnerReplacement)
    {
        if ((attributes & ~SupportedAttributes) != 0)
            throw new IOException($"The archive cannot preserve these file attributes at {path}: {attributes & ~SupportedAttributes}");
        return OperatingSystem.IsWindows() ? ValidateWindowsSource(path, directory, allowGameOwnerReplacement) : default;
    }

    public static void ValidateFileHandle(string path, SafeFileHandle handle, long length)
    {
        if (RandomAccess.GetLength(handle) != length)
            throw new IOException($"The installation file changed size: {path}");
        if (OperatingSystem.IsWindows())
            ValidateWindowsHandle(path, handle);
    }

    [SupportedOSPlatform("windows")]
    private static (string? AccessControl, string? ZoneIdentifier) ValidateWindowsSource(
        string path, bool directory, bool allowGameOwnerReplacement)
    {
        var zoneIdentifier = ReadZoneIdentifier(path);
        var access = GameArchiveAccessControl.ReadSource(path, directory, allowGameOwnerReplacement);
        if (!directory)
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ValidateWindowsHandle(path, handle);
        }
        return (access, zoneIdentifier);
    }

    private static void ValidateWindowsHandle(string path, SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var information))
            throw NativeError(path, Marshal.GetLastWin32Error());
        if ((PortableAttributes((FileAttributes)information.Attributes) & ~SupportedAttributes) != 0)
            throw new IOException($"The archive cannot preserve a changed file or reparse point: {path}");
        if (information.LinkCount > 1)
            throw new IOException($"The archive cannot preserve hard links: {path}");
    }

    internal static string? ReadZoneIdentifier(string path)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var nativePath = NativePath(path);
        if (!HasZoneIdentifier(nativePath, path))
            return null;

        using var input = new FileStream(nativePath + ZoneIdentifierStream, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (input.Length > ZoneIdentifierLimit)
            throw new IOException($"The Windows download marker is too large to archive: {path}");
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return Convert.ToBase64String(bytes);
    }

    internal static byte[] DecodeZoneIdentifier(string value)
    {
        const int encodedLimit = ((ZoneIdentifierLimit + 2) / 3) * 4;
        if (value.Length > encodedLimit)
            throw new InvalidDataException("The archive contains an oversized Windows download marker.");
        var bytes = Convert.FromBase64String(value);
        if (bytes.Length > ZoneIdentifierLimit || Convert.ToBase64String(bytes) != value)
            throw new InvalidDataException("The archive contains an invalid Windows download marker.");
        return bytes;
    }

    internal static void RestoreZoneIdentifier(string path, string value)
    {
        if (!OperatingSystem.IsWindows())
            throw new IOException($"The archive needs a Windows destination that supports the download marker: {path}");

        using (var output = new FileStream(NativePath(path) + ZoneIdentifierStream, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            output.Write(DecodeZoneIdentifier(value));
            output.Flush(flushToDisk: true);
        }
        if (ReadZoneIdentifier(path) != value)
            throw new IOException($"The restored Windows download marker could not be verified: {path}");
    }

    private static bool HasZoneIdentifier(string nativePath, string path)
    {
        const int endOfFile = 38;
        const int invalidFunction = 1;
        const int notSupported = 50;
        var handle = FindFirstStream(nativePath, 0, out var data, 0);
        if (handle == new IntPtr(-1))
        {
            var error = Marshal.GetLastWin32Error();
            if (error is endOfFile or invalidFunction or notSupported)
                return false;
            throw NativeError(path, error);
        }

        try
        {
            var found = false;
            do
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(data.Name, ZoneIdentifierStream))
                    found = true;
                else if (!StringComparer.OrdinalIgnoreCase.Equals(data.Name, "::$DATA"))
                    throw new IOException($"The archive cannot preserve an alternate data stream on {path}: {data.Name}");
            }
            while (FindNextStream(handle, out data));

            var error = Marshal.GetLastWin32Error();
            if (error != endOfFile)
                throw NativeError(path, error);
            return found;
        }
        finally
        {
            FindClose(handle);
        }
    }

    private static string NativePath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path :
        path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;

    private static IOException NativeError(string path, int error)
    {
        var detail = new Win32Exception(error);
        return new IOException($"The archive could not inspect {path}: {detail.Message}", detail);
    }

    [DllImport("kernel32.dll", EntryPoint = "FindFirstStreamW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr FindFirstStream(string path, int level, out StreamInformation data, uint flags);

    [DllImport("kernel32.dll", EntryPoint = "FindNextStreamW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindNextStream(IntPtr handle, out StreamInformation data);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation data);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StreamInformation
    {
        internal long Length;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 296)]
        internal string Name;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal uint Attributes;
        internal FILETIME Created;
        internal FILETIME Accessed;
        internal FILETIME Modified;
        internal uint Volume;
        internal uint SizeHigh;
        internal uint SizeLow;
        internal uint LinkCount;
        internal uint IndexHigh;
        internal uint IndexLow;
    }
}
