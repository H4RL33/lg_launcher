using System.Buffers.Binary;
using System.Runtime.InteropServices;
using LzmaNet;
using SharpCompress.Compressors.ZStandard;
using SharpCompress.Compressors.ZStandard.Unsafe;

namespace LGLauncher;

internal static class GameArchiveCompression
{
    internal const int XzBlockBytes = 16 * 1024 * 1024;
    internal const int DefaultMemoryMiB = 2048;
    internal const int SystemMemoryBudget = -1;
    internal const int SystemReserveMiB = 4096;
    internal const int MinimumCustomMiB = 192;
    internal const int DecoderAllowanceMiB = 192;
    internal static readonly int[] MemoryBudgetsMiB = [1024, 2048, 4096, 8192];
    private const int XzBlockLimit = 262_144;
    private static ReadOnlySpan<byte> XzMagic => [0xfd, 0x37, 0x7a, 0x58, 0x5a, 0];
    private static ReadOnlySpan<byte> ZstandardMagic => [0x28, 0xb5, 0x2f, 0xfd];

    public static async Task WriteAsync(Stream output, ArchiveAlgorithm algorithm, ArchiveEffort effort,
        Func<Stream, CancellationToken, Task> writeTar, CancellationToken token, Func<CancellationToken, Task>? checkpoint = null,
        int memoryMiB = DefaultMemoryMiB, Action<int>? frameWritten = null, long? estimatedBytes = null)
    {
        if (checkpoint == null)
        {
            await using var compression = OpenEncoder(output, algorithm, effort);
            await writeTar(compression, token);
            return;
        }

        await using var framed = CheckpointGameArchiveStream.OpenWriter(output, algorithm, effort, checkpoint, token, memoryMiB,
            frameWritten, estimatedBytes);
        await writeTar(framed, token);
        await framed.FinishAsync(token);
    }

    internal static int WorkerMemoryMiB(ArchiveAlgorithm algorithm, ArchiveEffort effort) => (algorithm, effort) switch
    {
        (ArchiveAlgorithm.Lzma2, ArchiveEffort.Fast) => 256,
        (ArchiveAlgorithm.Lzma2, ArchiveEffort.Balanced) => 384,
        (ArchiveAlgorithm.Lzma2, ArchiveEffort.Maximum) => 1024,
        (ArchiveAlgorithm.ZStandard, ArchiveEffort.Fast) => 192,
        (ArchiveAlgorithm.ZStandard, ArchiveEffort.Balanced) => 256,
        (ArchiveAlgorithm.ZStandard, ArchiveEffort.Maximum) => 1024,
        _ => throw new ArgumentOutOfRangeException(nameof(effort))
    };

    internal static int WorkerCount(ArchiveAlgorithm algorithm, ArchiveEffort effort, int memoryMiB)
    {
        var available = memoryMiB == SystemMemoryBudget ? AvailableMemoryMiB() : null;
        return WorkerCount(WorkerMemoryMiB(algorithm, effort), memoryMiB, available, Environment.ProcessorCount);
    }

    internal static int WorkerCount(int workerMiB, int memoryMiB, long? availableMiB, int processors)
    {
        var budget = NormalizeBudget(memoryMiB);
        if (budget == SystemMemoryBudget && availableMiB == null)
            throw new IOException("Windows could not report available memory. Choose a fixed compression budget.");
        var workerBudget = budget == SystemMemoryBudget ? availableMiB!.Value - SystemReserveMiB : budget;
        if (workerBudget < workerMiB)
            throw new IOException(budget == SystemMemoryBudget
                ? $"The archive needs {workerMiB:N0} MiB above the 4 GiB system reserve. Free memory or choose another budget."
                : $"This algorithm and effort need a budget of at least {workerMiB:N0} MiB.");
        return (int)Math.Min(Math.Max(1, processors - 1), workerBudget / workerMiB);
    }

    internal static int NormalizeBudget(int memoryMiB) =>
        memoryMiB == SystemMemoryBudget || memoryMiB >= MinimumCustomMiB ? memoryMiB : DefaultMemoryMiB;

    internal static int DecodeWorkerCount(int memoryMiB) =>
        DecodeWorkerCount(memoryMiB, memoryMiB == SystemMemoryBudget ? AvailableMemoryMiB() : null, Environment.ProcessorCount);

