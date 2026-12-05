using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using SkiaSharp;

namespace LGLauncher;

internal sealed class ArtworkDepth(string directory)
{
    private const int InputShortEdge = 518;
    private const int InputLongEdge = 1022;
    private const int ModelPatchSize = 14;
    private const int MaximumMaps = 128;
    private const long ModelLength = 49_642_442;
    private const string ModelHash = "2df6223f206b5164e21f664ace61dabeb9bb6a49b8b5a3e00510b4807d0f5b04";
    private static readonly Uri ModelUrl = new(
        "https://huggingface.co/onnx-community/depth-anything-v2-small/resolve/709283e53fbd1183571e606f5cb37beae681336d/onnx/model_fp16.onnx");
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly SemaphoreSlim _gate = new(1);
    private readonly string _model = Path.Combine(directory, "depth-anything-v2-small-v1.onnx");
    private readonly string _maps = Path.Combine(directory, "maps-v1");
    private bool _verified;

    internal async Task PrepareAsync(CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try { await EnsureModelAsync(token).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    internal async Task<ArtworkDepthFrame> LoadAsync(string path, CancellationToken token)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            var digest = Convert.ToHexString(await SHA256.HashDataAsync(source, token).ConfigureAwait(false));
            source.Position = 0;
            var mapPath = Path.Combine(_maps, digest + ".depth");
            using var artwork = Decode(source);
            var size = InputDimensions(artwork.Width, artwork.Height);
            var map = ReadMap(mapPath, size.Width * size.Height);
            if (map == null)
            {
                await EnsureModelAsync(token).ConfigureAwait(false);
                map = Infer(_model, artwork, size, token);
                SaveMap(mapPath, map, token);
            }
            token.ThrowIfCancellationRequested();
            return new ArtworkDepthFrame(artwork, map, size);
        }
        finally { _gate.Release(); }
    }

