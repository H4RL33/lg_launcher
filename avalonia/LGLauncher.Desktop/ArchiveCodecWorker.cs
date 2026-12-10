using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32.SafeHandles;

namespace LGLauncher;

internal sealed class ArchiveCodecWorker : IDisposable
{
    private const int TransferBufferSize = 128 * 1024;
    private readonly Process _process;
    private readonly CancellationTokenRegistration _stop;
    private readonly CancellationToken _operationToken;
    private readonly byte[] _command = new byte[CheckpointGameArchiveStream.FrameHeaderSize];

    internal ArchiveCodecWorker(ArchiveAlgorithm algorithm, ArchiveEffort? effort, int workerMiB, CancellationToken token)
    {
        var executable = Environment.ProcessPath ?? throw new IOException("The archive codec worker could not be located.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false)
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, $"{typeof(ArchiveCodecWorker).Assembly.GetName().Name}.dll"));
        start.ArgumentList.Add(effort.HasValue ? "--archive-compression-worker" : "--archive-decompression-worker");
        start.ArgumentList.Add(algorithm.ToString());
        if (effort.HasValue) start.ArgumentList.Add(effort.Value.ToString());
        // Leave room in each worker's allowance for runtime and pipe overhead.
        start.Environment["DOTNET_GCHeapHardLimit"] = ((workerMiB - 32L) * 1024 * 1024).ToString("X", CultureInfo.InvariantCulture);
        _operationToken = token;
        _process = Process.Start(start) ?? throw new IOException("The archive codec worker could not be started.");
        _stop = token.Register(Stop);
    }

    internal Stream Result => _process.StandardOutput.BaseStream;
    internal int ProcessId => _process.Id;

    internal long UnusedAllowanceMiB(int workerMiB)
    {
        try
        {
            _process.Refresh();
            // Credit only allocations reflected in both physical memory and commit estimates.
            var inUseMiB = Math.Min(_process.WorkingSet64, _process.PrivateMemorySize64) / (1024 * 1024);
            return Math.Max(0, workerMiB - inUseMiB);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return workerMiB;
        }
    }

    internal async ValueTask SendFrameAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(_command, bytes.Length);
            var input = _process.StandardInput.BaseStream;
            await input.WriteAsync(_command.AsMemory(0, sizeof(int)), token);
            await input.WriteAsync(bytes, token);
            await input.FlushAsync(token);
        }
        catch (IOException error)
        {
            _operationToken.ThrowIfCancellationRequested();
            throw new IOException("The compression worker stopped. Try a higher memory budget or lower effort.", error);
        }
    }

    internal async Task SendCompressedFrameAsync(SafeFileHandle source, long offset, int rawLength, int packedLength,
        uint checksum, CancellationToken token)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(TransferBufferSize);
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(_command, rawLength);
            BinaryPrimitives.WriteInt32LittleEndian(_command.AsSpan(4), packedLength);
            BinaryPrimitives.WriteUInt32LittleEndian(_command.AsSpan(8), checksum);
            var input = _process.StandardInput.BaseStream;
            await input.WriteAsync(_command, token).ConfigureAwait(false);
            while (packedLength > 0)
            {
                var read = await RandomAccess.ReadAsync(source, buffer.AsMemory(0, Math.Min(TransferBufferSize, packedLength)),
                    offset, token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("The game archive checkpoint is truncated.");
                await input.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                offset += read;
                packedLength -= read;
            }
            await input.FlushAsync(token).ConfigureAwait(false);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    private void Stop()
    {
        try
        {
            if (!_process.HasExited) _process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        _stop.Dispose();
        using (_process)
        {
            using var output = _process.StandardOutput;
            Stop();
            _process.WaitForExit();
            try { _process.StandardInput.Dispose(); }
            catch (IOException) { } // Closing an interrupted request can encounter a closed child pipe.
        }
    }

    internal static int Run(ArchiveAlgorithm algorithm, ArchiveEffort effort)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var frameSize = CheckpointGameArchiveStream.FrameSize(algorithm);
            using var packed = new MemoryStream();
            var command = new byte[sizeof(int)];
            byte[]? data = null;
            while (input.Read(command, 0, 1) != 0)
            {
                input.ReadExactly(command.AsSpan(1));
                packed.SetLength(0);
                var count = BinaryPrimitives.ReadInt32LittleEndian(command);
                if (count <= 0 || count > frameSize) return 1;
                data ??= new byte[frameSize];
                if (packed.Capacity == 0) packed.Capacity = frameSize + CheckpointGameArchiveStream.MaximumFrameOverhead;
                input.ReadExactly(data.AsSpan(0, count));
                using (var encoder = GameArchiveCompression.OpenEncoder(packed, algorithm, effort, boundedFrame: true))
                    encoder.Write(data, 0, count);
                if (packed.Length <= 0 || packed.Length > frameSize + CheckpointGameArchiveStream.MaximumFrameOverhead)
                    return 1;
                BinaryPrimitives.WriteInt32LittleEndian(command, (int)packed.Length);
                output.Write(command);
                output.Write(packed.GetBuffer(), 0, (int)packed.Length);
                output.Flush();
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or OutOfMemoryException or LzmaNet.LzmaException or
            SharpCompress.Common.SharpCompressException)
        {
            return 1;
        }
    }

    internal static int Decode(ArchiveAlgorithm algorithm)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var header = new byte[CheckpointGameArchiveStream.FrameHeaderSize];
            var frameSize = CheckpointGameArchiveStream.FrameSize(algorithm);
            var packed = GC.AllocateUninitializedArray<byte>(frameSize + CheckpointGameArchiveStream.MaximumFrameOverhead);
            var decoded = GC.AllocateUninitializedArray<byte>(frameSize);
            while (input.Read(header, 0, 1) != 0)
            {
                input.ReadExactly(header.AsSpan(1));
                var (rawLength, packedLength, checksum) = CheckpointGameArchiveStream.ReadFrameHeader(header, algorithm, packed.Length);
                if (rawLength == 0) return 1;
                input.ReadExactly(packed.AsSpan(0, packedLength));
                if (CheckpointGameArchiveStream.ComputeChecksum(packed.AsSpan(0, packedLength), 0) != checksum) return 1;

                using (var compressed = new MemoryStream(packed, 0, packedLength, writable: false))
                {
                    if (algorithm == ArchiveAlgorithm.Lzma2)
                        GameArchiveCompression.ValidateXzProfile(compressed, CancellationToken.None);
                    using var decoder = GameArchiveCompression.OpenDecoder(compressed, algorithm, boundedFrame: true);
                    decoder.ReadExactly(decoded.AsSpan(0, rawLength));
                    if (decoder.ReadByte() != -1 ||
                        (algorithm == ArchiveAlgorithm.ZStandard && compressed.Position != compressed.Length)) return 1;
                }
                // A frame becomes readable only after all codec and frame checks pass.
                BinaryPrimitives.WriteInt32LittleEndian(header, rawLength);
                output.Write(header.AsSpan(0, sizeof(int)));
                output.Write(decoded.AsSpan(0, rawLength));
                output.Flush();
            }
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or OutOfMemoryException or LzmaNet.LzmaException or
            SharpCompress.Common.SharpCompressException)
        {
            return 1;
        }
    }
}
