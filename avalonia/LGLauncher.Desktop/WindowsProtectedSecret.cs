using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace LGLauncher;

internal static partial class WindowsProtectedSecret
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
        if (!OperatingSystem.IsWindows()) throw new IOException("Windows protected storage is required for saved credentials.");
        fixed (byte* data = bytes)
        {
            var input = new DataBlob { Length = bytes.Length, Data = (IntPtr)data };
            const uint forbidUi = 1;
            var success = protect ? CryptProtectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUi, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, forbidUi, out output);
            if (!success) throw new IOException("Windows could not access the protected credential.",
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
