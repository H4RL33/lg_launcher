using System.Numerics;
using SkiaSharp;

namespace LGLauncher;

internal static class ArtworkDepthLayers
{
    // Normalized inverse depth runs from 0 (far) to 255 (near).
    internal const byte Foreground = 110;
    private const int OutlineMargin = 7;
    private const int SearchRadius = 13;
    private const int BackgroundMargin = 2;
    internal const int FillRadius = 24;

    internal const string Shader = """
        uniform shader artwork;
        uniform shader depth;
        uniform shader background;
        uniform float2 shift;

        half4 main(float2 position) {
            // R is coverage, G and B are the independent displacement fields.
            // Correct each lookup once to preserve movement within both layers.
            float2 travel = 0.80 * shift;
            half4 layers = depth.eval(position);
            float2 front = position + travel * (1.0 - layers.g);
            front = position + travel * (1.0 - depth.eval(front).g);
            half coverage = depth.eval(front).r;

            if (coverage == 1.0) return artwork.eval(front);
            float2 back = position + travel * (1.0 - layers.b);
            back = position + travel * (1.0 - depth.eval(back).b);
            half4 result = mix(background.eval(back), artwork.eval(front), coverage);
            return mix(artwork.eval(position), result, smoothstep(0.0, 1.0, length(travel)));
        }
        """;

    internal static void Create(SKBitmap artwork, byte[] map, SKBitmap background, SKBitmap layers, CancellationToken token)
    {
        AlignEdges(artwork, map, token);
        var width = artwork.Width;
        var height = artwork.Height;
        // The visible silhouette and the safe source of background colour differ.
        // Never pull antialiased subject pixels into the reconstructed strip.
        var coverage = map.ToArray();
        ExpandOutlines(map, width, height, BackgroundMargin, token);
        var distance = new byte[map.Length];
        var edge = FindEdges(map, width, height, layers.GetPixelSpan(), distance, token);
        ExtendLayers(width, background.GetPixelSpan(), layers.GetPixelSpan(), distance, edge, token);
        ArtworkTextureFill.Apply(background, map, distance, token);
        var channels = layers.GetPixelSpan();
        for (var i = 0; i < coverage.Length; i++)
        {
            channels[i * 4] = coverage[i] >= Foreground ? (byte)255 : (byte)0;
        }
        background.NotifyPixelsChanged();
        layers.NotifyPixelsChanged();
    }

    private static void AlignEdges(SKBitmap artwork, byte[] map, CancellationToken token)
    {
        var width = artwork.Width;
        var height = artwork.Height;
        ExpandOutlines(map, width, height, OutlineMargin, token);

        // Only reconsider the band around a steep depth change. Interior pixels
        // on both sides seed the search with their own depth at zero cost.
        var costs = new ushort[map.Length];
        var band = new List<int>();
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = y * width;
            var top = Math.Max(0, y - SearchRadius) * width;
            var bottom = Math.Min(height - 1, y + SearchRadius) * width;
            for (var x = 0; x < width; x++)
            {
                var i = row + x;
                if (map[i] < Foreground) continue;
                var left = row + Math.Max(0, x - SearchRadius);
                var right = row + Math.Min(width - 1, x + SearchRadius);
                var far = Math.Min(Math.Min(map[left], map[right]), Math.Min(map[top + x], map[bottom + x]));
                if (far >= Foreground || map[i] - far < 55) continue;
                costs[i] = ushort.MaxValue;
                band.Add(i);
            }
        }

