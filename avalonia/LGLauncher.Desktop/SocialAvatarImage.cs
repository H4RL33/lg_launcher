using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace LGLauncher;

internal static class SocialAvatarImage
{
    internal static async Task<byte[]> Import(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        var bytes = new byte[SocialAccountsClient.AvatarFileLimit];
        var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, token).ConfigureAwait(false);
        if (length == bytes.Length) throw new InvalidDataException("Choose an image under 100 KB.");
        return await Task.Run(() => Sample(bytes.AsSpan(0, length), token), token).ConfigureAwait(false);
    }

    private static byte[] Sample(ReadOnlySpan<byte> source, CancellationToken token)
    {
        using var data = SKData.CreateCopy(source);
        using var codec = SKCodec.Create(data);
        if (codec == null || codec.EncodedFormat is not (SKEncodedImageFormat.Png or SKEncodedImageFormat.Jpeg) ||
            codec.FrameCount > 1 || codec.Info.Width <= 0 || codec.Info.Height <= 0)
            throw new InvalidDataException("Choose a readable, static PNG or JPEG image.");

        const int side = SocialAccountsClient.AvatarSideLength;
        var scale = Math.Min(1f, side * 2f / Math.Max(codec.Info.Width, codec.Info.Height));
        var scaled = codec.GetScaledDimensions(scale);
        using var decoded = new SKBitmap();
        using var srgb = SKColorSpace.CreateSrgb();
        var info = new SKImageInfo(scaled.Width, scaled.Height, SKColorType.Rgba8888, SKAlphaType.Premul, srgb);
        if (!decoded.TryAllocPixels(info) || codec.GetPixels(info, decoded.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("Could not read that image.");
        token.ThrowIfCancellationRequested();

        using var resized = new SKBitmap(new SKImageInfo(side, side, SKColorType.Rgba8888, SKAlphaType.Premul, srgb));
        using var canvas = new SKCanvas(resized);
        using var image = SKImage.FromBitmap(decoded);
        canvas.Clear(SKColors.Transparent);
        canvas.Translate(side / 2f, side / 2f);
        Orient(canvas, codec.EncodedOrigin);
        var crop = Math.Min(decoded.Width, decoded.Height);
        var left = (decoded.Width - crop) / 2f;
        var top = (decoded.Height - crop) / 2f;
        canvas.DrawImage(image, SKRect.Create(left, top, crop, crop),
            SKRect.Create(-side / 2f, -side / 2f, side, side), new SKSamplingOptions(SKFilterMode.Linear));
        canvas.Flush();

        var pixels = new byte[SocialAccountsClient.AvatarPixelBytes];
        var index = 0;
        foreach (var color in resized.Pixels)
        {
            pixels[index++] = color.Red;
            pixels[index++] = color.Green;
            pixels[index++] = color.Blue;
            pixels[index++] = color.Alpha;
        }
        return pixels;
    }

    private static void Orient(SKCanvas canvas, SKEncodedOrigin origin)
    {
        if (origin is SKEncodedOrigin.BottomRight or SKEncodedOrigin.BottomLeft) canvas.RotateDegrees(180);
        if (origin is SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom) canvas.RotateDegrees(90);
        if (origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.LeftBottom) canvas.RotateDegrees(-90);
        if (origin is SKEncodedOrigin.TopRight or SKEncodedOrigin.BottomLeft or SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightBottom)
            canvas.Scale(-1, 1);
    }

    internal static WriteableBitmap Render(byte[] pixels)
    {
        const int side = SocialAccountsClient.AvatarSideLength;
        var bitmap = new WriteableBitmap(new PixelSize(side, side), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Unpremul);
        using var framebuffer = bitmap.Lock();
        for (var row = 0; row < side; row++)
            Marshal.Copy(pixels, row * side * 4, IntPtr.Add(framebuffer.Address, row * framebuffer.RowBytes), side * 4);
        return bitmap;
    }
}
