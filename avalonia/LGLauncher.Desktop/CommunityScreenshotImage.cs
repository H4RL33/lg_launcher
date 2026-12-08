#nullable enable

using ImageMagick;
using System.Runtime.InteropServices;

namespace LGLauncher;

internal sealed record EncodedCommunityScreenshot(byte[] Bytes, string MediaType, uint Width, uint Height);

internal static class CommunityScreenshotImage
{
    private const uint MaxSide = 8192;
    private const uint MaxPixels = 40_000_000;
    private const uint PreviewSide = 1440;

    internal static EncodedCommunityScreenshot EncodeSdr(Stream original, uint longestEdge, int quality, MagickFormat format = MagickFormat.Png)
    {
        var settings = new MagickReadSettings { Format = format };
        using var image = ReadBounded(original, settings);
        Resize(image, longestEdge);
        image.Strip();
        image.Quality = (uint)Math.Clamp(quality, 1, 100);
        var bytes = image.ToByteArray(MagickFormat.Avif);
        return new(bytes, SocialAccountsClient.AvifMediaType, image.Width, image.Height);
    }

    internal static byte[] AvifPreview(byte[] avif)
    {
        using var stream = new MemoryStream(avif, writable: false);
        using var image = ReadBounded(stream, new MagickReadSettings { Format = MagickFormat.Avif });
        Resize(image, PreviewSide);
        image.Strip();
        return image.ToByteArray(MagickFormat.Png);
    }

    internal static CapturePixels ResizeHdr(CapturePixels source, uint longestEdge, CancellationToken token)
    {
        var originalEdge = Math.Max(source.Width, source.Height);
        if (longestEdge == 0 || longestEdge >= originalEdge)
        {
            return source;
        }
        var scale = (double)longestEdge / originalEdge;
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var resized = new CapturePixels(width, height, true, new byte[checked(width * height * 8)]);
        var input = MemoryMarshal.Cast<byte, Half>(source.Bytes);
        var output = MemoryMarshal.Cast<byte, Half>(resized.Bytes.AsSpan());
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var sourceY = Math.Clamp((y + .5f) * source.Height / height - .5f, 0, source.Height - 1);
            var top = (int)sourceY;
            var bottom = Math.Min(top + 1, source.Height - 1);
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp((x + .5f) * source.Width / width - .5f, 0, source.Width - 1);
                var left = (int)sourceX;
                var right = Math.Min(left + 1, source.Width - 1);
                for (var channel = 0; channel < 4; channel++)
                {
                    var topLeft = (top * source.Width + left) * 4 + channel;
                    var topRight = (top * source.Width + right) * 4 + channel;
                    var bottomLeft = (bottom * source.Width + left) * 4 + channel;
                    var bottomRight = (bottom * source.Width + right) * 4 + channel;
                    var upper = float.Lerp(Finite(input[topLeft]), Finite(input[topRight]), sourceX - left);
                    var lower = float.Lerp(Finite(input[bottomLeft]), Finite(input[bottomRight]), sourceX - left);
                    output[(y * width + x) * 4 + channel] = (Half)float.Lerp(upper, lower, sourceY - top);
                }
            }
        }
        return resized;

        static float Finite(Half value) => Half.IsFinite(value) ? (float)value : 0;
    }

    private static MagickImage ReadBounded(Stream source, MagickReadSettings settings)
    {
        using var imageInfo = new MagickImage();
        imageInfo.Ping(source, settings);
        if (imageInfo.Width is 0 or > MaxSide || imageInfo.Height is 0 or > MaxSide ||
            imageInfo.Width * imageInfo.Height > MaxPixels)
        {
            throw new InvalidDataException("Screenshot dimensions exceed the supported limit.");
        }
        source.Position = 0;
        return new MagickImage(source, settings);
    }

    private static void Resize(MagickImage image, uint longestEdge)
    {
        var currentSize = Math.Max(image.Width, image.Height);
        if (longestEdge == 0 || currentSize <= longestEdge)
        {
            return;
        }
        var scale = (double)longestEdge / currentSize;
        image.Resize(Math.Max(1, (uint)Math.Round(image.Width * scale)), Math.Max(1, (uint)Math.Round(image.Height * scale)));
    }
}
