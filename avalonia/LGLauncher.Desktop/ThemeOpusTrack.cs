using System.Buffers.Binary;
using Concentus;
using Concentus.Oggfile;
using NAudio.Wave;

namespace LGLauncher;

internal sealed class ThemeOpusTrack : ISampleProvider, IDisposable
{
    private const int SampleRate = 48_000;
    private readonly string _path;
    private FileStream? _input;
    private IOpusDecoder? _decoder;
    private OpusOggReadStream? _reader;
    private WaveFormat? _format;
    private short[] _packet = [];
    private long _remaining;
    private int _offset;
    private int _skip;
    private float _gain;

    internal ThemeOpusTrack(string path)
    {
        _path = path;
        Rewind();
    }

    public WaveFormat WaveFormat => _format ?? throw new InvalidOperationException("The Opus track has no format.");
    internal TimeSpan Duration { get; private set; }

    internal void Rewind()
    {
        Dispose();
        try
        {
            var input = _input = File.OpenRead(_path);
            Span<byte> header = stackalloc byte[19];
            ThemeAudioImport.ReadOggHeader(input, header);
            var channels = header[9];
            if (!header[..8].SequenceEqual("OpusHead"u8) || channels is < 1 or > 2 || header[18] != 0 ||
                (_format != null && _format.Channels != channels))
                throw new InvalidDataException("Choose a mono or stereo Ogg Opus track.");

            var decoder = _decoder = OpusCodecFactory.CreateDecoder(SampleRate, channels);
            var reader = _reader = new OpusOggReadStream(decoder, input);
            var preSkip = BinaryPrimitives.ReadUInt16LittleEndian(header[10..]);
            var frames = reader.GranuleCount - preSkip;
            if (frames <= 0 || frames > SampleRate * 30L * 60 + SampleRate)
                throw new InvalidDataException("The Opus track has an unsupported length.");
            _format ??= WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, channels);
            Duration = TimeSpan.FromSeconds((double)frames / SampleRate);
            _remaining = frames * channels;
            _gain = MathF.Pow(10, BinaryPrimitives.ReadInt16LittleEndian(header[16..]) / (20 * 256f)) / 32768f;
            _skip = preSkip * channels;
            _packet = [];
            _offset = 0;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int Read(Span<float> buffer)
    {
        if (_reader is not { } reader) throw new ObjectDisposedException(nameof(ThemeOpusTrack));
        var count = 0;
        while (count < buffer.Length && _remaining > 0)
        {
            if (_offset == _packet.Length)
            {
                if (!reader.HasNextPacket) throw new InvalidDataException("The Opus audio ended before its declared length.");
                try
                {
                    _packet = reader.DecodeNextPacket() ?? throw new InvalidDataException("An Opus audio packet could not be decoded.");
                }
                catch (OpusException error)
                {
                    throw new InvalidDataException("An Opus audio packet could not be decoded.", error);
                }
                if (_packet.Length == 0) throw new InvalidDataException("The Opus audio packet was empty.");
                _offset = Math.Min(_skip, _packet.Length);
                _skip -= _offset;
            }
            var take = (int)Math.Min(_remaining, Math.Min(buffer.Length - count, _packet.Length - _offset));
            for (var index = 0; index < take; index++)
                buffer[count + index] = Math.Clamp(_packet[_offset + index] * _gain, -1, 1);
            count += take;
            _offset += take;
            _remaining -= take;
        }
        return count;
    }

    public void Dispose()
    {
        _reader?.Close();
        _decoder?.Dispose();
        _input?.Dispose();
        _reader = null;
        _decoder = null;
        _input = null;
    }
}
