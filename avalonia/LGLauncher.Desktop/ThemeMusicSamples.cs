using NAudio.Effects;
using NAudio.Wave;

namespace LGLauncher;

internal sealed class ThemeMusicSamples : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly Action _rewind;
    private readonly AutomaticGainControlEffect _normalizer = new()
    {
        Bypass = true,
        MaxGainDb = 12,
        MinGainDb = -18,
        RmsWindowMs = 120,
        AttackMs = 300,
        ReleaseMs = 1800,
        UseVoiceDetection = false
    };
    private readonly ReverbEffect _reverbEffect = new() { Mix = 0, RoomSize = .45f, Damping = .6f };
    private volatile float _level;
    private volatile float _gain;
    private volatile float _reverb;
    private volatile bool _normalize;
    private volatile float _targetLoudnessDb = -14;

    internal ThemeMusicSamples(ISampleProvider source, Action rewind)
    {
        _source = source;
        _rewind = rewind;
        _normalizer.Configure(WaveFormat);
        _reverbEffect.Configure(WaveFormat);
    }

    public WaveFormat WaveFormat => _source.WaveFormat;
    internal float Level => _level;
    internal float Gain { get => _gain; set => _gain = value; }
    internal float Reverb { get => _reverb; set => _reverb = value; }
    internal bool Normalize { get => _normalize; set => _normalize = value; }
    internal float TargetLoudnessDb { get => _targetLoudnessDb; set => _targetLoudnessDb = value; }

    public int Read(Span<float> buffer)
    {
        var count = _source.Read(buffer);
        // Bound the decoded reads for tracks shorter than one output buffer.
        for (var loop = 0; count < buffer.Length && loop < 8; loop++)
        {
            _rewind();
            var repeated = _source.Read(buffer[count..]);
            if (repeated == 0) break;
            count += repeated;
        }

        var samples = buffer[..count];
        for (var index = 0; index < samples.Length; index++)
        {
            if (!Single.IsFinite(samples[index])) samples[index] = 0;
        }
        _normalizer.TargetDb = TargetLoudnessDb;
        _normalizer.Bypass = !Normalize;
        _normalizer.Process(samples);
        _reverbEffect.Mix = Reverb * .65f;
        _reverbEffect.Process(samples);

        var gain = Gain;
        double energy = 0;
        for (var index = 0; index < samples.Length; index++)
        {
            var value = Math.Clamp(samples[index] * gain, -1, 1);
            samples[index] = value;
            energy += value * value;
        }
        _level = count == 0 ? 0 : (float)Math.Sqrt(energy / count);
        return count;
    }
}
