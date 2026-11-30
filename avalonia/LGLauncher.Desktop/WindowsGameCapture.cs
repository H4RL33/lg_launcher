using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LGLauncher;

internal sealed record CapturePixels(int Width, int Height, bool Hdr, byte[] Bytes)
{
    internal int Stride => checked(Width * (Hdr ? 8 : 4));
}

internal static unsafe class WindowsGameCapture
{
    private const string CaptureNamespace = "Windows.Graphics.Capture.";
    private const uint Bgra8 = 87;
    private const uint RgbaHalf = 10;
    private const int DxgiNotFound = unchecked((int)0x887A0002);
    private static readonly Guid CaptureItemInterop = new("3628e81b-3cac-4c60-b7f4-23ce0e0c3356");
    private static readonly Guid CaptureItem = new("79c3f95b-31f7-4ec2-a464-632ef5d30760");
    private static readonly Guid CaptureFramePoolStatics2 = new("589b103f-6bbc-5df5-a991-02e28b3b66d5");
    private static readonly Guid CaptureSessionStatics = new("2224a540-5974-49aa-b232-0882536f4cb5");
    private static readonly Guid CaptureSession2 = new("2c39ae40-7d2e-5044-804e-8b6799d4cf9e");
    private static readonly Guid DxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
    private static readonly Guid DxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");
    private static readonly Guid DxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid DxgiOutput6 = new("068346e8-aaec-4b84-add7-137f513f77a1");
    private static readonly Guid D3DTexture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    internal static bool IsAvailable => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362);

    internal static CapturePixels Capture(CaptureWindow target, Func<bool> isCurrent, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!isCurrent()) throw new OperationCanceledException();
        if (GetWindowDisplayAffinity(target.Handle, out var affinity) && affinity != 0)
            throw new InvalidOperationException("This window is protected from capture.");

        NativeCaptureCom.Check(RoInitialize(1)); // RO_INIT_MULTITHREADED, called on a worker.
        try
        {
            using var statics = ActivationFactory(CaptureNamespace + "GraphicsCaptureSession", CaptureSessionStatics);
            byte supported;
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, byte*, int>)statics.Method(6))(statics.Handle, &supported));
            if (supported == 0) throw new NotSupportedException("Windows Graphics Capture is unavailable.");

            using var item = CreateItem(target.Handle);
            var hdr = !IsSdrDisplay(target.Handle);
            using var device = CreateDevice(out var context);
            using (context)
            using (var dxgi = device.Query(DxgiDevice))
            {
                NativeCaptureCom.Check(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Handle, out var deviceHandle));
                using var graphicsDevice = new NativeCaptureCom(deviceHandle);
                using var pool = CreateFramePool(item, graphicsDevice, hdr);
                using var session = StartSession(pool, item, isCurrent, cancellation);
                using var frame = WaitForFrame(pool, isCurrent, cancellation);
                return ReadFrame(frame, device, context, hdr);
            }
        }
        finally
        {
            RoUninitialize();
        }
    }

    private static NativeCaptureCom ActivationFactory(string className, Guid iid)
    {
        NativeCaptureCom.Check(WindowsCreateString(className, (uint)className.Length, out var name));
        try
        {
            NativeCaptureCom.Check(RoGetActivationFactory(name, in iid, out var result));
            return new NativeCaptureCom(result);
        }
        finally
        {
            WindowsDeleteString(name);
        }
    }

    private static NativeCaptureCom CreateItem(nint window)
    {
        using var factory = ActivationFactory(CaptureNamespace + "GraphicsCaptureItem", CaptureItemInterop);
        var iid = CaptureItem;
        nint item;
        // IGraphicsCaptureItemInterop::CreateForWindow
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)factory.Method(3))(
            factory.Handle, window, &iid, &item));
        return new NativeCaptureCom(item);
    }

    private static NativeCaptureCom CreateDevice(out NativeCaptureCom context)
    {
        const uint bgraSupport = 0x20;
        const uint sdkVersion = 7;
        const uint hardware = 1, warp = 5;
        var result = D3D11CreateDevice(0, hardware, 0, bgraSupport, 0, 0, sdkVersion, out var device, 0, out var immediateContext);
        if (result < 0)
            NativeCaptureCom.Check(D3D11CreateDevice(0, warp, 0, bgraSupport, 0, 0, sdkVersion, out device, 0, out immediateContext));
        context = new NativeCaptureCom(immediateContext);
        return new NativeCaptureCom(device);
    }

    private static NativeCaptureCom CreateFramePool(NativeCaptureCom item, NativeCaptureCom device, bool hdr)
    {
        SizeInt size;
        // IGraphicsCaptureItem::get_Size, IDirect3D11CaptureFramePoolStatics2::CreateFreeThreaded
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, SizeInt*, int>)item.Method(7))(item.Handle, &size));
        if (size.Width <= 0 || size.Height <= 0) throw new InvalidOperationException("The game window has no visible area.");

        using var statics = ActivationFactory(CaptureNamespace + "Direct3D11CaptureFramePool", CaptureFramePoolStatics2);
        nint pool;
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, int, SizeInt, nint*, int>)statics.Method(6))(
            statics.Handle, device.Handle, hdr ? RgbaHalf : Bgra8, 1, size, &pool));
        return new NativeCaptureCom(pool, closable: true);
    }

    private static NativeCaptureCom StartSession(NativeCaptureCom pool, NativeCaptureCom item, Func<bool> isCurrent, CancellationToken cancellation)
    {
        nint sessionHandle;
        // IDirect3D11CaptureFramePool::CreateCaptureSession
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)pool.Method(10))(
            pool.Handle, item.Handle, &sessionHandle));
        var session = new NativeCaptureCom(sessionHandle, closable: true);
        try
        {
            using var cursorSettings = session.TryQuery(CaptureSession2);
            if (cursorSettings != null)
                NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, byte, int>)cursorSettings.Method(7))(cursorSettings.Handle, 0));
            cancellation.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException();
            // IGraphicsCaptureSession::StartCapture. Leave the Windows capture border at its default.
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, int>)session.Method(6))(session.Handle));
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private static NativeCaptureCom WaitForFrame(NativeCaptureCom pool, Func<bool> isCurrent, CancellationToken cancellation)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(2))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException();
            nint frame;
            // IDirect3D11CaptureFramePool::TryGetNextFrame
            NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)pool.Method(7))(pool.Handle, &frame));
            if (frame != 0) return new NativeCaptureCom(frame, closable: true);
            Thread.Sleep(12);
        }
        throw new TimeoutException("Windows did not return a frame from the game window.");
    }

    private static CapturePixels ReadFrame(NativeCaptureCom frame, NativeCaptureCom device, NativeCaptureCom context, bool hdr)
    {
        SizeInt size;
        nint surfaceHandle;
        // IDirect3D11CaptureFrame::get_ContentSize and get_Surface
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, SizeInt*, int>)frame.Method(8))(frame.Handle, &size));
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint*, int>)frame.Method(6))(frame.Handle, &surfaceHandle));
        using var surface = new NativeCaptureCom(surfaceHandle);
        using var access = surface.Query(DxgiInterfaceAccess);
        var textureId = D3DTexture2D;
        nint textureHandle;
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)access.Method(3))(
            access.Handle, &textureId, &textureHandle));
        using var texture = new NativeCaptureCom(textureHandle);

        TextureDescription description;
        // CopyResource requires a staging texture matching the entire sampled surface.
        ((delegate* unmanaged[Stdcall]<nint, TextureDescription*, void>)texture.Method(10))(texture.Handle, &description);
        if (description.Format != (hdr ? RgbaHalf : Bgra8) ||
            size.Width <= 0 || size.Height <= 0 || size.Width > description.Width || size.Height > description.Height)
            throw new InvalidOperationException("The game window changed size during capture. Press F12 again.");
        description.Usage = 3; // D3D11_USAGE_STAGING
        description.BindFlags = 0;
        description.CpuAccessFlags = 0x20000; // D3D11_CPU_ACCESS_READ
        description.MiscFlags = 0;
        nint stagingHandle;
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, TextureDescription*, nint, nint*, int>)device.Method(5))(
            device.Handle, &description, 0, &stagingHandle));
        using var staging = new NativeCaptureCom(stagingHandle);
        ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)context.Method(47))(context.Handle, staging.Handle, texture.Handle);
        return ReadStagingPixels(context, staging, size, hdr);
    }

    private static CapturePixels ReadStagingPixels(NativeCaptureCom context, NativeCaptureCom staging, SizeInt size, bool hdr)
    {
        MappedResource map;
        const uint mapRead = 1;
        // ID3D11DeviceContext::Map and Unmap
        NativeCaptureCom.Check(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, MappedResource*, int>)context.Method(14))(
            context.Handle, staging.Handle, 0, mapRead, 0, &map));
        try
        {
            var stride = checked(size.Width * (hdr ? 8 : 4));
            var image = new CapturePixels(size.Width, size.Height, hdr, new byte[checked(stride * size.Height)]);
            for (var row = 0; row < size.Height; row++)
            {
                var source = new ReadOnlySpan<byte>((byte*)map.Pixels + row * (long)map.RowPitch, stride);
                source.CopyTo(image.Bytes.AsSpan(row * stride, stride));
            }
            return image;
        }
        finally
        {
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)context.Method(15))(context.Handle, staging.Handle, 0);
        }
    }

    private static bool IsSdrDisplay(nint window)
    {
        var monitor = MonitorFromWindow(window, 2); // MONITOR_DEFAULTTONEAREST
        if (monitor == 0 || CreateDXGIFactory1(in DxgiFactory1, out var factoryHandle) < 0) return false;
        using var factory = new NativeCaptureCom(factoryHandle);
        for (uint adapterIndex = 0; ; adapterIndex++)
        {
            nint adapterHandle;
            var result = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)factory.Method(12))(factory.Handle, adapterIndex, &adapterHandle);
            if (result == DxgiNotFound) return false;
            NativeCaptureCom.Check(result);
            using var adapter = new NativeCaptureCom(adapterHandle);
            for (uint outputIndex = 0; ; outputIndex++)
            {
                nint outputHandle;
                result = ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)adapter.Method(7))(adapter.Handle, outputIndex, &outputHandle);
                if (result == DxgiNotFound) break;
                NativeCaptureCom.Check(result);
                using var output = new NativeCaptureCom(outputHandle);
                using var output6 = output.TryQuery(DxgiOutput6);
                if (output6 == null) continue;
                OutputDescription description;
                result = ((delegate* unmanaged[Stdcall]<nint, OutputDescription*, int>)output6.Method(27))(output6.Handle, &description);
                // Only use the 8-bit pipeline when DXGI identifies the target as standard SDR.
                if (result >= 0 && description.Monitor == monitor) return description.ColorSpace == 0;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SizeInt { public int Width; public int Height; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TextureDescription
    {
        public uint Width;
        public uint Height;
        public uint MipLevels;
        public uint ArraySize;
        public uint Format;
        public uint SampleCount;
        public uint SampleQuality;
        public uint Usage;
        public uint BindFlags;
        public uint CpuAccessFlags;
        public uint MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedResource { public nint Pixels; public uint RowPitch; public uint DepthPitch; }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDescription
    {
        public fixed char DeviceName[32];
        public fixed int DesktopCoordinates[4];
        public int AttachedToDesktop;
        public int Rotation;
        public nint Monitor;
        public uint BitsPerColor;
        public int ColorSpace;
        public fixed float PrimariesWhitePointAndLuminance[11];
    }

    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoInitialize(uint type);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern void RoUninitialize();
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, uint length, out nint text);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int WindowsDeleteString(nint text);
    [DllImport("combase.dll", ExactSpelling = true)]
    private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint result);
    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int D3D11CreateDevice(nint adapter, uint driverType, nint software, uint flags,
        nint featureLevels, uint featureLevelCount, uint sdkVersion, out nint device, nint featureLevel, out nint context);
    [DllImport("d3d11.dll", ExactSpelling = true)]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(nint dxgiDevice, out nint graphicsDevice);
    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid iid, out nint factory);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowDisplayAffinity(nint window, out uint affinity);
}

// Owns one native reference. WinRT capture leases also require IClosable::Close.
internal sealed unsafe class NativeCaptureCom(nint handle, bool closable = false) : IDisposable
{
    private static readonly Guid Closable = new("30d5a829-7fa4-4026-83bb-d75bae4ea99e");
    internal nint Handle { get; private set; } = handle != 0 ? handle : throw new InvalidOperationException("Windows returned an empty capture interface.");

    internal nint Method(int slot) => (*(nint**)Handle)[slot];

    internal NativeCaptureCom Query(Guid iid)
    {
        Check(Marshal.QueryInterface(Handle, in iid, out var result));
        return new NativeCaptureCom(result);
    }

    internal NativeCaptureCom? TryQuery(Guid iid) =>
        Marshal.QueryInterface(Handle, in iid, out var result) >= 0 ? new NativeCaptureCom(result) : null;

    internal static void Check(int result)
    {
        if (result < 0) Marshal.ThrowExceptionForHR(result, -1);
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        if (closable)
        {
            using var lease = TryQuery(Closable);
            if (lease != null) _ = ((delegate* unmanaged[Stdcall]<nint, int>)lease.Method(6))(lease.Handle);
        }
        Marshal.Release(Handle);
        Handle = 0;
    }
}
