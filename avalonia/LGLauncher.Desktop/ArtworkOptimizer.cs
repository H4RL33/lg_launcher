using System.Globalization;
using System.Text.Json;
using ImageMagick;
using SkiaSharp;

namespace LGLauncher;

internal sealed class ArtworkOptimizer(string artworkDirectory, object publishLock)
{
    internal sealed record ArtworkType(string Folder, string Title, SKSizeI Smallest, SKSizeI Balanced, SKSizeI Largest)
    {
        internal SKSizeI Bounds(string preset) => preset switch
        {
            "Smallest" => Smallest,
            "Largest" => Largest,
            _ => Balanced
        };

        internal ArtworkEncoding Settings(IEnumerable<ArtworkEncoding>? saved)
        {
            var match = saved?.FirstOrDefault(item => item?.Folder == Folder);
            var format = match != null && Formats.Contains(match.Format) ? match.Format : Folder == "logos" ? "PNG" : "JPEG";
            var quality = match is { Quality: >= 1 and <= 100 } ? match.Quality : 84;
            var resolution = match != null && Presets.Contains(match.Resolution) ? match.Resolution : "Balanced";
            return new(Folder, format, quality, resolution);
        }
    }

    internal static readonly string[] Formats = ["PNG", "JPEG", "WebP", "AVIF"];
    internal static readonly string[] Presets = ["Smallest", "Balanced", "Largest"];
    internal static readonly ArtworkType[] Types =
    [
        new("backdrops", "Backdrop artwork", new(1280, 720), new(1920, 1080), new(3840, 2160)),
        new("portraits", "Portrait artwork", new(300, 450), new(600, 900), new(1200, 1800)),
        new("logos", "Game logo", new(400, 192), new(800, 384), new(1600, 768)),
        new("icons", "Game icon", new(128, 128), new(256, 256), new(512, 512)),
        new("shelf-backdrops", "Recently played", new(320, 180), new(640, 360), new(1280, 720)),
        new("", "Store header", new(460, 215), new(920, 430), new(1840, 860))
    ];
    private readonly string _receipts = Path.Combine(Path.GetDirectoryName(artworkDirectory)!, "artwork-optimization");
    private sealed record Stamp(long Size, long Modified)
    {
        public static Stamp Read(string path)
        {
            var file = new FileInfo(path);
            return new(file.Length, file.LastWriteTimeUtc.Ticks);
        }
    }

    private sealed record Receipt(long Original, Stamp Stored, ArtworkEncoding? Settings = null);
    internal sealed record Reduction(long Original, long Reclaimed)
    {
        public double Percent => Original == 0 ? 0 : 100d * Reclaimed / Original;
    }
    internal sealed record Removal(IReadOnlyList<string> Paths, bool IsPartial);

    internal static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException;

