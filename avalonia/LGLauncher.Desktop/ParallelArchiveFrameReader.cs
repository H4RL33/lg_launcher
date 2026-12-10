using System.Buffers;
using System.Buffers.Binary;
using Microsoft.Win32.SafeHandles;

namespace LGLauncher;

internal sealed class ParallelArchiveFrameReader(FileStream input, ArchiveAlgorithm algorithm, int workers,
    Func<CancellationToken, Task>? checkpoint, CancellationToken operationToken) : Stream
{
    private const int SkipBufferSize = 128 * 1024;
    private readonly SafeFileHandle _handle = input.SafeFileHandle;
    private readonly long _length = input.Length;
    private readonly byte[] _header = new byte[CheckpointGameArchiveStream.FrameHeaderSize];
    private readonly Queue<(long HeaderOffset, int RawLength, ArchiveCodecWorker Worker, Task Sent)> _pending = new();
    private readonly Stack<ArchiveCodecWorker> _idle = new();
    private CancellationTokenSource? _readAhead;
    private long _nextHeader = input.Position;
    private int _consumedInFrame;
    private bool _readingFrame;
    private bool _ended;
    private bool _disposed;

    internal IEnumerable<int> WorkerProcessIds => _pending.Select(frame => frame.Worker.ProcessId)
        .Concat(_idle.Select(worker => worker.ProcessId));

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
        if (!_pending.TryPeek(out var frame))
        {
            await DiscardReadAheadAsync().ConfigureAwait(false);
            return 0;
        }
        try
        {
            var result = frame.Worker.Result;
            if (!_readingFrame)
            {
                await frame.Sent.WaitAsync(token).ConfigureAwait(false);
                await result.ReadExactlyAsync(_header.AsMemory(0, sizeof(int)), token).ConfigureAwait(false);
                if (BinaryPrimitives.ReadInt32LittleEndian(_header) != frame.RawLength)
                    throw new InvalidDataException("The game archive decoder returned an invalid checkpoint length.");
                if (_consumedInFrame > 0)
                    await SkipConsumedBytesAsync(result, token).ConfigureAwait(false);
                _readingFrame = true;
            }
            var count = Math.Min(buffer.Length, frame.RawLength - _consumedInFrame);
            var read = await result.ReadAsync(buffer[..count], token).ConfigureAwait(false);
            if (read == 0)
                throw new EndOfStreamException("The game archive decoder stopped within a checkpoint frame.");
            _consumedInFrame += read;
            if (_consumedInFrame == frame.RawLength)
            {
                _pending.Dequeue();
                _idle.Push(frame.Worker);
                _consumedInFrame = 0;
                _readingFrame = false;
            }
            return read;
        }
        catch (IOException error)
        {
            operationToken.ThrowIfCancellationRequested();
            token.ThrowIfCancellationRequested();
            throw new InvalidDataException("The game archive decoder could not verify a checkpoint frame.", error);
        }
    }

    private async Task FillReadAheadAsync(CancellationToken token)
    {
        while (!_ended && _pending.Count < workers)
        {
            token.ThrowIfCancellationRequested();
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
            var worker = _idle.TryPop(out var available)
                ? available : new ArchiveCodecWorker(algorithm, null, GameArchiveCompression.DecoderAllowanceMiB, decodeToken);
            var sent = worker.SendCompressedFrameAsync(_handle, payload, rawLength, packedLength, checksum, decodeToken);
            _pending.Enqueue((offset, rawLength, worker, sent));
            _nextHeader = payload + packedLength;
        }
    }

    private async Task SkipConsumedBytesAsync(Stream result, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(SkipBufferSize);
        try
        {
            var remaining = _consumedInFrame;
            while (remaining > 0)
            {
                var count = Math.Min(remaining, SkipBufferSize);
                await result.ReadExactlyAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                remaining -= count;
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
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
        var work = Task.WhenAll(_pending.Select(frame => frame.Sent));
        try { await work.ConfigureAwait(false); }
        catch when (work.IsCanceled || work.IsFaulted)
        {
            // Discarded frames will be re-read and validated if the operation resumes.
        }
        while (_pending.TryDequeue(out var frame)) frame.Worker.Dispose();
        while (_idle.TryPop(out var worker)) worker.Dispose();
        readAhead.Dispose();
        _readAhead = null;
        _readingFrame = false;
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