        // Alternating sweeps allow paths to bend around hair and thin projections.
        // A path through similar colours is cheaper than crossing an outline.
        var pixels = artwork.GetPixelSpan();
        for (var sweep = 0; sweep < 4; sweep++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var i in band)
            {
                var x = i % width;
                if (x > 0) PropagateDepth(map, pixels, costs, i, i - 1);
                if (x + 1 < width) PropagateDepth(map, pixels, costs, i, i + 1);
                if (i >= width) PropagateDepth(map, pixels, costs, i, i - width);
                if (i + width < map.Length) PropagateDepth(map, pixels, costs, i, i + width);
            }
            band.Reverse();
        }
    }

    private static void PropagateDepth(byte[] map, ReadOnlySpan<byte> pixels, ushort[] costs, int i, int neighbor)
    {
        if (costs[neighbor] >= costs[i]) return;
        const int stepCost = 14;
        const int backgroundEntryCost = 55;
        const int backgroundLimit = 225;
        var difference = ArtworkDepthFrame.ColourDistance(pixels, i, neighbor);
        var cost = costs[neighbor] + stepCost + Math.Min(165, difference);
        if (map[neighbor] < Foreground)
        {
            // Bias ambiguous pixels towards the subject. Cap background spread
            // so a thin feature without an interior seed can still survive.
            if (costs[neighbor] == 0) cost += backgroundEntryCost;
            if (cost > backgroundLimit) return;
        }
        if (cost >= costs[i]) return;
        costs[i] = (ushort)cost;
        map[i] = map[neighbor];
    }

    private static void ExpandOutlines(byte[] map, int width, int height, int radius, CancellationToken token)
    {
        // Build the square maximum filter from short separable passes. Each
        // pass can double the reach of the last without skipping any pixels.
        var horizontal = new byte[map.Length];
        for (var step = 1; radius > 0; step *= 2)
        {
            var offset = Math.Min(step, radius);
            radius -= offset;
            for (var y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                var row = map.AsSpan(y * width, width);
                var output = horizontal.AsSpan(y * width, width);
                row.CopyTo(output);
                if (offset >= width) continue;
                MergeMaximum(output[offset..], row[..^offset]);
                MergeMaximum(output[..^offset], row[offset..]);
            }
            for (var y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                var row = map.AsSpan(y * width, width);
                horizontal.AsSpan(y * width, width).CopyTo(row);
                if (y >= offset) MergeMaximum(row, horizontal.AsSpan((y - offset) * width, width));
                if (y + offset < height) MergeMaximum(row, horizontal.AsSpan((y + offset) * width, width));
            }
        }
    }

    private static void MergeMaximum(Span<byte> target, ReadOnlySpan<byte> source)
    {
        var i = 0;
        for (; i <= target.Length - Vector<byte>.Count; i += Vector<byte>.Count)
        {
            var maximum = Vector.Max(new Vector<byte>(target[i..]), new Vector<byte>(source[i..]));
            maximum.CopyTo(target[i..]);
        }
        for (; i < target.Length; i++)
        {
            target[i] = Math.Max(target[i], source[i]);
        }
    }

    private static List<int> FindEdges(byte[] map, int width, int height, Span<byte> channels,
        byte[] distance, CancellationToken token)
    {
        var edge = new List<int>();
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var i = y * width + x;
                var near = map[i] >= Foreground;
                channels[i * 4] = near ? (byte)255 : (byte)0;
                channels[i * 4 + 1] = map[i];
                channels[i * 4 + 2] = map[i];
                channels[i * 4 + 3] = 255;
                if ((x > 0 && (map[i - 1] >= Foreground) != near) ||
                    (x + 1 < width && (map[i + 1] >= Foreground) != near) ||
                    (y > 0 && (map[i - width] >= Foreground) != near) ||
                    (y + 1 < height && (map[i + width] >= Foreground) != near))
                {
                    distance[i] = 1;
                    edge.Add(i);
                }
            }
        }
        return edge;
    }

    private static void ExtendLayers(int width, Span<byte> pixels, Span<byte> channels,
        byte[] distance, List<int> edge, CancellationToken token)
    {
        // Grow both fields one ring at a time. Only completed rings contribute
        // so the result is independent of scan direction. Fill colour only behind
        // the foreground, where the original background is missing.
        for (byte ring = 1; ring <= FillRadius && edge.Count > 0; ring++)
        {
            token.ThrowIfCancellationRequested();
            var next = new List<int>();
            foreach (var i in edge)
            {
                var near = channels[i * 4] != 0;
                var channel = near ? 2 : 1;
                var count = 0;
                var total = 0;
                var blue = 0;
                var green = 0;
                var red = 0;
                var alpha = 0;
                var x = i % width;
                for (var j = 0; j < (near ? 8 : 4); j++)
                {
                    var dx = j switch { 0 or 4 or 6 => -1, 1 or 5 or 7 => 1, _ => 0 };
                    var dy = j switch { 2 or 4 or 5 => -width, 3 or 6 or 7 => width, _ => 0 };
                    var neighbor = i + dx + dy;
                    if ((uint)(x + dx) >= (uint)width || (uint)neighbor >= (uint)distance.Length) continue;
                    var same = channels[i * 4] == channels[neighbor * 4];
                    if (j < 4 && same && distance[neighbor] == 0)
                    {
                        distance[neighbor] = (byte)(ring + 1);
                        next.Add(neighbor);
                    }
                    // Grow cardinally, but sample completed diagonals as well to
                    // avoid extending isolated pixels into horizontal or vertical streaks.
                    var completed = distance[neighbor] > 0 && distance[neighbor] < ring;
                    if (ring == 1 ? same : !completed) continue;
                    count++;
                    total += channels[neighbor * 4 + channel];
                    if (!near) continue;
                    blue += pixels[neighbor * 4];
                    green += pixels[neighbor * 4 + 1];
                    red += pixels[neighbor * 4 + 2];
                    alpha += pixels[neighbor * 4 + 3];
                }
                channels[i * 4 + channel] = (byte)(total / count);
                if (!near) continue;
                pixels[i * 4] = (byte)(blue / count);
                pixels[i * 4 + 1] = (byte)(green / count);
                pixels[i * 4 + 2] = (byte)(red / count);
                pixels[i * 4 + 3] = (byte)(alpha / count);
            }
            edge = next;
        }
    }
}
