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
            float2 base = position + travel;
            // Search front to back for the source whose displacement lands here.
            // Eight intervals cover the maximum (8, 6) shift at one DIP per step.
            float previous = 1.0 - depth.eval(base - travel).a;
            if (previous == 0.0) return artwork.eval(base - travel);
            float hit = 0.0;
            for (int i = 1; i <= 8; ++i) {
                float t = 1.0 - float(i) * 0.125;
                float distance = t - depth.eval(base - travel * t).a;
                if (distance <= 0.0) {
                    hit = t + 0.125 * (-distance / max(previous - distance, 0.00001));
                    break;
                }
                previous = distance;
            }

            // A receding silhouette exposes missing pixels. Reflect nearby background
            // into the gap instead of stretching the same strip of the subject.
            float2 source = base - travel * hit;
            float behind = depth.eval(source - travel * 0.125).a;
            float ahead = depth.eval(source + travel * 0.125).a;
            float gap = smoothstep(0.25, 0.65, ahead - behind);
            return artwork.eval(source - travel * (gap * max(hit - behind, 0.0)));
        }
        """;
    private static readonly Lazy<SKRuntimeEffect> Effect =
        new(() => SKRuntimeEffect.CreateShader(ShaderSource, out var error) ?? throw new InvalidOperationException(error));
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);
    private readonly SKImage _artwork;
    private readonly SKImage _depth;

    internal ArtworkDepthFrame(SKBitmap artwork, byte[] map, SKSizeI size, bool archived = false)
    {
        // The decoder owns this BGRA buffer exclusively until we snapshot it.
        if (archived)
        {
            if (artwork.ColorType != SKColorType.Bgra8888) throw new ArgumentException("Expected BGRA artwork.", nameof(artwork));
            Launcher.DesaturatePixels(artwork.GetPixels(), artwork.RowBytes, artwork.Width, artwork.Height, dim: true);
            artwork.NotifyPixelsChanged();
        }
        var info = new SKImageInfo(size.Width, size.Height, SKColorType.Alpha8, SKAlphaType.Premul);
        using var data = SKData.CreateCopy(map);
        _depth = SKImage.FromPixels(info, data);
        _artwork = SKImage.FromBitmap(artwork);
    }

    internal ICustomDrawOperation Draw(Rect bounds, Rect crop, Vector shift)
        => new DepthDraw(bounds, CreateParallaxShader(bounds, crop, shift), Texture(_artwork, bounds, crop));

    internal SKShader CreateParallaxShader(Rect bounds, Rect crop, Vector shift)
    {
        using var artwork = Texture(_artwork, bounds, crop);
        using var depth = Texture(_depth, bounds, crop);
        using var uniforms = new SKRuntimeEffectUniforms(Effect.Value)
        {
            ["shift"] = new SKPoint((float)shift.X, (float)shift.Y)
        };
        var children = new SKRuntimeEffectChildren(Effect.Value) { ["artwork"] = artwork, ["depth"] = depth };
        // The drawing operation owns the shaders. Their native references keep both textures alive
        // until the compositor releases the operation, even after navigation disposes this frame.
        return Effect.Value.ToShader(uniforms, children);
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
        _depth.Dispose();
        _artwork.Dispose();
    }

    private sealed class DepthDraw(Rect bounds, SKShader parallax, SKShader flat) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;
        public bool HitTest(Point point) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);

        public void Render(ImmediateDrawingContext context)
        {
            var feature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (feature == null) return;
            using var lease = feature.Lease();
            using var paint = new SKPaint { Shader = lease.GrContext != null ? parallax : flat };
            lease.SkCanvas.DrawRect(0, 0, (float)bounds.Width, (float)bounds.Height, paint);
        }

        public void Dispose()
        {
            parallax.Dispose();
            flat.Dispose();
        }
    }
}
