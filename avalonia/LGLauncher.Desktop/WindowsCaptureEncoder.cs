using System.Runtime.InteropServices;

namespace LGLauncher;

internal static unsafe class WindowsCaptureEncoder
{
    private static readonly Guid WicFactory = new("cacaf262-9370-4615-a13b-9f5539da4c0a");
    private static readonly Guid WicFactoryInterface = new("ec5ec8a9-c395-4314-9c77-54d7a935ff70");
    private static readonly Guid PngContainer = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");
    private static readonly Guid JpegXrContainer = new("57a37caa-367a-4540-916b-f183c5093a4b");
    private static readonly Guid Bgra8 = new("6fddc324-4e03-4bfe-b185-3d77768dc90f");
    private static readonly Guid RgbaHalf = new("6fddc324-4e03-4bfe-b185-3d77768dc93a");

    internal static byte[] CreateSdrPreview(string jxrPath, int maxDimension, CancellationToken cancellation)
    {
        if (maxDimension <= 0) throw new ArgumentOutOfRangeException(nameof(maxDimension));
        cancellation.ThrowIfCancellationRequested();
        return CreateSdrPreview(ReadJpegXr(jxrPath), maxDimension, cancellation);
    }

    internal static byte[] CreateSdrPreview(ReadOnlySpan<byte> jxrBytes, int maxDimension, CancellationToken cancellation)
    {
        if (maxDimension <= 0) throw new ArgumentOutOfRangeException(nameof(maxDimension));
        cancellation.ThrowIfCancellationRequested();
        return CreateSdrPreview(ReadJpegXr(jxrBytes), maxDimension, cancellation);
    }

    private static byte[] CreateSdrPreview(CapturePixels original, int maxDimension, CancellationToken cancellation)
    {
        var preview = ToneMap(original, maxDimension, cancellation);
        cancellation.ThrowIfCancellationRequested();
        var png = EncodeInMemory(preview, 100);
        cancellation.ThrowIfCancellationRequested();
        return png;
    }

