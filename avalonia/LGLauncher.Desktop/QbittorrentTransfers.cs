using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LGLauncher;

internal sealed record QbittorrentServer(string Id, string Address, string Username, string PasswordBlob,
    int MajorVersion, string Category, string ServerRoot, string WindowsRoot)
{
    internal Uri Endpoint => QbittorrentConnection.ParseAddress(Address)
        ?? throw new IOException("The saved qBittorrent address is invalid.");

    internal string ToServerPath(string localPath) => ServerRoot.Length == 0 ? localPath :
        QbittorrentPaths.Map(localPath, WindowsRoot, ServerRoot)
        ?? throw new IOException("Choose a download folder inside the Windows folder mapped to qBittorrent.");

    internal string? ToLocalPath(string serverPath) => ServerRoot.Length == 0
        ? QbittorrentPaths.IsWindowsAbsolute(serverPath) ? Path.GetFullPath(serverPath) : null
        : QbittorrentPaths.Map(serverPath, ServerRoot, WindowsRoot);
}

internal sealed record QbittorrentJob(string Id, string ServerId, string[] Hashes, string OwnershipTag, string Name,
    string LocalTarget, string ServerTarget, string? ContentPath, bool HeldForGameplay, bool Submitted = false,
    string? TargetIdentity = null, bool PayloadComplete = false)
{
    internal bool HasDedicatedTarget => String.Equals(Path.GetFileName(LocalTarget), "Loosey-" + Id, StringComparison.OrdinalIgnoreCase);
}

internal sealed record QbittorrentProfileData(bool Enabled, string? DefaultServer, QbittorrentServer[] Servers, QbittorrentJob[] Jobs);

internal sealed class QbittorrentProfile(string directory)
{
    private const string FileName = "qbittorrent.json";
    private readonly string _path = Path.Combine(directory, FileName);
    private QbittorrentProfileData _data = Read(Path.Combine(directory, FileName));

    internal bool Enabled => _data.Enabled && DefaultServer != null;
    internal QbittorrentServer? DefaultServer => Server(_data.DefaultServer);
    internal IReadOnlyList<QbittorrentJob> Jobs => _data.Jobs;
    internal QbittorrentServer? Server(string? id) => _data.Servers.FirstOrDefault(server => server.Id == id);

    internal static string? ValidateMapping(Uri endpoint, string serverRoot, string windowsRoot)
    {
        if (endpoint.IsLoopback && serverRoot.Length == 0 && windowsRoot.Length == 0) return null;
        if (!QbittorrentPaths.IsServerAbsolute(serverRoot)) return "Enter an absolute server download root.";
        return QbittorrentPaths.IsWindowsAbsolute(windowsRoot) ? null : "Enter a Windows folder or network share for the download root.";
    }

    internal void SaveServer(Uri endpoint, string username, string password, Version version, string category,
        string serverRoot, string windowsRoot)
    {
        if (ValidateMapping(endpoint, serverRoot, windowsRoot) is { } error) throw new IOException(error);
        var passwordBlob = QbittorrentPassword.Protect(password);
        var existing = DefaultServer;
        var address = endpoint.AbsoluteUri;
        var sameSettings = existing != null && existing.Address == address && existing.Username == username &&
            existing.Category == category && existing.ServerRoot == serverRoot && existing.WindowsRoot == windowsRoot;
        var id = sameSettings && existing != null ? existing.Id : Guid.NewGuid().ToString("N");
        var server = new QbittorrentServer(id, address, username, passwordBlob, version.Major, category, serverRoot, windowsRoot);
        var servers = _data.Servers.Where(old => old.Id != id)
            .Select(old => old.Address == address && old.Username == username
                ? old with { PasswordBlob = passwordBlob, MajorVersion = version.Major } : old);
        Save(_data with { DefaultServer = id, Servers = [.. servers, server] });
    }

    internal void SetEnabled(bool enabled)
    {
        if (enabled && DefaultServer == null) throw new IOException("Save a working qBittorrent connection first.");
        Save(_data with { Enabled = enabled });
    }

    internal void Put(QbittorrentJob job) =>
        Save(_data with { Jobs = [.. _data.Jobs.Where(item => item.Id != job.Id), job] });

    internal void Remove(QbittorrentJob job)
    {
        var jobs = _data.Jobs.Where(item => item.Id != job.Id).ToArray();
        Save(_data with { Jobs = jobs });
    }

    private static QbittorrentProfileData Read(string path)
    {
        if (!File.Exists(path)) return new(false, null, [], []);
        var data = JsonSerializer.Deserialize<QbittorrentProfileData>(File.ReadAllText(path));
        if (data is not { Servers: not null, Jobs: not null } || data.Servers.Any(server =>
            server == null || server.Id == null || server.Username == null || server.PasswordBlob == null ||
            server.ServerRoot == null || server.WindowsRoot == null || server.Category == null) || data.Jobs.Any(job =>
            job == null || job.Id == null || job.ServerId == null || job.Name == null || job.LocalTarget == null ||
            job.ServerTarget == null || job.OwnershipTag == null || job.Hashes is not { Length: > 0 } ||
            job.Hashes.Any(hash => !QbittorrentTransferSession.IsHash(hash))))
            throw new IOException("The qBittorrent transfer profile is incomplete.");
        return data;
    }

