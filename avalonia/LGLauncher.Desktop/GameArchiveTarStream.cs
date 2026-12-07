namespace LGLauncher;

internal sealed class GameArchiveTarStream(Stream input) : Stream
{
    private const int RecordSize = 512;
    private const int ExtendedHeaderLimit = 256 * 1024;
    private readonly byte[] _header = new byte[RecordSize];
    private int _headerOffset = RecordSize;
    private long _remaining;
    private long? _expectedLength;
    private bool _extendedHeaderSeen;
    private bool _ended;

    public override bool CanRead => true;
    public override bool CanWrite => false;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public void ExpectEntry(long? length = null)
    {
        _expectedLength = length;
        _extendedHeaderSeen = false;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.IsEmpty)
            return 0;

        if (_headerOffset == RecordSize && _remaining == 0 && !_ended)
        {
            await input.ReadExactlyAsync(_header, cancellationToken);
            _headerOffset = 0;
            InspectHeader();
        }

        if (_headerOffset < RecordSize)
        {
            var headerCount = Math.Min(buffer.Length, RecordSize - _headerOffset);
            _header.AsMemory(_headerOffset, headerCount).CopyTo(buffer);
            _headerOffset += headerCount;
            return headerCount;
        }

        if (_ended)
            return await input.ReadAsync(buffer, cancellationToken);

        var count = await input.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken);
        _remaining -= count;
        return count;
    }

    private void InspectHeader()
    {
        if (!_header.AsSpan().ContainsAnyExcept((byte)0))
        {
            _ended = true;
            return;
        }

        var checksum = ReadOctal(_header.AsSpan(148, 8));
        var actualChecksum = 0;
        for (var index = 0; index < _header.Length; index++)
            actualChecksum += index is >= 148 and < 156 ? ' ' : _header[index];
        if (actualChecksum != checksum || !_header.AsSpan(257, 6).SequenceEqual("ustar\0"u8))
            throw new InvalidDataException("The game archive contains an invalid TAR header.");

        long length;
        switch (_header[156])
        {
            case (byte)'x':
                length = ReadOctal(_header.AsSpan(124, 12));
                if (_extendedHeaderSeen || length > ExtendedHeaderLimit)
                    throw new InvalidDataException("The game archive contains unsupported extended TAR metadata.");
                _extendedHeaderSeen = true;
                break;
            case (byte)'0':
                // For large files the PAX size attribute is authoritative, and TarReader checks it
                // against the manifest. Ordinary sizes fit in the fixed-width TAR header.
                length = _expectedLength ?? ReadOctal(_header.AsSpan(124, 12));
                break;
            case (byte)'5':
                length = 0;
                break;
            default:
                throw new InvalidDataException("The game archive contains an unsupported TAR entry type.");
        }

        if (length > long.MaxValue - RecordSize)
            throw new InvalidDataException("The game archive contains an invalid entry length.");
        _remaining = (length + RecordSize - 1) / RecordSize * RecordSize;
    }

    private static long ReadOctal(ReadOnlySpan<byte> field)
    {
        long value = 0;
        var ended = false;
        foreach (var digit in field.TrimStart((byte)' '))
        {
            if (digit is 0 or (byte)' ')
            {
                ended = true;
                continue;
            }
            if (ended || digit is < (byte)'0' or > (byte)'7')
                throw new InvalidDataException("The game archive contains an invalid TAR number.");
            value = (value << 3) | (uint)(digit - '0');
        }
        return value;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
