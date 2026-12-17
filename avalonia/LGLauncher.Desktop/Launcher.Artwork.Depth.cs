using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private ArtworkDepth? _artworkDepth;
    private CancellationTokenSource? _artworkDepthModel;
    private CancellationTokenSource? _artworkDepthRequest;
    private string? _artworkDepthSource;

    private string? ArtworkDepthOverride()
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return "Requires Windows x64 and a DirectX 12 GPU.";
        if (_library.Preferences.DisableHardwareRendering) return "Requires hardware rendering.";
        if (_library.Preferences.ReduceMotion) return "Overridden by Reduce Motion.";
        return _library.Preferences.DisableArtworkShift ? "Requires Interactive Artwork Shift." : null;
    }

    private ArtworkDepth DepthService =>
        _artworkDepth ??= new ArtworkDepth(Path.Combine(_store.ArtworkDirectory, "depth"));

    private void ApplyArtworkDepthPreference()
    {
        _artworkDepthModel?.Cancel();
        CancelArtworkDepth();
        ResetArtworkParallax(immediate: true);
        if (_library.Preferences.EnableArtworkDepth && ArtworkDepthOverride() == null && !_verification && _playing.Count == 0)
            _ = PrepareArtworkDepthModel();
    }

    private async Task PrepareArtworkDepthModel()
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        _artworkDepthModel = request;
        var service = DepthService;
        Status("Preparing the artwork depth model…");
        try
        {
            await Task.Run(() => service.PrepareAsync(request.Token), request.Token);
            if (!request.IsCancellationRequested && !_closed) Status("Artwork depth model ready.");
        }
        catch (Exception error) when (IsArtworkDepthError(error))
        {
            if (!request.IsCancellationRequested && !_closed)
            {
                Trace.TraceWarning("Artwork depth model preparation failed: {0}", error.GetType().Name);
                Status("Could not download the artwork depth model. Toggle Depth Parallax to retry.");
            }
        }
        finally
        {
            if (ReferenceEquals(_artworkDepthModel, request)) _artworkDepthModel = null;
        }
    }

    private async Task LoadArtworkDepth()
    {
        if (!_library.Preferences.EnableArtworkDepth || ArtworkDepthOverride() != null || _verification ||
            _closed || _playing.Count != 0 || _page != Page.Game || _artwork.HasDepth || _artworkDepthRequest != null ||
            _artworkDepthSource is not { } path) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        _artworkDepthRequest = request;
        var service = DepthService;
        try
        {
            var archived = _artworkArchived;
            var reconstruct = _library.Preferences.ReconstructArtworkBackground;
            var frame = await Task.Run(() => service.LoadAsync(path, archived, request.Token, reconstruct), request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_artworkDepthRequest, request) ||
                _closed || _page != Page.Game || ArtworkDepthOverride() != null)
            {
                frame.Dispose();
                return;
            }
            _artwork.SetDepth(frame);
        }
        catch (Exception error) when (IsArtworkDepthError(error))
        {
            if (!request.IsCancellationRequested && !_closed)
            {
                Trace.TraceWarning("Artwork depth generation failed: {0}", error.Message);
                Status("Depth Parallax is unavailable for this artwork. Using Interactive Artwork Shift.");
            }
        }
        finally
        {
            if (ReferenceEquals(_artworkDepthRequest, request)) _artworkDepthRequest = null;
        }
    }

    private void CancelArtworkDepth()
    {
        _artworkDepthRequest?.Cancel();
        _artworkDepthRequest = null;
        _artwork.SetDepth(null);
    }

    private static bool IsArtworkDepthError(Exception error) =>
        IsArtworkError(error) || error is OperationCanceledException or OnnxRuntimeException or DllNotFoundException or
            BadImageFormatException or EntryPointNotFoundException or TypeInitializationException;
}