    private void Save(QbittorrentProfileData requested)
    {
        Directory.CreateDirectory(directory);
        var temporary = _path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, requested);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, _path, overwrite: true);
        _data = requested;
    }
}

internal static class QbittorrentPaths
{
    internal static bool IsWindowsAbsolute(string value) => Split(value) is { Windows: true };
    internal static bool IsServerAbsolute(string value) => Split(value) != null;

    internal static bool Equal(string? left, string? right)
    {
        var first = Split(left);
        var second = Split(right);
        return first != null && second != null && first.Parts.Length == second.Parts.Length && Contains(first, second);
    }

    internal static string? Map(string value, string sourceRoot, string destinationRoot)
    {
        var source = Split(sourceRoot);
        var path = Split(value);
        var target = Split(destinationRoot);
        if (source == null || path == null || target == null || !Contains(source, path)) return null;
        var relative = path.Parts.Skip(source.Parts.Length);
        if (target.Windows && relative.Any(part => !IsWindowsComponent(part))) return null;
        var separator = target.Windows ? '\\' : '/';
        var suffix = String.Join(separator, target.Parts.Concat(relative));
        return suffix.Length == 0 ? target.Root : target.Root.TrimEnd(separator) + separator + suffix;
    }

    internal static bool IsChild(string root, string path)
    {
        var parent = Split(root);
        var child = Split(path);
        return parent != null && child != null && child.Parts.Length > parent.Parts.Length && Contains(parent, child);
    }

    private static bool Contains(PathParts parent, PathParts child)
    {
        if (parent.Windows != child.Windows || parent.Parts.Length > child.Parts.Length) return false;
        var comparer = parent.Windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return comparer.Equals(parent.Root, child.Root) &&
            parent.Parts.SequenceEqual(child.Parts.Take(parent.Parts.Length), comparer);
    }

    private static PathParts? Split(string? value)
    {
        if (String.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return null;
        var windows = value.StartsWith("\\\\", StringComparison.Ordinal) || value.StartsWith("//", StringComparison.Ordinal) ||
            value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/';
        if (windows) value = value.Replace('/', '\\');
        var separator = windows ? '\\' : '/';
        var pieces = value.Split(separator, StringSplitOptions.RemoveEmptyEntries);
        string root;
        string[] parts;
        if (windows && value.StartsWith("\\\\", StringComparison.Ordinal))
        {
            if (pieces.Length < 2 || !IsWindowsComponent(pieces[0]) || !IsWindowsComponent(pieces[1])) return null;
            root = $"\\\\{pieces[0]}\\{pieces[1]}";
            parts = pieces[2..];
        }
        else if (windows)
        {
            root = value[..3];
            parts = pieces[1..];
        }
        else if (value.StartsWith('/'))
        {
            if (value.Contains('\\')) return null;
            root = "/";
            parts = pieces;
        }
        else return null;

        if (parts.Any(part => part is "." or ".." || windows && !IsWindowsComponent(part))) return null;
        return new(windows, root, parts);
    }

    private static bool IsWindowsComponent(string part)
    {
        if (part.Length == 0 || part.IndexOfAny(['<', '>', ':', '"', '|', '?', '*', '\\', '/']) >= 0 ||
            part.EndsWith('.') || part.EndsWith(' ')) return false;
        var stem = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") &&
            !(stem.Length == 4 && stem[3] is >= '1' and <= '9' or '¹' or '²' or '³' &&
                (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)));
    }

    private sealed record PathParts(bool Windows, string Root, string[] Parts);
}

internal static partial class QbittorrentPassword
{
    internal static string Protect(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            return Convert.ToBase64String(Transform(bytes, protect: true));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    internal static string Unprotect(string protectedPassword)
    {
        var bytes = Transform(Convert.FromBase64String(protectedPassword), protect: false);
        try
        {
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static unsafe byte[] Transform(byte[] bytes, bool protect)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Windows protected storage is required for qBittorrent credentials.");
        fixed (byte* data = bytes)
        {
            var input = new DataBlob { Length = bytes.Length, Data = (IntPtr)data };
            const uint forbidUi = 1;
            var success = protect ? CryptProtectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUi, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUi, out output);
            if (!success) throw new IOException("Windows could not access the protected qBittorrent password.",
                new Win32Exception(Marshal.GetLastPInvokeError()));
            try
            {
                return new Span<byte>((void*)output.Data, output.Length).ToArray();
            }
            finally
            {
                if (!protect) CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.Data, output.Length));
                _ = LocalFree(output.Data);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        internal int Length;
        internal IntPtr Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(ref DataBlob source, IntPtr description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, uint flags, out DataBlob destination);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref DataBlob source, IntPtr description, IntPtr entropy, IntPtr reserved,
        IntPtr prompt, uint flags, out DataBlob destination);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr memory);
}
