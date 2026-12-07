using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LGLauncher;

[SupportedOSPlatform("windows")]
internal sealed class SocialSessionStore(string profileDirectory, Uri endpoint)
{
    private const uint Generic = 1;
    private const uint LocalMachine = 2;
    private const int NotFound = 1168;
    private const int MaxBlobBytes = 2560;
    private readonly string _target = "LooseyLauncher/Social/v1/" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(Path.GetFullPath(profileDirectory)).ToUpperInvariant()
            + "\n" + endpoint.AbsoluteUri)));

    internal SocialSession? Load()
    {
        if (!CredRead(_target, Generic, 0, out var pointer))
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == NotFound) return null;
            throw new Win32Exception(error);
        }

        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.BlobSize is > 0 and <= MaxBlobBytes && credential.Blob != IntPtr.Zero)
            {
                var bytes = new byte[credential.BlobSize];
                try
                {
                    Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
                    if (JsonSerializer.Deserialize<SocialSession>(bytes) is { } session &&
                        SocialAccountsClient.IsValidSession(session) && session.ExpiresAt > DateTimeOffset.UtcNow)
                        return session;
                }
                catch (JsonException) { }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
        }
        finally { CredFree(pointer); }

        Clear();
        return null;
    }

    internal void Save(SocialSession session)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(session);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var credential = new Credential
            {
                Type = Generic,
                TargetName = _target,
                BlobSize = (uint)bytes.Length,
                Blob = pin.AddrOfPinnedObject(),
                Persist = LocalMachine,
                UserName = "Loosey Launcher"
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            pin.Free();
        }
    }

    internal void Clear()
    {
        if (CredDelete(_target, Generic, 0)) return;
        var error = Marshal.GetLastPInvokeError();
        if (error != NotFound) throw new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        internal uint Flags;
        internal uint Type;
        internal string TargetName;
        internal IntPtr Comment;
        internal System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        internal uint BlobSize;
        internal IntPtr Blob;
        internal uint Persist;
        internal uint AttributeCount;
        internal IntPtr Attributes;
        internal IntPtr TargetAlias;
        internal string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern void CredFree(IntPtr buffer);
}