    internal static bool RegularDirectory(string path) =>
        Directory.Exists(path) && !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    internal IEnumerable<string> FetchedFiles()
    {
        if (!RegularDirectory(artworkDirectory)) yield break;
        foreach (var type in Types)
        {
            var folder = type.Folder;
            var directory = Path.Combine(artworkDirectory, folder);
            if (!RegularDirectory(directory)) continue;
            var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var path in Directory.EnumerateFiles(directory, folder == "logos" ? "*.png" : "*.jpg", options))
            {
                if (ReceiptPath(path) != null) yield return path;
            }
        }
    }

    internal void RemoveUnusedDownloads(HashSet<int> retained, HashSet<int> retired, DateTime startup, CancellationToken token)
    {
        foreach (var path in FetchedFiles())
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                name != id.ToString(CultureInfo.InvariantCulture) || retained.Contains(id)) continue;
            try
            {
                lock (publishLock)
                {
                    token.ThrowIfCancellationRequested();
                    // Community pages can still be displaying a fresh download for a non-library game.
                    if (!retired.Contains(id) && File.GetLastWriteTimeUtc(path) >= startup) continue;
                    File.Delete(path);
                    if (RegularDirectory(_receipts)) File.Delete(ReceiptPath(path)!);
                }
            }
            catch (Exception error) when (IsFileError(error)) { }
        }
    }

    private string? ReceiptPath(string path)
    {
        var parts = Path.GetRelativePath(artworkDirectory, path).Split(Path.DirectorySeparatorChar);
        if (parts.Length is < 1 or > 2) return null;
        var folder = parts.Length == 1 ? "" : parts[0];
        var name = parts[^1];
        if (!Types.Any(type => type.Folder == folder) || Path.GetExtension(name) != (folder == "logos" ? ".png" : ".jpg") ||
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

    internal event Action<string>? Replaced;

    internal void Process(string path, CancellationToken token, IReadOnlyList<ArtworkEncoding>? settings = null)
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
            var folder = Path.GetDirectoryName(Path.GetRelativePath(artworkDirectory, path)) ?? "";
            var type = Types.Single(item => item.Folder == folder);
            var encoding = type.Settings(settings);
            var previous = MatchingReceipt(path, receiptPath);
            if (previous != null && (previous.Settings ?? type.Settings(null)) == encoding) return;
            token.ThrowIfCancellationRequested();
            if (!Encode(path, staged, encoding, type.Bounds(encoding.Resolution))) return;
            token.ThrowIfCancellationRequested();
            var candidate = Stamp.Read(staged);
            var smaller = candidate.Size > 0 && candidate.Size < original.Size;
            if (smaller && !Validate(staged)) return;
            var receipt = new Receipt(previous?.Original ?? original.Size, smaller ? candidate : original, encoding);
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
            if (smaller) Replaced?.Invoke(path);
        }
        finally
        {
            File.Delete(staged);
            File.Delete(journal);
        }
    }

    private static bool Encode(string path, string staged, ArtworkEncoding encoding, SKSizeI bounds)
    {
        using var file = File.OpenRead(path);
        using var avif = DecodeAvif(file);
        using var codec = SKCodec.Create(avif ?? (Stream)file);
        if (codec == null || codec.FrameCount > 1 || codec.EncodedOrigin != SKEncodedOrigin.TopLeft) return false;
        var source = Launcher.ReadArtworkDimensions(codec);
        var transparent = source.AlphaType != SKAlphaType.Opaque;
        if (transparent && encoding.Format == "JPEG") return false;
        var scale = Math.Min(1, Math.Min((double)bounds.Width / source.Width, (double)bounds.Height / source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var decoded = codec.GetScaledDimensions((float)scale);
        var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Rgba8888,
            transparent ? SKAlphaType.Unpremul : SKAlphaType.Opaque);
        using var bitmap = new SKBitmap(info);
        if (bitmap.GetPixels() == IntPtr.Zero || codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success) return false;
        using var resized = decoded.Width == width && decoded.Height == height ? null :
            bitmap.Resize(info.WithSize(width, height), new SKSamplingOptions(SKFilterMode.Linear));
        if (resized == null && (decoded.Width != width || decoded.Height != height)) return false;
        var format = encoding.Format switch
        {
            "JPEG" => SKEncodedImageFormat.Jpeg,
            "WebP" => SKEncodedImageFormat.Webp,
            _ => SKEncodedImageFormat.Png
        };
        using var data = (resized ?? bitmap).Encode(format, encoding.Quality);
        if (data == null) return false;
        using var stream = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (encoding.Format == "AVIF")
        {
            try
            {
                using var image = new MagickImage(data.ToArray(), MagickFormat.Png);
                image.Quality = (uint)encoding.Quality;
                image.Write(stream, MagickFormat.Avif);
            }
            catch (MagickException) { return false; }
        }
        else data.SaveTo(stream);
        return true;
    }

    // Cache keys keep their Steam filenames. Detect the payload before handing it to Skia.
    internal static MemoryStream? DecodeAvif(Stream stream)
    {
        Span<byte> header = stackalloc byte[12];
        var count = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        stream.Position = 0;
        if (count != header.Length || !header[4..].SequenceEqual("ftypavif"u8)) return null;
        try
        {
            var options = new MagickReadSettings { Format = MagickFormat.Avif };
            using var image = new MagickImage();
            image.Ping(stream, options);
            if (image.Width is 0 or > 3840 || image.Height is 0 or > 2160)
                throw new InvalidDataException("AVIF artwork exceeds the cache bounds.");
            stream.Position = 0;
            image.Read(stream, options);
            return new MemoryStream(image.ToByteArray(MagickFormat.Png), writable: false);
        }
        catch (MagickException error) { throw new InvalidDataException("Invalid AVIF artwork.", error); }
    }

    private static bool Validate(string path)
    {
        using var file = File.OpenRead(path);
        using var avif = DecodeAvif(file);
        using var codec = SKCodec.Create(avif ?? (Stream)file);
        if (codec == null) return false;
        var info = Launcher.ReadArtworkDimensions(codec).WithColorType(SKColorType.Rgba8888);
        using var bitmap = new SKBitmap(info);
        return bitmap.GetPixels() != IntPtr.Zero && codec.GetPixels(info, bitmap.GetPixels()) == SKCodecResult.Success;
    }
}
