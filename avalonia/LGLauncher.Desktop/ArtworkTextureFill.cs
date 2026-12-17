using SkiaSharp;

namespace LGLauncher;

internal static class ArtworkTextureFill
{
    private const int Pitch = 6;
    private const int Radius = 18;
    private const int Search = 45;
    private const byte Foreground = ArtworkDepthLayers.Foreground;
    private readonly record struct Match(int Offset, float Confidence);

    internal static void Apply(SKBitmap background, byte[] map, byte[] distance, CancellationToken token)
    {
        var width = background.Width;
        var height = background.Height;
        var columns = (width + Pitch - 1) / Pitch;
        var rows = (height + Pitch - 1) / Pitch;
        var matches = new Match[columns * rows];
        // Finish the read-only search before voting. A reconstructed pixel must
        // never become an example for another patch.
        var options = new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = token };
        Parallel.For(0, rows, options, row =>
        {
            var y = row * Pitch;
            var pixels = background.GetPixelSpan();
            for (var x = 0; x < width; x += Pitch)
            {
                if (distance[y * width + x] is 0 or > 10) continue;
                matches[row * columns + x / Pitch] = FindMatch(x, y, width, height, pixels, map);
            }
        });

        var plate = background.GetPixelSpan();
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                if (map[index] < Foreground || distance[index] is 0 or > ArtworkDepthLayers.FillRadius) continue;
                BlendMatches(x, y, index, columns, rows, matches, plate, map);
            }
        }
    }

    private static void BlendMatches(int x, int y, int index, int columns, int rows, Match[] matches,
        Span<byte> pixels, byte[] map)
    {
        const int reach = Radius / Pitch;
        var sum = 0f;
        var blue = 0f;
        var green = 0f;
        var red = 0f;
        for (var row = Math.Max(0, y / Pitch - reach); row <= Math.Min(rows - 1, y / Pitch + reach); row++)
        {
            for (var col = Math.Max(0, x / Pitch - reach); col <= Math.Min(columns - 1, x / Pitch + reach); col++)
            {
                var match = matches[row * columns + col];
                if (match.Confidence <= 0) continue;
                var dx = x - col * Pitch;
                var dy = y - row * Pitch;
                var weight = 1 - (dx * dx + dy * dy) / (float)(Radius * Radius);
                if (weight <= 0) continue;
                // FindMatch accepts only centres with a full radius inside the image.
                var source = index + match.Offset;
                if (map[source] >= Foreground || pixels[source * 4 + 3] != 255) continue;
                weight = weight * weight * match.Confidence;
                sum += weight;
                blue += weight * pixels[source * 4];
                green += weight * pixels[source * 4 + 1];
                red += weight * pixels[source * 4 + 2];
            }
        }

        // Keep the original neighbour fill where the evidence is weak, including
        // transparent edges whose premultiplied colours cannot be copied directly.
        var start = 4 * index;
        if (sum < 0.00001f || pixels[start + 3] != 255) return;
        var blend = Math.Min(1, sum * 6);
        pixels[start] = (byte)MathF.Round(float.Lerp(pixels[start], blue / sum, blend));
        pixels[start + 1] = (byte)MathF.Round(float.Lerp(pixels[start + 1], green / sum, blend));
        pixels[start + 2] = (byte)MathF.Round(float.Lerp(pixels[start + 2], red / sum, blend));
    }

    private static Match FindMatch(int x, int y, int width, int height, ReadOnlySpan<byte> pixels, byte[] map)
    {
        // Sample an 8 by 8 grid across the boundary. Score only visible colours
        // and penalise candidates that cannot cover the gap near the centre.
        Span<int> known = stackalloc int[64];
        Span<int> missing = stackalloc int[64];
        var count = 0;
        var gaps = 0;
        var min = 255;
        var max = 0;
        var sum = 0d;
        var squares = 0d;
        for (var dy = -14; dy <= 14; dy += 4)
        {
            for (var dx = -14; dx <= 14; dx += 4)
            {
                if ((uint)(x + dx) >= (uint)width || (uint)(y + dy) >= (uint)height) continue;
                var index = (y + dy) * width + x + dx;
                if (map[index] >= Foreground)
                {
                    if (dx * dx + dy * dy <= 100) missing[gaps++] = index;
                    continue;
                }
                known[count++] = index;
                var start = index * 4;
                var value = (pixels[start] + 2 * pixels[start + 1] + pixels[start + 2]) / 4;
                sum += value;
                squares += value * value;
                min = Math.Min(min, value);
                max = Math.Max(max, value);
            }
        }
        if (count < 10 || gaps < 2 || max - min < 18) return default;
        var contrast = Math.Sqrt(Math.Max(0, squares / count - (sum / count) * (sum / count)));
        if (contrast < 6) return default;

        var best = (int)(Math.Min(75, contrast * 2.7 + 5) * count);
        var bestX = 0;
        var bestY = 0;
        // Coarse search, fine vertical search for repeated rows, then refine
        // within two pixels of the best candidate.
        for (var pass = 0; pass < 3; pass++)
        {
            var step = pass == 0 ? 3 : 1;
            var centerX = pass == 2 ? bestX : 0;
            var centerY = pass == 2 ? bestY : 0;
            var rangeX = pass == 0 ? Search : 2;
            var rangeY = pass == 2 ? 2 : Search;
            for (var dy = centerY - rangeY; dy <= centerY + rangeY; dy += step)
            {
                if (y + dy < Radius || y + dy >= height - Radius) continue;
                for (var dx = centerX - rangeX; dx <= centerX + rangeX; dx += step)
                {
                    if (x + dx < Radius || x + dx >= width - Radius) continue;
                    var offset = dy * width + dx;
                    if (map[y * width + x + offset] >= Foreground) continue;
                    var score = (Math.Abs(dx) + Math.Abs(dy)) * count / 6;
                    for (var i = 0; i < count && score < best; i++)
                    {
                        var source = known[i] + offset;
                        score += map[source] >= Foreground ? 200 : ArtworkDepthFrame.ColourDistance(pixels, known[i], source);
                    }
                    for (var i = 0; i < gaps && score < best; i++)
                    {
                        if (map[missing[i] + offset] >= Foreground) score += 45;
                    }
                    if (score >= best) continue;
                    best = score;
                    bestX = dx;
                    bestY = dy;
                }
            }
        }
        if (bestX == 0 && bestY == 0) return default;
        var quality = (float)Math.Clamp(2.1 - best / (double)count / (contrast + 1), 0, 1);
        var confidence = quality * 18f / (12f + best / (float)count);
        return new Match(bestY * width + bestX, confidence * confidence * confidence);
    }
}
