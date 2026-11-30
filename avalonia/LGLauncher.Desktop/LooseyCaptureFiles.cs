using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LGLauncher;

internal static class LooseyCaptureFiles
{
    internal static string GetCaptureRoot(string? pictures = null)
    {
        pictures ??= Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify);
        if (pictures.Length == 0) throw new IOException("Windows could not locate your Pictures folder.");
        return Path.Combine(pictures, "Loosey Captures");
    }

    internal static string GetGameFolder(string gameId, string? pictures = null) =>
        Path.Combine(GetCaptureRoot(pictures), Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(gameId))));

    internal static string SaveOriginal(string folder, DateTime utc, CapturePixels image, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(folder);
        var timestamp = utc.ToString("yyyyMMdd'T'HHmmss.fff'Z'", CultureInfo.InvariantCulture);
        var name = timestamp + "_" + Guid.NewGuid().ToString("N");
        var stagingPath = Path.Combine(folder, name + ".tmp");
        var finalPath = Path.Combine(folder, name + (image.Hdr ? ".jxr" : ".png"));
        try
        {
            WindowsCaptureEncoder.Write(stagingPath, image);
            cancellation.ThrowIfCancellationRequested();
            File.Move(stagingPath, finalPath);
            return finalPath;
        }
        finally
        {
            // Failed or cancelled writes must never appear in the list of originals.
            try { File.Delete(stagingPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