    internal static CapturePixels ReadJpegXr(string path)
    {
        NativeCaptureCom.Check(CoInitializeEx(0, 0));
        try
        {
            using var factory = CreateFactory();
            nint decoderHandle;
            fixed (char* fileName = NativeFilePath(path))
            {
                const uint read = 0x80000000; // GENERIC_READ
                // IWICImagingFactory::CreateDecoderFromFilename. Metadata is read on demand.
                NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, char*, nint, uint, uint, nint*, int>)factory.Method(3))(
                    factory.Handle, fileName, 0, read, 0, &decoderHandle));
            }
            using var decoder = new NativeCaptureCom(decoderHandle);
            return DecodeJpegXr(decoder);
        }
        finally
        {
            CoUninitialize();
        }
    }

    private static CapturePixels ReadJpegXr(ReadOnlySpan<byte> data)
    {
        NativeCaptureCom.Check(CoInitializeEx(0, 0));
        try
        {
            NativeCaptureCom.Check(CreateStreamOnHGlobal(0, true, out var streamHandle));
            using var stream = new NativeCaptureCom(streamHandle);
            fixed (byte* bytes = data)
            {
                uint written;
                NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)stream.Method(4))(
                    stream.Handle, bytes, (uint)data.Length, &written));
                if (written != data.Length) throw new IOException("Could not stage JPEG XR image data for decoding.");
            }
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, long, uint, long*, int>)stream.Method(5))(stream.Handle, 0, 0, null));
            using var factory = CreateFactory();
            nint decoderHandle;
            // IWICImagingFactory::CreateDecoderFromStream
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint, uint, nint*, int>)factory.Method(4))(
                factory.Handle, stream.Handle, 0, 0, &decoderHandle));
            using var decoder = new NativeCaptureCom(decoderHandle);
            return DecodeJpegXr(decoder);
        }
        finally
        {
            CoUninitialize();
        }
    }

    private static CapturePixels DecodeJpegXr(NativeCaptureCom decoder)
    {
        Guid container;
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, int>)decoder.Method(5))(decoder.Handle, &container));
        if (container != JpegXrContainer) throw new InvalidDataException("The original is not JPEG XR.");

        nint frameHandle;
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)decoder.Method(13))(decoder.Handle, 0, &frameHandle));
        using var frame = new NativeCaptureCom(frameHandle);
        return ReadHalfFloatPixels(frame);
    }

    private static CapturePixels ReadHalfFloatPixels(NativeCaptureCom frame)
    {
        uint width, height;
        Guid format;
        // IWICBitmapSource::GetSize and GetPixelFormat.
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)frame.Method(3))(frame.Handle, &width, &height));
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, int>)frame.Method(4))(frame.Handle, &format));
        if (format != RgbaHalf) throw new InvalidDataException("The original does not contain a half-float RGBA capture.");
        if (width == 0 || height == 0 || (ulong)width * height > 64_000_000)
            throw new InvalidDataException("The capture is too large to create a preview.");

        var image = new CapturePixels((int)width, (int)height, true, new byte[width * height * 8]);
        fixed (byte* pixels = image.Bytes)
        {
            // IWICBitmapSource::CopyPixels. Read the exact half-float values for tone mapping.
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, byte*, int>)frame.Method(7))(
                frame.Handle, 0, (uint)image.Stride, (uint)image.Bytes.Length, pixels));
        }
        return image;
    }

    private static CapturePixels ToneMap(CapturePixels source, int maxDimension, CancellationToken cancellation)
    {
        var scale = Math.Min(1d, maxDimension / (double)Math.Max(source.Width, source.Height));
        var width = Math.Max(1, (int)Math.Round(source.Width * scale));
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));
        var preview = new CapturePixels(width, height, false, new byte[checked(width * height * 4)]);
        var pixels = MemoryMarshal.Cast<byte, Half>(source.Bytes);

        for (var y = 0; y < height; y++)
        {
            cancellation.ThrowIfCancellationRequested();
            var sourceY = Math.Clamp((y + 0.5f) * source.Height / height - 0.5f, 0, source.Height - 1);
            var top = (int)sourceY;
            var bottom = Math.Min(top + 1, source.Height - 1);
            for (var x = 0; x < width; x++)
            {
                var sourceX = Math.Clamp((x + 0.5f) * source.Width / width - 0.5f, 0, source.Width - 1);
                var left = (int)sourceX;
                var right = Math.Min(left + 1, source.Width - 1);
                var topLeft = (top * source.Width + left) * 4;
                var topRight = (top * source.Width + right) * 4;
                var bottomLeft = (bottom * source.Width + left) * 4;
                var bottomRight = (bottom * source.Width + right) * 4;
                var horizontal = sourceX - left;
                var vertical = sourceY - top;
                var red = Interpolate(pixels, topLeft, topRight, bottomLeft, bottomRight, horizontal, vertical);
                var green = Interpolate(pixels, topLeft + 1, topRight + 1, bottomLeft + 1, bottomRight + 1, horizontal, vertical);
                var blue = Interpolate(pixels, topLeft + 2, topRight + 2, bottomLeft + 2, bottomRight + 2, horizontal, vertical);
                // scRGB is linear Rec.709. Apply Reinhard to luminance, then encode the SDR sRGB transfer curve.
                var luminance = Math.Max(0, 0.2126f * red + 0.7152f * green + 0.0722f * blue);
                var divisor = Math.Max(1 + luminance, Math.Max(red, Math.Max(green, blue)));
                var offset = (y * width + x) * 4;
                preview.Bytes[offset] = Srgb(blue / divisor);
                preview.Bytes[offset + 1] = Srgb(green / divisor);
                preview.Bytes[offset + 2] = Srgb(red / divisor);
                var alpha = Interpolate(pixels, topLeft + 3, topRight + 3, bottomLeft + 3, bottomRight + 3, horizontal, vertical);
                preview.Bytes[offset + 3] = (byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255);
            }
        }
        return preview;
    }

    private static float Interpolate(ReadOnlySpan<Half> pixels, int topLeft, int topRight, int bottomLeft, int bottomRight,
        float horizontal, float vertical)
    {
        var top = float.Lerp(Finite(pixels[topLeft]), Finite(pixels[topRight]), horizontal);
        var bottom = float.Lerp(Finite(pixels[bottomLeft]), Finite(pixels[bottomRight]), horizontal);
        return float.Lerp(top, bottom, vertical);
    }

    private static float Finite(Half value) => Half.IsFinite(value) ? (float)value : 0;

    private static byte Srgb(float linear)
    {
        linear = Math.Clamp(linear, 0, 1);
        var encoded = linear <= 0.0031308f ? 12.92f * linear : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
        return (byte)Math.Round(encoded * 255);
    }

    internal static void Write(string path, CapturePixels image, int quality = 100)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        NativeCaptureCom.Check(CoInitializeEx(0, 0)); // COINIT_MULTITHREADED, called on a worker.
        try
        {
            const uint writeMode = 0x1011; // STGM_CREATE | STGM_SHARE_EXCLUSIVE | STGM_WRITE
            NativeCaptureCom.Check(SHCreateStreamOnFileEx(NativeFilePath(path), writeMode, 0, true, 0, out var streamHandle));
            using var stream = new NativeCaptureCom(streamHandle);
            Encode(stream, image, quality);
        }
        finally
        {
            CoUninitialize();
        }
    }

    internal static byte[] EncodeJpegXr(CapturePixels image, int quality)
    {
        if (!image.Hdr) throw new ArgumentException("JPEG XR sharing requires a half-float RGBA capture.", nameof(image));
        ArgumentOutOfRangeException.ThrowIfLessThan(quality, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quality, 100);
        return EncodeInMemory(image, quality);
    }

    private static byte[] EncodeInMemory(CapturePixels image, int quality)
    {
        NativeCaptureCom.Check(CoInitializeEx(0, 0));
        try
        {
            NativeCaptureCom.Check(CreateStreamOnHGlobal(0, true, out var streamHandle));
            using var stream = new NativeCaptureCom(streamHandle);
            Encode(stream, image, quality);
            long length;
            var seek = (delegate* unmanaged[Stdcall]<nint, long, uint, long*, int>)stream.Method(5);
            NativeCaptureCom.Check(seek(stream.Handle, 0, 2, &length)); // IStream::Seek, STREAM_SEEK_END
            NativeCaptureCom.Check(seek(stream.Handle, 0, 0, null)); // STREAM_SEEK_SET
            var data = new byte[checked((int)length)];
            fixed (byte* bytes = data)
            {
                uint read;
                NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, byte*, uint, uint*, int>)stream.Method(3))(
                    stream.Handle, bytes, (uint)data.Length, &read));
                if (read != data.Length) throw new IOException("Windows returned an incomplete preview image.");
            }
            return data;
        }
        finally
        {
            CoUninitialize();
        }
    }

    private static void Encode(NativeCaptureCom stream, CapturePixels image, int quality)
    {
        using var factory = CreateFactory();
        var container = image.Hdr ? JpegXrContainer : PngContainer;
        nint encoderHandle;
        // IWICImagingFactory::CreateEncoder, IWICBitmapEncoder::Initialize and Commit.
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint, nint*, int>)factory.Method(8))(
            factory.Handle, &container, 0, &encoderHandle));
        using var encoder = new NativeCaptureCom(encoderHandle);
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int>)encoder.Method(3))(encoder.Handle, stream.Handle, 2));
        WriteFrame(encoder, image, quality);
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, int>)encoder.Method(11))(encoder.Handle));
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)stream.Method(8))(stream.Handle, 0));
    }

    private static NativeCaptureCom CreateFactory()
    {
        NativeCaptureCom.Check(CoCreateInstance(in WicFactory, 0, 1, in WicFactoryInterface, out var handle));
        return new NativeCaptureCom(handle);
    }

    private static string NativeFilePath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (fullPath.Length < 260 || fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            fullPath.StartsWith(@"\\.\", StringComparison.Ordinal)) return fullPath;

        // WIC and shell streams need the extended prefix for long paths from a redirected Pictures folder.
        return fullPath.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + fullPath[2..] : @"\\?\" + fullPath;
    }

    private static void WriteFrame(NativeCaptureCom encoder, CapturePixels image, int quality)
    {
        nint frameHandle, optionsHandle;
        // IWICBitmapEncoder::CreateNewFrame
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint*, nint*, int>)encoder.Method(10))(
            encoder.Handle, &frameHandle, &optionsHandle));
        using var frame = new NativeCaptureCom(frameHandle);
        using var options = optionsHandle == 0 ? null : new NativeCaptureCom(optionsHandle);
        if (image.Hdr)
        {
            if (options == null) throw new InvalidOperationException("Windows did not expose JPEG XR encoding options.");
            SetJpegXrQuality(options, quality);
        }
        // IWICBitmapFrameEncode::Initialize, SetSize and SetPixelFormat.
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)frame.Method(3))(frame.Handle, optionsHandle));
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)frame.Method(4))(
            frame.Handle, (uint)image.Width, (uint)image.Height));
        var expected = image.Hdr ? RgbaHalf : Bgra8;
        var format = expected;
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, int>)frame.Method(6))(frame.Handle, &format));
        if (format != expected) throw new InvalidOperationException("The image encoder cannot preserve the captured pixel format.");

        fixed (byte* pixels = image.Bytes)
        {
            // IWICBitmapFrameEncode::WritePixels and Commit.
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, uint, byte*, int>)frame.Method(10))(
                frame.Handle, (uint)image.Height, (uint)image.Stride, (uint)image.Bytes.Length, pixels));
        }
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, int>)frame.Method(12))(frame.Handle));
    }

    private static void SetJpegXrQuality(NativeCaptureCom options, int quality)
    {
        const ushort booleanType = 11; // VT_BOOL
        const ushort floatType = 4; // VT_R4
        var lossless = quality == 100;
        var value = lossless
            ? new EncoderVariant { Type = booleanType, BooleanValue = -1 } // VARIANT_TRUE
            : new EncoderVariant { Type = floatType, FloatValue = quality / 100f };
        fixed (char* name = lossless ? "Lossless" : "ImageQuality")
        {
            var property = new PropertyBag { Type = value.Type, Name = name };
            // IPropertyBag2::Write
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, uint, PropertyBag*, EncoderVariant*, int>)options.Method(4))(
                options.Handle, 1, &property, &value));
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyBag
    {
        public uint Kind;
        public ushort Type;
        public ushort ClipboardFormat;
        public uint Hint;
        public char* Name;
        public Guid ClassId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct EncoderVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public short BooleanValue;
        [FieldOffset(8)] public float FloatValue;
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint concurrency);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out nint result);
    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CreateStreamOnHGlobal(nint memory, [MarshalAs(UnmanagedType.Bool)] bool releaseMemory, out nint stream);
    [DllImport("shlwapi.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateStreamOnFileEx(string path, uint mode, uint attributes,
        [MarshalAs(UnmanagedType.Bool)] bool create, nint template, out nint stream);
}