    internal static int DecodeWorkerCount(int memoryMiB, long? availableMiB, int processors)
    {
        var budget = memoryMiB == SystemMemoryBudget ? availableMiB.GetValueOrDefault() - SystemReserveMiB : NormalizeBudget(memoryMiB);
        return (int)Math.Clamp(budget / DecoderAllowanceMiB, 1, Math.Max(1, processors - 1));
    }

    internal static bool LeavesLessThanReserve(int memoryMiB, long? availableMiB) =>
        availableMiB is { } available && available - memoryMiB < SystemReserveMiB;

    internal static long? AvailableMemoryMiB()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref status)
            ? (long)(Math.Min(status.AvailablePhysical, status.AvailableCommit) / (1024 * 1024))
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        internal uint Length;
        internal uint Load;
        internal ulong TotalPhysical;
        internal ulong AvailablePhysical;
        internal ulong TotalCommit;
        internal ulong AvailableCommit;
        internal ulong TotalVirtual;
        internal ulong AvailableVirtual;
        internal ulong ExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    internal static Stream OpenEncoder(Stream output, ArchiveAlgorithm algorithm, ArchiveEffort effort,
        bool boundedFrame = false) => algorithm switch
        {
            ArchiveAlgorithm.Lzma2 => CreateXz(output, effort),
            ArchiveAlgorithm.ZStandard => CreateZstandard(output, effort, boundedFrame),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
        };

    private static Stream CreateXz(Stream output, ArchiveEffort effort)
    {
        var preset = effort switch
        {
            ArchiveEffort.Fast => 1,
            ArchiveEffort.Balanced => 6,
            ArchiveEffort.Maximum => 9,
            _ => throw new ArgumentOutOfRangeException(nameof(effort))
        };
        return new XzCompressStream(output, new XzCompressOptions
        {
            Preset = preset,
            BlockSize = XzBlockBytes,
            Threads = 1,
            CheckType = XzCheckType.Crc64
        }, leaveOpen: true);
    }

    private static Stream CreateZstandard(Stream output, ArchiveEffort effort, bool boundedFrame)
    {
        var level = effort switch
        {
            ArchiveEffort.Fast => 3,
            ArchiveEffort.Balanced => 10,
            ArchiveEffort.Maximum => 19,
            _ => throw new ArgumentOutOfRangeException(nameof(effort))
        };
        var stream = new CompressionStream(output, level, leaveOpen: true);
        if (boundedFrame && effort == ArchiveEffort.Maximum)
            stream.SetParameter(ZSTD_cParameter.ZSTD_c_windowLog, 25);
        stream.SetParameter(ZSTD_cParameter.ZSTD_c_checksumFlag, 1);
        return stream;
    }

    public static Stream OpenReader(Stream input, out ArchiveAlgorithm algorithm, CancellationToken token,
        Func<CancellationToken, Task>? checkpoint = null, int? decodeMemoryMiB = null)
    {
        Span<byte> header = stackalloc byte[8];
        input.Position = 0;
        input.ReadExactly(header);
        input.Position = 0;

        if (header.SequenceEqual(CheckpointGameArchiveStream.Magic))
        {
            input.Position = header.Length;
            return CheckpointGameArchiveStream.OpenReader(input, out algorithm, checkpoint, token, decodeMemoryMiB);
        }

        if (header[..6].SequenceEqual(XzMagic))
        {
            ValidateXzProfile(input, token);
            algorithm = ArchiveAlgorithm.Lzma2;
        }
        else if (header[..4].SequenceEqual(ZstandardMagic))
            algorithm = ArchiveAlgorithm.ZStandard;
        else
            throw new InvalidDataException("The file is not a supported Loosey Launcher game archive.");

        var selectedAlgorithm = algorithm;
        return checkpoint == null
            ? OpenDecoder(input, selectedAlgorithm)
            : new ResumableGameArchiveStream(() => OpenDecoder(input, selectedAlgorithm), checkpoint, token);
    }

    internal static Stream OpenDecoder(Stream input, ArchiveAlgorithm algorithm, bool boundedFrame = false)
    {
        input.Position = 0;
        if (algorithm == ArchiveAlgorithm.Lzma2)
            return new XzSeekableStream(input, new XzDecompressOptions { MaxOutputSize = XzBlockBytes }, leaveOpen: true);

        var stream = new DecompressionStream(input, leaveOpen: true);
        stream.SetParameter(ZSTD_dParameter.ZSTD_d_windowLogMax, boundedFrame ? 25 : 27);
        return stream;
    }

    internal static void ValidateXzProfile(Stream input, CancellationToken token)
    {
        // The decoder reads its index and can allocate per block. Check the writer's bounded
        // profile before allowing it to allocate from an archive's untrusted metadata.
        Span<byte> footer = stackalloc byte[12];
        if (input.Length < 36)
            throw new InvalidDataException("The LZMA2 archive is truncated.");
        input.Position = input.Length - footer.Length;
        input.ReadExactly(footer);
        var indexLength = (BinaryPrimitives.ReadUInt32LittleEndian(footer[4..]) + 1L) * 4;
        var indexStart = input.Length - footer.Length - indexLength;
        if (!footer[8..].SequenceEqual("\0\u0004YZ"u8) || indexLength is < 8 or > 8L * XzBlockLimit + 16 || indexStart < 12)
            throw new InvalidDataException("The LZMA2 archive has an unsupported index.");

        var index = new byte[(int)indexLength];
        input.Position = indexStart;
        input.ReadExactly(index);
        ReadOnlySpan<byte> records = index.AsSpan(0, index.Length - 4);
        if (records[0] != 0)
            throw new InvalidDataException("The LZMA2 archive has an invalid index marker.");
        records = records[1..];
        var count = ReadInteger(ref records);
        if (count is < 1 or > XzBlockLimit)
            throw new InvalidDataException("The LZMA2 archive contains an unsupported number of blocks.");

        var blockStart = 12L;
        Span<byte> block = stackalloc byte[1023];
        for (var number = 0; number < count; number++)
        {
            token.ThrowIfCancellationRequested();
            var unpadded = ReadInteger(ref records);
            var expanded = ReadInteger(ref records);
            if (unpadded is < 16 or > XzBlockBytes + 32_768 || expanded is < 1 or > XzBlockBytes ||
                unpadded > indexStart - blockStart)
                throw new InvalidDataException("The LZMA2 archive contains an invalid block size.");

            input.Position = blockStart;
            var blockHeaderLength = (input.ReadByte() + 1) * 4;
            if (blockHeaderLength < 8 || blockHeaderLength + 8 >= unpadded)
                throw new InvalidDataException("The LZMA2 archive contains a truncated block header.");
            var fields = block[..(blockHeaderLength - 1)];
            input.ReadExactly(fields);
            ValidateXzBlock(fields[..^4], unpadded - blockHeaderLength - 8, expanded);
            blockStart += (unpadded + 3) & ~3L;
        }

        if (blockStart != indexStart || records.Length > 3 || records.ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The LZMA2 archive contains unexpected block or index data.");
        input.Position = 0;
    }

    private static void ValidateXzBlock(ReadOnlySpan<byte> fields, long compressed, long expanded)
    {
        var flags = fields[0];
        fields = fields[1..];
        if ((flags & 0x3f) != 0)
            throw new InvalidDataException("The LZMA2 archive uses unsupported compression filters.");
        if (((flags & 0x40) != 0 && ReadInteger(ref fields) != compressed) ||
            ((flags & 0x80) != 0 && ReadInteger(ref fields) != expanded))
            throw new InvalidDataException("The LZMA2 archive block does not match its indexed size.");
        if (fields.Length < 3 || fields[0] != 0x21 || fields[1] != 1 || fields[2] > 28 ||
            fields[3..].ContainsAnyExcept((byte)0))
            throw new InvalidDataException("The LZMA2 archive uses an unsupported dictionary.");
    }

    private static long ReadInteger(ref ReadOnlySpan<byte> input)
    {
        long result = 0;
        for (var shift = 0; shift < 63 && !input.IsEmpty; shift += 7)
        {
            var current = input[0];
            input = input[1..];
            result |= (long)(current & 0x7f) << shift;
            if ((current & 0x80) == 0)
            {
                if (shift != 0 && current == 0)
                    break;
                return result;
            }
        }
        throw new InvalidDataException("The LZMA2 archive contains an invalid integer.");
    }
}
