using System.Buffers;
using System.Buffers.Binary;

namespace LGLauncher;

internal static class CheckpointGameArchiveStream
{
    internal static ReadOnlySpan<byte> Magic => "LooseyA1"u8;
    internal const int FrameHeaderSize = 12;
    private const int ChecksumBufferSize = 128 * 1024;
    internal const int MaximumFrameOverhead = 1024 * 1024;
    private static readonly uint[] ChecksumTable = CreateChecksumTable();

    internal static int FrameSize(ArchiveAlgorithm algorithm) => algorithm == ArchiveAlgorithm.Lzma2
        ? GameArchiveCompression.XzBlockBytes
        : 32 * 1024 * 1024;

    private static uint[] CreateChecksumTable()
    {
        const uint reflectedPolynomial = 0xedb88320;
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var remainder = index;
            for (var bit = 0; bit < 8; bit++)
                remainder = (remainder >> 1) ^ ((remainder & 1) == 0 ? 0 : reflectedPolynomial);
            table[index] = remainder;
        }
        return table;
    }

    internal static uint ComputeChecksum(ReadOnlySpan<byte> bytes, uint checksum)
    {
        checksum = ~checksum;
        foreach (var value in bytes)
            checksum = (checksum >> 8) ^ ChecksumTable[(checksum ^ value) & 0xff];
        return ~checksum;
    }

    internal static Writer OpenWriter(Stream output, ArchiveAlgorithm algorithm, ArchiveEffort effort,
        Func<CancellationToken, Task> checkpoint, CancellationToken token, int memoryMiB, Action<int>? frameWritten,
        long? estimatedBytes, Func<long?>? availableMemoryMiB = null)
    {
        var algorithmId = algorithm switch
        {
            ArchiveAlgorithm.Lzma2 => 1,
            ArchiveAlgorithm.ZStandard => 2,
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        };
        token.ThrowIfCancellationRequested();
        if (!output.CanSeek)
            throw new ArgumentException("A checkpointed game archive needs a seekable destination.", nameof(output));
        output.Write(Magic);
        output.WriteByte((byte)algorithmId);
        return new Writer(output, algorithm, effort, checkpoint, token, memoryMiB, frameWritten, estimatedBytes,
            availableMemoryMiB ?? GameArchiveCompression.AvailableMemoryMiB);
    }

    internal static Stream OpenReader(Stream input, out ArchiveAlgorithm algorithm,
        Func<CancellationToken, Task>? checkpoint, CancellationToken token, int? decodeMemoryMiB)
    {
        algorithm = input.ReadByte() switch
        {
            1 => ArchiveAlgorithm.Lzma2,
            2 => ArchiveAlgorithm.ZStandard,
            _ => throw new InvalidDataException("The game archive uses an unsupported checkpoint codec.")
        };
        if (input is FileStream file && decodeMemoryMiB is { } budget &&
            GameArchiveCompression.DecodeWorkerCount(budget) is > 1 and var workers)
            return new ParallelArchiveFrameReader(file, algorithm, workers, checkpoint, token);

        return new Reader(input, algorithm, checkpoint, token);
    }

    internal static (int RawLength, int PackedLength, uint Checksum) ReadFrameHeader(ReadOnlySpan<byte> header,
        ArchiveAlgorithm algorithm, long remaining)
    {
        var rawLength = BinaryPrimitives.ReadInt32LittleEndian(header);
        var packedLength = BinaryPrimitives.ReadInt32LittleEndian(header[4..]);
        var checksum = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        if (rawLength == 0 && packedLength == 0 && checksum == 0)
        {
            if (remaining != 0)
                throw new InvalidDataException("The game archive contains data after its checkpoint terminator.");
            return default;
        }

        var frameLimit = FrameSize(algorithm);
        if (rawLength <= 0 || rawLength > frameLimit || packedLength <= 0 ||
            packedLength > frameLimit + MaximumFrameOverhead || packedLength > remaining)
            throw new InvalidDataException("The game archive checkpoint has an invalid frame length.");

        return (rawLength, packedLength, checksum);
    }

    internal sealed class Writer(Stream output, ArchiveAlgorithm algorithm, ArchiveEffort effort,
        Func<CancellationToken, Task> checkpoint, CancellationToken operationToken, int memoryMiB,
        Action<int>? frameWritten, long? estimatedBytes, Func<long?> availableMemoryMiB) : Stream
    {
        private readonly ChecksumOutput _packed = new(output);
        private readonly Queue<(ArchiveCompressionWorker Worker, int RawLength)> _pending = new();
        private readonly Stack<ArchiveCompressionWorker> _idle = new();
        private readonly byte[] _header = new byte[FrameHeaderSize];
        private readonly byte[] _copyBuffer = new byte[ChecksumBufferSize];
        private readonly int _workerMiB = GameArchiveCompression.WorkerMemoryMiB(algorithm, effort);
        private int _maxWorkers;
        private long _nextGrowthCheck;
        private byte[]? _raw;
        private int _rawLength;
        private long _sentBytes;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            operationToken.ThrowIfCancellationRequested();
            var token = cancellationToken.CanBeCanceled ? cancellationToken : operationToken;
            var frameLimit = FrameSize(algorithm);
            while (!buffer.IsEmpty)
            {
                await PauseAsync(token);
                PrimeWorkers(token);
                _raw ??= new byte[frameLimit];
                var count = Math.Min(buffer.Length, frameLimit - _rawLength);
                buffer[..count].CopyTo(_raw.AsMemory(_rawLength));
                _rawLength += count;
                buffer = buffer[count..];
                if (_rawLength == frameLimit)
                {
                    TryGrowWorkerPool();
                    await QueueCurrentAsync(token);
                }
            }
        }

        internal async Task FinishAsync(CancellationToken token)
        {
            await PauseAsync(token);
            await DrainAsync(token);
            await output.WriteAsync(new byte[FrameHeaderSize], token);
        }

        private async Task PauseAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var ready = checkpoint(token);
            if (ready.IsCompletedSuccessfully)
                return;

            // Complete the bounded work already in flight and release all codec processes.
            await DrainAsync(token);
            while (_idle.TryPop(out var worker)) worker.Dispose();
            _raw = null;
            _maxWorkers = 0;
            _nextGrowthCheck = 0;
            await output.FlushAsync(token);
            if (output is FileStream file) file.Flush(flushToDisk: true);
            await ready;
        }

        private async Task DrainAsync(CancellationToken token)
        {
            await QueueCurrentAsync(token);
            while (_pending.Count > 0)
                await WriteNextFrameAsync(token);
        }

        private async Task QueueCurrentAsync(CancellationToken token)
        {
            if (_rawLength == 0) return;
            if (_pending.Count == _maxWorkers)
                await WriteNextFrameAsync(token);
            var worker = _idle.TryPop(out var available) ? available : StartWorker();
            _pending.Enqueue((worker, _rawLength));
            await worker.SendFrameAsync(_raw!.AsMemory(0, _rawLength), token);
            _sentBytes += _rawLength;
            _rawLength = 0;
        }

        private ArchiveCompressionWorker StartWorker() => new(algorithm, effort, _workerMiB, operationToken);

        private void PrimeWorkers(CancellationToken token)
        {
            if (_maxWorkers != 0) return;
            var available = memoryMiB == GameArchiveCompression.SystemMemoryBudget ? availableMemoryMiB() : null;
            _maxWorkers = GameArchiveCompression.WorkerCount(_workerMiB, memoryMiB, available, Environment.ProcessorCount);
            if (estimatedBytes is not { } total) return;
            var frames = Math.Ceiling(Math.Max(0, total - _sentBytes) / (double)FrameSize(algorithm));
            var workers = (int)Math.Min(_maxWorkers, frames);
            for (var index = 0; index < workers; index++)
            {
                token.ThrowIfCancellationRequested();
                _idle.Push(StartWorker());
            }
        }

        private void TryGrowWorkerPool()
        {
            if (memoryMiB != GameArchiveCompression.SystemMemoryBudget || _pending.Count < _maxWorkers ||
                _maxWorkers >= Environment.ProcessorCount - 1)
                return;

            var now = Environment.TickCount64;
            if (_nextGrowthCheck > now) return;
            _nextGrowthCheck = now + 1000;

            // All worker slots are busy. Keep room for the rest of each worker's allowance as well as the new one.
            var outstandingMiB = _pending.Sum(frame => frame.Worker.UnusedAllowanceMiB(_workerMiB));
            if (availableMemoryMiB() >= GameArchiveCompression.SystemReserveMiB + outstandingMiB + _workerMiB)
                _maxWorkers++;
        }

        private async Task WriteNextFrameAsync(CancellationToken token)
        {
            var (worker, rawLength) = _pending.Peek();
            var result = worker.Result;
            try
            {
                await result.ReadExactlyAsync(_header.AsMemory(0, sizeof(int)), token);
                var packedLength = BinaryPrimitives.ReadInt32LittleEndian(_header);
                if (packedLength <= 0 || packedLength > FrameSize(algorithm) + MaximumFrameOverhead)
                    throw new InvalidDataException("The game archive encoder produced an invalid checkpoint frame.");

                var headerOffset = output.Position;
                await output.WriteAsync(new byte[FrameHeaderSize], token);
                _packed.Reset();
                var remaining = packedLength;
                while (remaining > 0)
                {
                    var slice = _copyBuffer.AsMemory(0, Math.Min(remaining, _copyBuffer.Length));
                    await result.ReadExactlyAsync(slice, token);
                    await _packed.WriteAsync(slice, token);
                    remaining -= slice.Length;
                }

                var end = output.Position;
                output.Position = headerOffset;
                BinaryPrimitives.WriteInt32LittleEndian(_header, rawLength);
                BinaryPrimitives.WriteInt32LittleEndian(_header.AsSpan(4), packedLength);
                BinaryPrimitives.WriteUInt32LittleEndian(_header.AsSpan(8), _packed.Checksum);
                await output.WriteAsync(_header, token);
                output.Position = end;
                _pending.Dequeue();
                _idle.Push(worker);
                frameWritten?.Invoke(rawLength);
            }
            catch (EndOfStreamException error)
            {
                operationToken.ThrowIfCancellationRequested();
                throw new IOException("The compression worker stopped. Try a higher memory budget or lower effort.", error);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _raw = null;
                while (_pending.TryDequeue(out var pending)) pending.Worker.Dispose();
                while (_idle.TryPop(out var worker)) worker.Dispose();
            }
            base.Dispose(disposing);
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
    private sealed class Reader(Stream input, ArchiveAlgorithm algorithm, Func<CancellationToken, Task>? checkpoint,
        CancellationToken operationToken) : Stream
    {
        private readonly byte[] _header = new byte[FrameHeaderSize];
        private Stream? _decoder;
        private FrameSlice? _slice;
        private int _rawLength;
        private int _rawPosition;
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
            await PauseAsync(token);
            if (_slice == null && !await LoadFrameAsync(token))
                return 0;

            _decoder ??= await ResumableGameArchiveStream.ResumeDecoderAsync(OpenFrame, _rawPosition, checkpoint, token);
            var count = Math.Min(buffer.Length, _rawLength - _rawPosition);
            var read = await _decoder.ReadAsync(buffer[..count], token);
            if (read == 0)
                throw new InvalidDataException("The game archive checkpoint ended before its declared length.");
            _rawPosition += read;
            if (_rawPosition == _rawLength)
                FinishFrame();
            return read;
        }

        private async Task PauseAsync(CancellationToken token)
        {
            var ready = checkpoint?.Invoke(token);
            if (ready is { IsCompletedSuccessfully: false })
            {
                CloseDecoder();
                await ready;
            }
        }

        private async Task<bool> LoadFrameAsync(CancellationToken token)
        {
            // Read a full frame header, including the required all-zero terminator.
            await input.ReadExactlyAsync(_header, token);
            var (rawLength, packedLength, expectedChecksum) = ReadFrameHeader(_header, algorithm, input.Length - input.Position);
            _rawLength = rawLength;
            if (_rawLength == 0)
            {
                _ended = true;
                return false;
            }

            var offset = input.Position;
            await VerifyChecksumAsync(packedLength, expectedChecksum, token);
            _slice = new FrameSlice(input, offset, packedLength);
            if (algorithm == ArchiveAlgorithm.Lzma2)
                GameArchiveCompression.ValidateXzProfile(_slice, token);
            _rawPosition = 0;
            return true;
        }

        private async Task VerifyChecksumAsync(int remaining, uint expected, CancellationToken token)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(ChecksumBufferSize);
            try
            {
                uint checksum = 0;
                while (remaining > 0)
                {
                    await PauseAsync(token);
                    var count = Math.Min(remaining, ChecksumBufferSize);
                    await input.ReadExactlyAsync(buffer.AsMemory(0, count), token);
                    checksum = ComputeChecksum(buffer.AsSpan(0, count), checksum);
                    remaining -= count;
                }
                if (checksum != expected)
                    throw new InvalidDataException("The game archive checkpoint failed its compressed checksum.");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private Stream OpenFrame() => GameArchiveCompression.OpenDecoder(_slice!, algorithm, boundedFrame: true);

        private void FinishFrame()
        {
            var slice = _slice!;
            if (_decoder!.ReadByte() != -1 ||
                (algorithm == ArchiveAlgorithm.ZStandard && slice.Position != slice.Length))
                throw new InvalidDataException("The game archive checkpoint exceeds its declared frame length.");
            CloseDecoder();
            input.Position = slice.End;
            _slice = null;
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

    private sealed class ChecksumOutput(Stream output) : Stream
    {
        public uint Checksum { get; private set; }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public void Reset() => Checksum = 0;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            output.Write(buffer);
            Checksum = ComputeChecksum(buffer, Checksum);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await output.WriteAsync(buffer, cancellationToken);
            Checksum = ComputeChecksum(buffer.Span, Checksum);
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class FrameSlice(Stream input, long offset, int count) : Stream
    {
        private long _position;
        public long End => offset + count;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => count;
        public override long Position
        {
            get => _position;
            set
            {
                if (value < 0 || value > count)
                    throw new IOException("The game archive decoder tried to seek outside a checkpoint frame.");
                _position = value;
            }
        }

        public override long Seek(long position, SeekOrigin origin)
        {
            Position = origin switch
            {
                SeekOrigin.Begin => position,
                SeekOrigin.Current => checked(_position + position),
                SeekOrigin.End => checked(count + position),
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            return _position;
        }

        public override int Read(Span<byte> buffer)
        {
            input.Position = offset + _position;
            var read = input.Read(buffer[..(int)Math.Min(buffer.Length, count - _position)]);
            _position += read;
            return read;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            input.Position = offset + _position;
            var read = await input.ReadAsync(buffer[..(int)Math.Min(buffer.Length, count - _position)], cancellationToken);
            _position += read;
            return read;
        }

        public override int Read(byte[] buffer, int start, int length) => Read(buffer.AsSpan(start, length));
        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
