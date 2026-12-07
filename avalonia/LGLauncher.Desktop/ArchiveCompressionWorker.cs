using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;

namespace LGLauncher;

internal sealed class ArchiveCompressionWorker : IDisposable
{
    internal const int ChunkSize = 128 * 1024;
    private readonly Process _process;
    private readonly CancellationTokenRegistration _stop;
    private readonly CancellationToken _operationToken;
    private readonly byte[] _command = new byte[sizeof(int)];

    internal ArchiveCompressionWorker(ArchiveAlgorithm algorithm, ArchiveEffort effort, int workerMiB, CancellationToken token)
    {
        var executable = Environment.ProcessPath ?? throw new IOException("The archive compression worker could not be located.");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(false)
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, $"{typeof(ArchiveCompressionWorker).Assembly.GetName().Name}.dll"));
        start.ArgumentList.Add("--archive-compression-worker");
        start.ArgumentList.Add(algorithm.ToString());
        start.ArgumentList.Add(effort.ToString());
        // Leave room in each worker's allowance for runtime and pipe overhead.
        start.Environment["DOTNET_GCHeapHardLimit"] = ((workerMiB - 32L) * 1024 * 1024).ToString("X", CultureInfo.InvariantCulture);
        _operationToken = token;
        _process = Process.Start(start) ?? throw new IOException("The archive compression worker could not be started.");
        _stop = token.Register(Stop);
    }

    internal Stream Result => _process.StandardOutput.BaseStream;

    internal async ValueTask SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(_command, bytes.Length);
            var input = _process.StandardInput.BaseStream;
            await input.WriteAsync(_command, token);
            if (!bytes.IsEmpty)
                await input.WriteAsync(bytes, token);
            else
                await input.FlushAsync(token);
        }
        catch (IOException error)
        {
            _operationToken.ThrowIfCancellationRequested();
            throw new IOException("The compression worker stopped. Try a higher memory budget or lower effort.", error);
        }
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
        Stop();
        _process.WaitForExit();
        _process.Dispose();
    }

    internal static int Run(ArchiveAlgorithm algorithm, ArchiveEffort effort)
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var frameSize = CheckpointGameArchiveStream.FrameSize(algorithm);
            using var packed = new MemoryStream(frameSize + CheckpointGameArchiveStream.MaximumFrameOverhead);
            var command = new byte[sizeof(int)];
            var data = new byte[frameSize];
            while (input.Read(command, 0, 1) != 0)
            {
                input.ReadExactly(command.AsSpan(1));
                packed.SetLength(0);
                var received = 0;
                var count = BinaryPrimitives.ReadInt32LittleEndian(command);
                while (count != 0)
                {
                    if (count < 0 || count > ChunkSize || count > frameSize - received)
                        return 1;
                    input.ReadExactly(data.AsSpan(received, count));
                    received += count;
                    input.ReadExactly(command);
                    count = BinaryPrimitives.ReadInt32LittleEndian(command);
                }

                if (received == 0) return 1;
                using (var encoder = GameArchiveCompression.OpenEncoder(packed, algorithm, effort, boundedFrame: true))
                    encoder.Write(data, 0, received);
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
}
