using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using NAudio.Wave;

namespace LGLauncher;

internal sealed class ThemeMusicPlayer
{
    private const float DefaultVolume = .3f;
    private readonly DispatcherTimer _fadeTimer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private IWavePlayer? _player;
    private IDisposable? _track;
    private ThemeMusicSamples? _samples;
    private long _fadeStarted;
    private float _fadeEnvelope;
    private float _fadeStartEnvelope;
    private float _fadeTargetEnvelope;
    private TimeSpan _fadeDuration;
    private bool _stopAfterFade;
    private float _configuredVolume = DefaultVolume;
    private float _reverb;
    private bool _normalization;
    private float _targetLoudnessDb = -14;
    private int _fadeInMilliseconds = 350;
    private int _fadeOutMilliseconds = 350;

    internal bool IsPlaying => _player != null;
    internal float Level => _samples?.Level ?? 0;
    internal float Volume => _configuredVolume * _fadeEnvelope;

    internal ThemeMusicPlayer() => _fadeTimer.Tick += (_, _) => UpdateFade();

    internal void Configure(float volume, bool normalization, float reverb, float targetLoudnessDb = -14,
        int fadeInMilliseconds = 350, int fadeOutMilliseconds = 350)
    {
        _configuredVolume = Math.Clamp(volume, 0, 1);
        _normalization = normalization;
        _reverb = Math.Clamp(reverb, 0, 1);
        _targetLoudnessDb = Math.Clamp(targetLoudnessDb, -30, -8);
        _fadeInMilliseconds = Math.Max(fadeInMilliseconds, 0);
        _fadeOutMilliseconds = Math.Max(fadeOutMilliseconds, 0);
        if (_samples is { } samples) ApplyEffects(samples);
    }

    internal bool Play(string path)
    {
        Stop();
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return false;

        try
        {
            var (track, source, rewind) = OpenTrack(path);
            _track = track;
            var samples = _samples = new ThemeMusicSamples(source, rewind);
            ApplyEffects(samples);
            var player = _player = new WasapiPlayerBuilder().WithSharedMode().WithEventSync().WithLatency(60).Build();
            player.PlaybackStopped += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_player, player)) Stop();
            });
            player.Init(samples.ToWaveProvider());
            player.Play();
            FadeTo(1, _fadeInMilliseconds);
            return true;
        }
        catch (Exception error) when (IsPlaybackError(error))
        {
            Stop();
            return false;
        }
    }

    internal void FadeOut()
    {
        if (!IsPlaying || _stopAfterFade) return;
        _stopAfterFade = true;
        FadeTo(0, _fadeOutMilliseconds);
    }

    internal void Stop()
    {
        _fadeTimer.Stop();
        _stopAfterFade = false;
        _fadeEnvelope = 0;
        var player = _player;
        var track = _track;
        _player = null;
        _samples = null;
        _track = null;
        try { player?.Dispose(); }
        catch (Exception error) when (IsPlaybackError(error)) { }
        finally { track?.Dispose(); }
    }

    private void ApplyEffects(ThemeMusicSamples samples)
    {
        samples.Normalize = _normalization;
        samples.TargetLoudnessDb = _targetLoudnessDb;
        samples.Reverb = _reverb;
        samples.Gain = Volume;
    }

    private void FadeTo(float envelope, int milliseconds)
    {
        _fadeStarted = Stopwatch.GetTimestamp();
        _fadeStartEnvelope = _fadeEnvelope;
        _fadeTargetEnvelope = envelope;
        _fadeDuration = TimeSpan.FromMilliseconds(milliseconds);
        if (milliseconds == 0) UpdateFade();
        else _fadeTimer.Start();
    }

    private void UpdateFade()
    {
        if (_samples is not { } samples) return;

        var progress = _fadeDuration == TimeSpan.Zero ? 1 : (float)Math.Min(1, Stopwatch.GetElapsedTime(_fadeStarted) / _fadeDuration);
        _fadeEnvelope = progress == 1 ? _fadeTargetEnvelope : _fadeStartEnvelope + (_fadeTargetEnvelope - _fadeStartEnvelope) * progress;
        samples.Gain = Volume;
        if (progress < 1) return;
        if (_stopAfterFade) Stop();
        else _fadeTimer.Stop();
    }

    internal static bool CanOpen(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path)) return false;
        try
        {
            var (track, source, _) = OpenTrack(path);
            using (track)
            {
                Span<float> frame = stackalloc float[source.WaveFormat.Channels];
                return source.Read(frame) > 0;
            }
        }
        catch (Exception error) when (IsPlaybackError(error)) { return false; }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static (IDisposable Track, ISampleProvider Source, Action Rewind) OpenTrack(string path)
    {
        if (Path.GetExtension(path).Equals(".opus", StringComparison.OrdinalIgnoreCase))
        {
            var opus = new ThemeOpusTrack(path);
            return (opus, opus, opus.Rewind);
        }
        WaveStream track = new MediaFoundationReader(path, new()
        {
            RequestFloatOutput = true,
            RepositionInRead = true,
            SingleReaderObject = true
        });
        try { return (track, track.ToSampleProvider(), () => track.Position = 0); }
        catch
        {
            track.Dispose();
            throw;
        }
    }

    private static bool IsPlaybackError(Exception error) => error is IOException or UnauthorizedAccessException or
        ArgumentException or InvalidOperationException or NotSupportedException or COMException or
        DllNotFoundException or EntryPointNotFoundException;
}
