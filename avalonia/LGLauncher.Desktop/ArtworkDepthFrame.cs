using Avalonia;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace LGLauncher;

internal sealed class ArtworkDepthFrame : IDisposable
{
    private const string ShaderSource = """
        uniform shader artwork;
        uniform shader depth;
        uniform float2 shift;

        half4 main(float2 position) {
            // The host already moves the foreground. Undo up to 80% for distant pixels.
            float2 travel = 0.80 * shift;
            // Trace front to back in steps of at most one DIP. A nearer surface
            // just beyond the hit can expose a gap. Spread that gap over nearby
            // background, limiting stretch to roughly twice the original width.
            float previous = 1.0 - depth.eval(position).a;
            if (previous == 0.0) return artwork.eval(position);
            float offset = 1.0;
            for (int i = 1; i <= 16; ++i) {
                float t = float(i) * 0.125;
                if (t >= 2.0 * offset) break;
                float displacement = 1.0 - depth.eval(position + travel * t).a;
                float distance = displacement - t;
                if (distance <= 0.0) {
                    if (previous > 0.0) {
                        float hit = t + 0.125 * distance / max(previous - distance, 0.00001);
                        offset = min(offset, hit);
                    }
                    offset = min(offset, (t + displacement) * 0.5);
                }
                previous = distance;
            }
            return artwork.eval(position + travel * offset);
        }
        """;
    private static readonly Lazy<SKRuntimeEffect> Effect =
        new(() => SKRuntimeEffect.CreateShader(ShaderSource, out var error) ?? throw new InvalidOperationException(error));
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);
    private readonly SKImage _artwork;
    private readonly SKImage _depth;
    private readonly SKImage? _background;
    private static readonly Lazy<SKRuntimeEffect> LayerEffect =
        new(() => SKRuntimeEffect.CreateShader(ArtworkDepthLayers.Shader, out var error) ?? throw new InvalidOperationException(error));

    internal ArtworkDepthFrame(SKBitmap artwork, byte[] map, SKSizeI size, bool archived = false,
        CancellationToken token = default, bool reconstruct = false, string? cachePath = null)
    {
        if (artwork.ColorType != SKColorType.Bgra8888) throw new ArgumentException("Expected BGRA artwork.", nameof(artwork));
        if (reconstruct)
        {
            using var background = artwork.Copy();
            using var layers = new SKBitmap(artwork.Width, artwork.Height, SKColorType.Rgba8888, SKAlphaType.Opaque);
            if (cachePath == null || !ArtworkDepthCache.TryRead(cachePath, map, artwork, background, layers, token))
            {
                var refined = RefineDepth(artwork, map, size, token);
                ArtworkDepthLayers.Create(artwork, refined, background, layers, token);
                if (cachePath != null) ArtworkDepthCache.Save(cachePath, map, artwork, background, layers, token);
            }
            if (archived) Desaturate(background);
            _depth = SKImage.FromBitmap(layers);
            _background = SKImage.FromBitmap(background);
        }
        else
        {
            var refined = RefineDepth(artwork, map, size, token);
            _depth = SmoothDepth(refined, artwork.Width, artwork.Height, token);
        }
        // Keep one colour cache for active and archived copies of the same backdrop.
        if (archived) Desaturate(artwork);
        _artwork = SKImage.FromBitmap(artwork);
    }

    private static void Desaturate(SKBitmap artwork)
    {
        Launcher.DesaturatePixels(artwork.GetPixels(), artwork.RowBytes, artwork.Width, artwork.Height, dim: true);
        artwork.NotifyPixelsChanged();
    }

    private static byte[] RefineDepth(SKBitmap artwork, byte[] map, SKSizeI size, CancellationToken token)
    {
        var width = artwork.Width;
        var height = artwork.Height;
        var info = new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        using var input = new SKBitmap(info.WithSize(size));
        map.CopyTo(input.GetPixelSpan());
        using var scaled = input.Resize(info, Sampling)
            ?? throw new InvalidDataException("The depth map could not be resized.");
        var depth = scaled.GetPixelSpan();
        var pixels = artwork.GetPixelSpan();
        var refined = new byte[width * height];
        // Look roughly two model pixels to either side of a transition. Keep the linear
        // estimate on gentle slopes and when colour gives no clear preference.
        var radiusX = Math.Clamp((int)Math.Ceiling(2.0 * width / size.Width), 3, 8);
        var radiusY = Math.Clamp((int)Math.Ceiling(2.0 * height / size.Height), 3, 8);
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var top = Math.Max(0, y - radiusY) * width;
            var bottom = Math.Min(height - 1, y + radiusY) * width;
            var row = y * width;
            for (var x = 0; x < width; x++)
            {
                var index = row + x;
                var a = row + Math.Max(0, x - radiusX);
                var b = row + Math.Min(width - 1, x + radiusX);
                if (Math.Abs(depth[top + x] - depth[bottom + x]) > Math.Abs(depth[a] - depth[b]))
                {
                    a = top + x;
                    b = bottom + x;
                }
                refined[index] = depth[index];
                if (Math.Abs(depth[a] - depth[b]) < 40) continue;
                var preference = ColourDistance(pixels, index, b) - ColourDistance(pixels, index, a);
                var weight = Math.Clamp((Math.Abs(preference) - 24) / 64f, 0, 1);
                var target = preference > 0 ? depth[a] : depth[b];
                refined[index] = (byte)Math.Round(depth[index] + weight * (target - depth[index]));
            }
        }
        return refined;
    }

    private static SKImage SmoothDepth(byte[] refined, int width, int height, CancellationToken token)
    {
        var info = new SKImageInfo(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        // Let a narrow band of background follow the foreground, then taper
        // that influence away. Two separable passes bound the depth change
        // along both axes without blurring through the subject.
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            LimitDepthSlope(refined, y * width, 1, width);
        }
        for (var x = 0; x < width; x++)
        {
            token.ThrowIfCancellationRequested();
            LimitDepthSlope(refined, x, width, height);
        }
        using var data = SKData.CreateCopy(refined);
        return SKImage.FromPixels(info, data);
    }

    private static void LimitDepthSlope(byte[] depth, int start, int stride, int count)
    {
        const int falloff = 7;
        var end = start + (count - 1) * stride;
        for (var i = start + stride; i <= end; i += stride)
        {
            depth[i] = (byte)Math.Max(depth[i], depth[i - stride] - falloff);
        }
        for (var i = end - stride; i >= start; i -= stride)
        {
            depth[i] = (byte)Math.Max(depth[i], depth[i + stride] - falloff);
        }
    }

    internal static int ColourDistance(ReadOnlySpan<byte> pixels, int first, int second)
    {
        var a = first * 4;
        var b = second * 4;
        return Math.Abs(pixels[a] - pixels[b]) + Math.Abs(pixels[a + 1] - pixels[b + 1]) +
            Math.Abs(pixels[a + 2] - pixels[b + 2]);
    }

    private static readonly Lazy<SKRuntimeEffect> Highlights = new(() => SKRuntimeEffect.CreateShader("""
        uniform shader source;
        uniform float strength;
        half4 main(float2 position) {
            half4 colour = source.eval(position);
            float luma = dot(colour.rgb, half3(0.2126, 0.7152, 0.0722)) / max(colour.a, 0.0001);
            float amount = strength * smoothstep(0.55, 0.85, luma);
            return half4(mix(colour.rgb, colour.aaa, amount), colour.a);
        }
        """, out var error) ?? throw new InvalidOperationException(error));

    internal static SKShader HighlightShader(SKShader source, double strength)
    {
        using var uniforms = new SKRuntimeEffectUniforms(Highlights.Value) { ["strength"] = (float)strength };
        var children = new SKRuntimeEffectChildren(Highlights.Value) { ["source"] = source };
        return Highlights.Value.ToShader(uniforms, children);
    }

    internal static ICustomDrawOperation DrawFlat(SKImage image, Rect bounds, Rect crop, double highlights)
        => new DepthDraw(bounds, null, Texture(image, bounds, crop), highlights);

    internal ICustomDrawOperation Draw(Rect bounds, Rect crop, Vector shift, double highlights = 0)
        => new DepthDraw(bounds, shift == default ? null : CreateParallaxShader(bounds, crop, shift),
            Texture(_artwork, bounds, crop), highlights);

    internal SKShader CreateParallaxShader(Rect bounds, Rect crop, Vector shift)
    {
        using var artwork = Texture(_artwork, bounds, crop);
        using var depth = Texture(_depth, bounds, crop);
        using var background = _background == null ? null : Texture(_background, bounds, crop);
        if (background != null)
        {
            // Keep the entire diagonal ray inside the reconstructed band at small display sizes.
            var reach = 0.8 * (Math.Abs(shift.X) * crop.Width * _artwork.Width / bounds.Width +
                Math.Abs(shift.Y) * crop.Height * _artwork.Height / bounds.Height);
            if (reach > ArtworkDepthLayers.FillRadius - 2) shift *= (ArtworkDepthLayers.FillRadius - 2) / reach;
        }
        var effect = background == null ? Effect.Value : LayerEffect.Value;
        using var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["shift"] = new SKPoint((float)shift.X, (float)shift.Y)
        };
        var children = new SKRuntimeEffectChildren(effect) { ["artwork"] = artwork, ["depth"] = depth };
        if (background != null) children["background"] = background;
        // The drawing operation owns the shaders. Their native references keep both textures alive
        // until the compositor releases the operation, even after navigation disposes this frame.
        return effect.ToShader(uniforms, children);
    }

    private static SKShader Texture(SKImage image, Rect bounds, Rect crop)
    {
        var x = (float)(bounds.Width / crop.Width);
        var y = (float)(bounds.Height / crop.Height);
        return image.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, Sampling,
            SKMatrix.CreateScaleTranslation(x / image.Width, y / image.Height, -(float)crop.X * x, -(float)crop.Y * y));
    }

    public void Dispose()
    {
        _background?.Dispose();
        _depth.Dispose();
        _artwork.Dispose();
    }

    private sealed class DepthDraw(Rect bounds, SKShader? parallax, SKShader flat, double highlights) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null) return;
            using var lease = feature.Lease();
            var source = lease.GrContext != null && parallax != null ? parallax : flat;
            using var glow = highlights > 0 ? HighlightShader(source, highlights) : null;
            using var paint = new SKPaint { Shader = glow ?? source };
            lease.SkCanvas.DrawRect(0, 0, (float)bounds.Width, (float)bounds.Height, paint);
        }

        public void Dispose()
        {
            parallax?.Dispose();
            flat.Dispose();
        }
    }
}
