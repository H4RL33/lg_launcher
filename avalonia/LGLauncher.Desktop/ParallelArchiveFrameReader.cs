using Microsoft.Win32.SafeHandles;

namespace LGLauncher;

internal sealed class ParallelArchiveFrameReader(FileStream input, ArchiveAlgorithm algorithm, int workers,
    Func<CancellationToken, Task>? checkpoint, CancellationToken operationToken) : Stream
{
    private const int DecodeChunkBytes = 128 * 1024;
    private readonly SafeFileHandle _handle = input.SafeFileHandle;
    private readonly long _length = input.Length;
    private readonly byte[] _header = new byte[CheckpointGameArchiveStream.FrameHeaderSize];
    private readonly Queue<(long HeaderOffset, Task<byte[]> Decoded)> _pending = new();
    private CancellationTokenSource? _readAhead;
    private long _nextHeader = input.Position;
    private int _consumedInFrame;
    private bool _ended;
    private bool _disposed;

    public override bool CanRead => !_disposed;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        operationToken.ThrowIfCancellationRequested();
        var token = cancellationToken.CanBeCanceled ? cancellationToken : operationToken;
        token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty) return 0;

        var ready = checkpoint?.Invoke(token);
        if (ready is { IsCompletedSuccessfully: false })
        {
            if (_pending.TryPeek(out var first))
            {
                _nextHeader = first.HeaderOffset;
                _ended = false;
            }
            await DiscardReadAheadAsync().ConfigureAwait(false);
            await ready.ConfigureAwait(false);
        }

        await FillReadAheadAsync(token).ConfigureAwait(false);
        if (!_pending.TryPeek(out var frame)) return 0;
        var decoded = await frame.Decoded.WaitAsync(token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        var count = Math.Min(buffer.Length, decoded.Length - _consumedInFrame);
        decoded.AsMemory(_consumedInFrame, count).CopyTo(buffer);
        _consumedInFrame += count;
        if (_consumedInFrame == decoded.Length)
        {
            _pending.Dequeue();
            _consumedInFrame = 0;
        }
        return count;
    }

    private async Task FillReadAheadAsync(CancellationToken token)
    {
        while (!_ended && _pending.Count < workers)
        {
            var offset = _nextHeader;
            await ReadExactlyAtAsync(_header, offset, token).ConfigureAwait(false);
            var payload = offset + _header.Length;
            var (rawLength, packedLength, checksum) = CheckpointGameArchiveStream.ReadFrameHeader(_header, algorithm, _length - payload);
            if (rawLength == 0)
            {
                _ended = true;
                break;
            }

            _readAhead ??= CancellationTokenSource.CreateLinkedTokenSource(operationToken);
            var decodeToken = _readAhead.Token;
            var task = Task.Run(() => DecodeFrameAsync(payload, packedLength, rawLength, checksum, decodeToken), decodeToken);
            _pending.Enqueue((offset, task));
            _nextHeader = payload + packedLength;
        }
    }

    private async Task<byte[]> DecodeFrameAsync(long payload, int packedLength, int rawLength, uint expectedChecksum,
        CancellationToken token)
    {
        var packed = GC.AllocateUninitializedArray<byte>(packedLength);
        uint checksum = 0;
        for (var offset = 0; offset < packedLength; offset += DecodeChunkBytes)
        {
            var chunk = packed.AsMemory(offset, Math.Min(DecodeChunkBytes, packedLength - offset));
            await ReadExactlyAtAsync(chunk, payload + offset, token).ConfigureAwait(false);
            checksum = CheckpointGameArchiveStream.ComputeChecksum(chunk.Span, checksum);
        }
        if (checksum != expectedChecksum)
            throw new InvalidDataException("The game archive checkpoint failed its compressed checksum.");

        using var compressed = new MemoryStream(packed, writable: false);
        if (algorithm == ArchiveAlgorithm.Lzma2) GameArchiveCompression.ValidateXzProfile(compressed, token);
        using var decoder = GameArchiveCompression.OpenDecoder(compressed, algorithm, boundedFrame: true);
        var decoded = GC.AllocateUninitializedArray<byte>(rawLength);
        for (var offset = 0; offset < rawLength; offset += DecodeChunkBytes)
        {
            token.ThrowIfCancellationRequested();
            decoder.ReadExactly(decoded.AsSpan(offset, Math.Min(DecodeChunkBytes, rawLength - offset)));
        }
        if (decoder.ReadByte() != -1 || (algorithm == ArchiveAlgorithm.ZStandard && compressed.Position != compressed.Length))
            throw new InvalidDataException("The game archive checkpoint exceeds its declared frame length.");
        return decoded;
    }

    private async ValueTask ReadExactlyAtAsync(Memory<byte> buffer, long offset, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            var read = await RandomAccess.ReadAsync(_handle, buffer, offset, token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("The game archive checkpoint is truncated.");
            offset += read;
            buffer = buffer[read..];
        }
    }

    private async ValueTask DiscardReadAheadAsync()
    {
        if (_readAhead is not { } readAhead) return;
        readAhead.Cancel();
        var work = Task.WhenAll(_pending.Select(frame => frame.Decoded));
        _pending.Clear();
        try { await work.ConfigureAwait(false); }
        catch when (work.IsCanceled || work.IsFaulted)
        {
            // Discarded frames will be re-read and validated if the operation resumes.
        }
        readAhead.Dispose();
        _readAhead = null;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            DiscardReadAheadAsync().AsTask().GetAwaiter().GetResult();
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            await DiscardReadAheadAsync().ConfigureAwait(false);
        }
        await base.DisposeAsync().ConfigureAwait(false);
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
