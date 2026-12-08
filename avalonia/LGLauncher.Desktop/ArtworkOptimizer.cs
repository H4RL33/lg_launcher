using System.Globalization;
using System.Text.Json;
using SkiaSharp;

namespace LGLauncher;

internal sealed class ArtworkOptimizer(string artworkDirectory, object publishLock)
{
    private static readonly string[] Folders = ["", "backdrops", "shelf-backdrops", "portraits", "icons", "logos"];
    private readonly string _receipts = Path.Combine(Path.GetDirectoryName(artworkDirectory)!, "artwork-optimization");
    private sealed record Stamp(long Size, long Modified)
    {
        public static Stamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc.Ticks);
        }
    }

    private sealed record Receipt(long Original, Stamp Stored);
    internal sealed record Reduction(long Original, long Reclaimed)
    {
        public double Percent => Original == 0 ? 0 : 100d * Reclaimed / Original;
    }
    internal sealed record Removal(IReadOnlyList<string> Paths, bool IsPartial);

    internal static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException;

    private static bool RegularDirectory(string path) =>
        Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    internal IEnumerable<string> FetchedFiles()
    {
        if (!RegularDirectory(artworkDirectory)) yield break;
        foreach (var folder in Folders)
        {
            var directory = Path.Combine(artworkDirectory, folder);
            if (!RegularDirectory(directory)) continue;
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var path in Directory.EnumerateFiles(directory, folder == "logos" ? "*.png" : "*.jpg", options))
            {
                if (ReceiptPath(path) != null) yield return path;
            }
        }
    }

    private string? ReceiptPath(string path)
    {
        var parts = Path.GetRelativePath(artworkDirectory, path).Split(Path.DirectorySeparatorChar);
        if (parts.Length is < 1 or > 2) return null;
        var folder = parts.Length == 1 ? "" : parts[0];
        var name = parts[^1];
        if (!Folders.Contains(folder) || Path.GetExtension(name) != (folder == "logos" ? ".png" : ".jpg") ||
            !int.TryParse(Path.GetFileNameWithoutExtension(name), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            return null;
        return Path.Combine(_receipts, $"{folder}-{name}.json");
    }

    private static Receipt? ReadReceipt(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path)); }
        catch (JsonException) { return null; }
    }

    private static Receipt? MatchingReceipt(string artworkPath, string receiptPath)
    {
        var receipt = ReadReceipt(receiptPath);
        return receipt?.Stored != null && receipt.Original >= receipt.Stored.Size && receipt.Stored == Stamp.Read(artworkPath)
            ? receipt
            : null;
    }

    internal Reduction Savings()
    {
        long original = 0;
        long reclaimed = 0;
        if (!RegularDirectory(_receipts)) return new(0, 0);
        foreach (var path in FetchedFiles())
        {
            try
            {
                var receipt = MatchingReceipt(path, ReceiptPath(path)!);
                if (receipt == null) continue;
                original += receipt.Original;
                reclaimed += receipt.Original - receipt.Stored.Size;
            }
            catch (Exception error) when (IsFileError(error)) { }
        }
        return new(original, reclaimed);
    }

    internal Removal DeleteOptimized()
    {
        var removed = new List<string>();
        var partial = false;
        if (!RegularDirectory(_receipts)) return new(removed, partial);
        try
        {
            foreach (var path in FetchedFiles())
            {
                try
                {
                    var receiptPath = ReceiptPath(path)!;
                    lock (publishLock)
                    {
                        if (MatchingReceipt(path, receiptPath) is not { } receipt || receipt.Original == receipt.Stored.Size)
                            continue;
                        File.Delete(path);
                        removed.Add(path);
                        File.Delete(receiptPath);
                    }
                }
                catch (Exception error) when (IsFileError(error)) { partial = true; }
            }
        }
        catch (Exception error) when (IsFileError(error)) { partial = true; }
        return new(removed, partial);
    }

    internal void Process(string path, CancellationToken token)
    {
        var receiptPath = ReceiptPath(path);
        if (receiptPath == null || !RegularDirectory(artworkDirectory) || !RegularDirectory(Path.GetDirectoryName(path)!) ||
            !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return;
        Directory.CreateDirectory(_receipts);
        if (!RegularDirectory(_receipts)) return;
        var original = Stamp.Read(path);
        var staged = path + ".optimizing";
        var journal = receiptPath + ".tmp";
        try
        {
            File.Delete(staged);
            File.Delete(journal);
            if (ReadReceipt(receiptPath)?.Stored == original) return;
            token.ThrowIfCancellationRequested();
            var isLogo = Path.GetExtension(path) == ".png";
            if (!Encode(path, staged, isLogo)) return;
            token.ThrowIfCancellationRequested();
            var candidate = Stamp.Read(staged);
            var smaller = candidate.Size > 0 && candidate.Size < original.Size;
            if (smaller && !Validate(staged)) return;
            var receipt = new Receipt(original.Size, smaller ? candidate : original);
            File.WriteAllBytes(journal, JsonSerializer.SerializeToUtf8Bytes(receipt));
            lock (publishLock)
            {
                token.ThrowIfCancellationRequested();
                // A concurrent Steam refresh supersedes the bytes we decoded.
                if (Stamp.Read(path) != original) return;
                // Record the candidate first. After interruption only a matching installed stamp counts.
                File.Move(journal, receiptPath, true);
                if (smaller) File.Move(staged, path, true);
            }
        }
        finally
        {
            File.Delete(staged);
            File.Delete(journal);
        }
    }

    private static bool Encode(string path, string staged, bool isLogo)
    {
        using var codec = SKCodec.Create(path);
        if (codec == null || codec.FrameCount > 1 || codec.EncodedOrigin != SKEncodedOrigin.TopLeft) return false;
        var source = Launcher.ReadArtworkDimensions(codec);
        if (!isLogo && source.AlphaType != SKAlphaType.Opaque) return false;
        var folder = Path.GetFileName(Path.GetDirectoryName(path));
        var bounds = folder switch
        {
            "backdrops" => (1920, 1080),
            "shelf-backdrops" => (640, 360),
            "portraits" => (600, 900),
            "icons" => (256, 256),
            _ => (920, 430)
        };
        var scale = isLogo ? 1d : Math.Min(1, Math.Min((double)bounds.Item1 / source.Width, (double)bounds.Item2 / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var decoded = codec.GetScaledDimensions((float)scale);
        var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888,
            isLogo ? SKAlphaType.Unpremul : SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success) return false;
        using var resized = decoded.Width == width && decoded.Height == height ? null :
            bitmap.Resize(info.WithSize(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        if (resized == null && (decoded.Width != width || decoded.Height != height)) return false;
        using var data = (resized ?? bitmap).Encode(isLogo ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 84);
        if (data == null) return false;
        using var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        data.SaveTo(stream);
        return true;
    }

    private static bool Validate(string path)
    {
        using var codec = SKCodec.Create(path);
        if (codec == null) return false;
        var info = Launcher.ReadArtworkDimensions(codec).WithColorType(SKColorType.Rgba8888);
        using var bitmap = new SKBitmap(info);
        return bitmap.GetPixels() != IntPtr.Zero && codec.GetPixels(info, bitmap.GetPixels()) == SKCodecResult.Success;
    }
}