    private async Task EnsureModelAsync(CancellationToken token)
    {
        if (_verified && File.Exists(_model)) return;
        if (new FileInfo(_model) is { Exists: true, Length: ModelLength })
        {
            await using var input = File.OpenRead(_model);
            var hash = await SHA256.HashDataAsync(input, token).ConfigureAwait(false);
            if (VerifiedDownload.MatchesSha256(hash, ModelHash))
            {
                _verified = true;
                return;
            }
        }
        Directory.CreateDirectory(directory);
        var temporary = _model + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var response = await OpenDownloadAsync(deadline.Token).ConfigureAwait(false);
            await using (var output = File.Create(temporary))
            {
                await VerifiedDownload.CopyAsync(response.Content, output, ModelLength, ModelHash, null, deadline.Token)
                    .ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, _model, overwrite: true);
            _verified = true;
        }
        finally { DeleteTemporary(temporary); }
    }

    private static async Task<HttpResponseMessage> OpenDownloadAsync(CancellationToken token)
    {
        var address = ModelUrl;
        for (var redirect = 0; redirect < 4; redirect++)
        {
            var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode) return response;
            using (response)
            {
                if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } location)
                    throw new HttpRequestException("The depth model could not be downloaded.", null, response.StatusCode);
                address = new Uri(address, location);
                if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0 ||
                    !(address.Host == "huggingface.co" || address.Host.EndsWith(".huggingface.co", StringComparison.OrdinalIgnoreCase) ||
                        address.Host.EndsWith(".cdn.hf.co", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("The depth model download redirected to an unexpected host.");
            }
        }
        throw new InvalidDataException("The depth model download redirected too many times.");
    }

    private static SKBitmap Decode(Stream source)
    {
        using var managed = new SKManagedStream(source, disposeManagedStream: false);
        using var codec = SKCodec.Create(managed);
        var info = Launcher.ReadArtworkDimensions(codec);
        var scale = Math.Min(1f, 2560f / Math.Max(info.Width, info.Height));
        var dimensions = codec!.GetScaledDimensions(scale);
        using var decoded = new SKBitmap(new SKImageInfo(dimensions.Width, dimensions.Height, SKColorType.Bgra8888,
            SKAlphaType.Premul, info.ColorSpace));
        if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("The depth artwork could not be decoded.");
        var width = Math.Max(1, (int)Math.Round(info.Width * scale));
        var height = Math.Max(1, (int)Math.Round(info.Height * scale));
        return decoded.Resize(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul, info.ColorSpace), Sampling)
            ?? throw new InvalidDataException("The depth artwork could not be resized.");
    }

    internal static SKSizeI InputDimensions(int width, int height)
    {
        var scale = Math.Min((double)InputShortEdge / Math.Min(width, height), (double)InputLongEdge / Math.Max(width, height));
        int RoundToPatch(int length) => Math.Max(ModelPatchSize, (int)Math.Round(length * scale / ModelPatchSize) * ModelPatchSize);
        return new SKSizeI(RoundToPatch(width), RoundToPatch(height));
    }

    private static byte[] Infer(string model, SKBitmap artwork, SKSizeI size, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var image = artwork.Resize(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul), Sampling)
            ?? throw new InvalidDataException("The model input could not be resized.");
        var pixels = image.Pixels;
        var mapPixels = size.Width * size.Height;
        var values = new float[3 * mapPixels];
        for (var index = 0; index < pixels.Length; index++)
        {
            values[index] = (pixels[index].Red / 255f - .485f) / .229f;
            values[index + mapPixels] = (pixels[index].Green / 255f - .456f) / .224f;
            values[index + 2 * mapPixels] = (pixels[index].Blue / 255f - .406f) / .225f;
        }

        using var options = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
        options.AddFreeDimensionOverrideByName("batch_size", 1);
        options.AddFreeDimensionOverrideByName("height", size.Height);
        options.AddFreeDimensionOverrideByName("width", size.Width);
        options.AppendExecutionProvider_DML();
        using var session = new InferenceSession(model, options);
        using var run = new RunOptions();
        using var cancellation = token.Register(() => run.Terminate = true);
        long[] shape = [1, 3, size.Height, size.Width];
        var inputName = session.InputNames.Single();
        using var input = session.InputMetadata[inputName].ElementType == typeof(Float16)
            ? OrtValue.CreateTensorValueFromMemory(values.Select(value => (Float16)value).ToArray(), shape)
            : OrtValue.CreateTensorValueFromMemory(values, shape);
        using var output = session.Run(run, [inputName], [input], session.OutputNames);
        token.ThrowIfCancellationRequested();
        var result = output.Single();
        var depth = session.OutputMetadata[session.OutputNames[0]].ElementType == typeof(Float16)
            ? result.GetTensorDataAsSpan<Float16>().ToArray().Select(value => value.ToFloat()).ToArray()
            : result.GetTensorDataAsSpan<float>().ToArray();
        return Normalize(depth, mapPixels);
    }

    private static byte[] Normalize(float[] depth, int mapPixels)
    {
        if (depth.Length != mapPixels || depth.Any(value => !float.IsFinite(value)))
            throw new InvalidDataException("The model returned an invalid depth map.");
        // Clip outliers so a few bright pixels cannot flatten the rest of the effect.
        var sorted = depth.Order().ToArray();
        var near = sorted[sorted.Length * 98 / 100];
        var far = sorted[sorted.Length * 2 / 100];
        var range = Math.Max(.0001f, near - far);
        var map = new byte[depth.Length];
        for (var index = 0; index < depth.Length; index++)
        {
            map[index] = (byte)Math.Round(Math.Clamp((depth[index] - far) / range, 0, 1) * 255);
        }
        return map;
    }

    private static byte[]? ReadMap(string path, int length)
    {
        if (new FileInfo(path) is not { Exists: true } info || info.Length != length) return null;
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length != length) return null;
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return bytes;
    }

    private void SaveMap(string path, byte[] map, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(_maps);
            File.WriteAllBytes(temporary, map);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            foreach (var old in new DirectoryInfo(_maps).EnumerateFiles("*.depth").OrderByDescending(file => file.LastWriteTimeUtc)
                .Skip(MaximumMaps))
            {
                DeleteTemporary(old.FullName);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A read-only cache should not prevent displaying a freshly generated map.
        }
        finally { DeleteTemporary(temporary); }
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
