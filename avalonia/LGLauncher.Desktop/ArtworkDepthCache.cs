using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using SkiaSharp;

namespace LGLauncher;

internal static class ArtworkDepthCache
{
    internal const string Extension = ".layers";
    // Change the version when the reconstruction algorithm or layout changes.
    private const int Version = 1;

    internal static bool TryRead(string path, byte[] map, SKBitmap artwork, SKBitmap background, SKBitmap layers,
        CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        try
        {
            using var input = File.OpenRead(path);
            using var reader = new BinaryReader(input);
            if (reader.ReadInt32() != Version || reader.ReadInt32() != artwork.Width || reader.ReadInt32() != artwork.Height)
                return false;
            if (!reader.ReadBytes(32).AsSpan().SequenceEqual(SHA256.HashData(map))) return false;
            var checksum = reader.ReadBytes(32);
            var start = input.Position;
            if (input.Length - start > 2L * layers.ByteCount + 65536) return false;
            if (!checksum.AsSpan().SequenceEqual(SHA256.HashData(input))) return false;
            input.Position = start;
            token.ThrowIfCancellationRequested();
            using var stream = new ZLibStream(input, CompressionMode.Decompress);
            stream.ReadExactly(layers.GetPixelSpan());
            token.ThrowIfCancellationRequested();
            stream.ReadExactly(background.GetPixelSpan());
            if (stream.ReadByte() != -1) throw new InvalidDataException();
            ApplyDifference(background.GetPixelSpan(), artwork.GetPixelSpan());
            background.NotifyPixelsChanged();
            layers.NotifyPixelsChanged();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // A short read can leave a partially decoded difference in the destination.
            artwork.GetPixelSpan().CopyTo(background.GetPixelSpan());
            return false;
        }
    }

    internal static void Save(string path, byte[] map, SKBitmap artwork, SKBitmap background, SKBitmap layers,
        CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using var writer = new BinaryWriter(output);
                writer.Write(Version);
                writer.Write(artwork.Width);
                writer.Write(artwork.Height);
                writer.Write(SHA256.HashData(map));
                var checksumPosition = output.Position;
                writer.Write(new byte[32]);
                using (var stream = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
                {
                    stream.Write(layers.GetPixelSpan());
                    // Reuse a small buffer. Most of the plate matches the artwork exactly.
                    var block = new byte[65536];
                    var pixels = background.GetPixelSpan();
                    var original = artwork.GetPixelSpan();
                    for (var offset = 0; offset < pixels.Length; offset += block.Length)
                    {
                        token.ThrowIfCancellationRequested();
                        var part = block.AsSpan(0, Math.Min(block.Length, pixels.Length - offset));
                        pixels.Slice(offset, part.Length).CopyTo(part);
                        ApplyDifference(part, original[offset..]);
                        stream.Write(part);
                    }
                }
                output.Position = checksumPosition + 32;
                var checksum = SHA256.HashData(output);
                output.Position = checksumPosition;
                writer.Write(checksum);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The frame is still usable if the profile is read-only or storage is full.
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static void ApplyDifference(Span<byte> target, ReadOnlySpan<byte> original)
    {
        var i = 0;
        for (; i <= target.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            var difference = new Vector<byte>(target[i..]) ^ new Vector<byte>(original[i..]);
            difference.CopyTo(target[i..]);
        }
        for (; i < target.Length; i++)
        {
            target[i] ^= original[i];
        }
    }
}
