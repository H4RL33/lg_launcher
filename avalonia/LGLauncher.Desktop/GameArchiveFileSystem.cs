using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace LGLauncher;

internal static class GameArchiveFileSystem
{
    public const FileAttributes SupportedAttributes = FileAttributes.Archive | FileAttributes.Directory |
        FileAttributes.Hidden | FileAttributes.Normal | FileAttributes.NotContentIndexed |
        FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Temporary;

    public static void ValidateSource(string path, bool directory, FileAttributes attributes)
    {
        if ((attributes & ~SupportedAttributes) != 0)
            throw new IOException($"The archive cannot preserve these file attributes at {path}: {attributes & ~SupportedAttributes}");
        if (OperatingSystem.IsWindows())
            ValidateWindowsSource(path, directory);
    }

    public static void ValidateFileHandle(string path, SafeFileHandle handle, long length)
    {
        if (RandomAccess.GetLength(handle) != length)
            throw new IOException($"The installation file changed size: {path}");
        if (OperatingSystem.IsWindows())
            ValidateWindowsHandle(path, handle);
    }

    [SupportedOSPlatform("windows")]
    private static void ValidateWindowsSource(string path, bool directory)
    {
        ValidateStreams(path);
        const AccessControlSections sections = AccessControlSections.Access | AccessControlSections.Owner;
        FileSystemSecurity security = directory ? new DirectoryInfo(path).GetAccessControl(sections) :
            new FileInfo(path).GetAccessControl(sections);
        if (security.AreAccessRulesProtected ||
            security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)).Count != 0)
            throw new IOException($"The archive cannot preserve explicit access permissions: {path}");

        using var identity = WindowsIdentity.GetCurrent();
        if (security.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner &&
            !Equals(owner, identity.Owner) && !Equals(owner, identity.User))
            throw new IOException($"The archive cannot preserve the file owner: {path}");

        if (!directory)
        {
            using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            ValidateWindowsHandle(path, handle);
        }
    }

    private static void ValidateWindowsHandle(string path, SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var information))
            throw NativeError(path, Marshal.GetLastWin32Error());
        if (((FileAttributes)information.Attributes & ~SupportedAttributes) != 0)
            throw new IOException($"The archive cannot preserve a changed file or reparse point: {path}");
        if (information.LinkCount > 1)
            throw new IOException($"The archive cannot preserve hard links: {path}");
    }

    private static void ValidateStreams(string path)
    {
        const int endOfFile = 38;
        const int invalidFunction = 1;
        const int notSupported = 50;
        var nativePath = NativePath(path);
        var handle = FindFirstStream(nativePath, 0, out var data, 0);
        if (handle == new IntPtr(-1))
        {
            var error = Marshal.GetLastWin32Error();
            if (error is endOfFile or invalidFunction or notSupported)
                return;
            throw NativeError(path, error);
        }

        try
        {
            do
            {
                if (!StringComparer.OrdinalIgnoreCase.Equals(data.Name, "::$DATA"))
                    throw new IOException($"The archive cannot preserve an alternate data stream on {path}: {data.Name}");
            }
            while (FindNextStream(handle, out data));

            var error = Marshal.GetLastWin32Error();
            if (error != endOfFile)
                throw NativeError(path, error);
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
