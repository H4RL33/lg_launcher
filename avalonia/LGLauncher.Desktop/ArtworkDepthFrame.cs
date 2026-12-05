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
            float amount = mix(0.20, 1.0, depth.eval(position).a);
            return artwork.eval(position - shift * amount);
        }
        """;
    private static readonly Lazy<SKRuntimeEffect> Effect =
        new(() => SKRuntimeEffect.CreateShader(ShaderSource, out var error) ?? throw new InvalidOperationException(error));
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);
    private readonly SKImage _artwork;
    private readonly SKImage _depth;

    internal ArtworkDepthFrame(SKBitmap artwork, byte[] map, SKSizeI size)
    {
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
