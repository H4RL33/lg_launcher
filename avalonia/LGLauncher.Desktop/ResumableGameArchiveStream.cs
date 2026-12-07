using System.Buffers;

namespace LGLauncher;

internal sealed class ResumableGameArchiveStream(
    Func<Stream> openDecoder,
    Func<CancellationToken, Task> checkpoint,
    CancellationToken operationToken) : Stream
{
    private const int ReplayBufferSize = 128 * 1024;
    private Stream? _decoder;
    private long _position;
    private bool _ended;

    public override bool CanRead => true;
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
        operationToken.ThrowIfCancellationRequested();
        var token = cancellationToken.CanBeCanceled ? cancellationToken : operationToken;
        token.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || _ended)
            return 0;

        var ready = checkpoint(token);
        if (!ready.IsCompletedSuccessfully)
        {
            CloseDecoder();
            await ready;
        }

        _decoder ??= await ResumeDecoderAsync(openDecoder, _position, checkpoint, token);
        var read = await _decoder.ReadAsync(buffer, token);
        _position = checked(_position + read);
        if (read == 0)
        {
            _ended = true;
            CloseDecoder();
        }
        return read;
    }

    // XZ can use its validated index. A legacy Zstandard stream has no seek index, so it
    // replays with a bounded buffer. If gameplay starts during replay, release that decoder too.
    internal static async Task<Stream> ResumeDecoderAsync(Func<Stream> open, long position,
        Func<CancellationToken, Task>? checkpoint, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var decoder = open();
            Task? resume = null;
            var keepOpen = false;
            try
            {
                if (position > 0 && decoder.CanSeek)
                    decoder.Position = position;
                else if (position > 0)
                    resume = await ReplayAsync(decoder, position, checkpoint, token);
                if (resume == null)
                {
                    keepOpen = true;
                    return decoder;
                }
            }
            finally
            {
                if (!keepOpen)
                    decoder.Dispose();
            }

            await resume;
        }
    }

    private static async Task<Task?> ReplayAsync(Stream decoder, long position,
        Func<CancellationToken, Task>? checkpoint, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(ReplayBufferSize);
        try
        {
            while (position > 0)
            {
                token.ThrowIfCancellationRequested();
                var ready = checkpoint?.Invoke(token);
                if (ready is { IsCompletedSuccessfully: false })
                    return ready;
                var read = await decoder.ReadAsync(buffer.AsMemory(0, (int)Math.Min(position, ReplayBufferSize)), token);
                if (read == 0)
                    throw new InvalidDataException("The game archive ended before the saved position.");
                position -= read;
            }
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private void CloseDecoder()
    {
        var decoder = _decoder;
        _decoder = null;
        decoder?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            CloseDecoder();
        base.Dispose(disposing);
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
