using System.Buffers.Binary;
using System.Diagnostics;
using System.Formats.Tar;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using SharpCompress.Compressors.ZStandard;

namespace LGLauncher;

internal static class GameArchiveVerification
{
    public static async Task RunAsync(string root, CancellationToken token)
    {
        Require(GameArchiveCompression.WorkerCount(1024, 32768, null, 32) == 31,
            "custom budget can use processors above the old worker ceiling");
        Require(GameArchiveCompression.WorkerCount(1024, GameArchiveCompression.SystemMemoryBudget, 12288, 32) == 8,
            "system memory mode leaves a 4 GiB reserve");
        Require(GameArchiveCompression.DecodeWorkerCount(1024, null, 32) == 5 &&
            GameArchiveCompression.DecodeWorkerCount(8192, null, 32) == 31 &&
            GameArchiveCompression.DecodeWorkerCount(GameArchiveCompression.SystemMemoryBudget, 4480, 32) == 2 &&
            GameArchiveCompression.DecodeWorkerCount(GameArchiveCompression.SystemMemoryBudget, 4479, 32) == 1,
            "decode pipeline processor ceiling, memory budget, and reserve");
        Require(GameArchiveCompression.LeavesLessThanReserve(6145, 10240) &&
            !GameArchiveCompression.LeavesLessThanReserve(6144, 10240),
            "custom memory warning starts below the 4 GiB reserve");
        if (Environment.ProcessorCount > 2)
            await VerifySystemPoolGrowthAsync(token);
        const FileAttributes pinned = (FileAttributes)524288;
        Require(GameArchiveFileSystem.PortableAttributes(pinned) == FileAttributes.Normal &&
            GameArchiveFileSystem.PortableAttributes(pinned | FileAttributes.Archive) == FileAttributes.Archive &&
            GameArchiveFileSystem.PortableAttributes(pinned | FileAttributes.ReparsePoint) == FileAttributes.ReparsePoint,
            "pinned files omit only the local storage preference");
        var fixture = Directory.CreateDirectory(Path.Combine(root, "archive-codec"));
        if (OperatingSystem.IsWindows())
            await VerifyZoneIdentifierAsync(fixture.FullName, token);
        var source = Directory.CreateDirectory(Path.Combine(fixture.FullName, "game"));
        var mods = Directory.CreateDirectory(Path.Combine(fixture.FullName, "mods"));
        var bin = Directory.CreateDirectory(Path.Combine(source.FullName, "Binaries"));
        Directory.CreateDirectory(Path.Combine(source.FullName, "empty"));
        var executable = Path.Combine(bin.FullName, "game-é.exe");
        var payload = Encoding.UTF8.GetBytes("Test executable payload\n".PadRight(300_000, 'x'));
        await File.WriteAllBytesAsync(executable, payload, token);
        await File.WriteAllTextAsync(Path.Combine(mods.FullName, "install.json"), "fixture records", token);
        var timestamp = new DateTime(2018, 11, 5, 8, 30, 0, DateTimeKind.Utc).AddTicks(1_234_567);
        File.SetCreationTimeUtc(executable, timestamp.AddDays(-1));
        File.SetLastWriteTimeUtc(executable, timestamp);
        File.SetAttributes(executable, FileAttributes.Archive | FileAttributes.Hidden);
        Directory.SetCreationTimeUtc(source.FullName, timestamp.AddDays(-2));
        Directory.SetLastWriteTimeUtc(source.FullName, timestamp.AddDays(-1));
        Directory.SetCreationTimeUtc(mods.FullName, timestamp.AddDays(-3));
        Directory.SetLastWriteTimeUtc(mods.FullName, timestamp.AddDays(-2));

        foreach (var algorithm in Enum.GetValues<ArchiveAlgorithm>())
        {
            await Task.Run(() => VerifyCheckpointsAsync(algorithm, payload, token), token);
            await VerifyTinyFrameAsync(algorithm, Path.Combine(fixture.FullName, $"{algorithm}-tiny.looseyarchive"), token);
            await VerifyParallelFramesAsync(algorithm, fixture.FullName, token);
            var suffix = algorithm == ArchiveAlgorithm.Lzma2 ? ".tar.xz" : ".tar.zst";
            var archive = Path.Combine(fixture.FullName, algorithm + suffix);
            var restored = Path.Combine(fixture.FullName, "restored-" + algorithm);
            var restoredMods = Path.Combine(fixture.FullName, "restored-mods-" + algorithm);
            var created = await GameArchive.CreateAsync(source.FullName, "Binaries\\game-é.exe", archive, algorithm,
                ArchiveEffort.Maximum, mods.FullName, null, token);
            Require(created.AccessControlDigest == null, "version one archive for inherited permissions");
            await GameArchive.VerifySourceAsync(archive, source.FullName, mods.FullName, token);
            await GameArchive.ExtractAsync(archive, restored, restoredMods, null, token);
            Require(Directory.GetCreationTimeUtc(restored) == timestamp.AddDays(-2), "game root creation time");
            Require(Directory.GetLastWriteTimeUtc(restored) == timestamp.AddDays(-1), "game root modification time");
            Require(Directory.GetCreationTimeUtc(restoredMods) == timestamp.AddDays(-3), "managed root creation time");
            Require(Directory.GetLastWriteTimeUtc(restoredMods) == timestamp.AddDays(-2), "managed root modification time");
            var restoredExecutable = Path.Combine(restored, "Binaries", "game-é.exe");
            Require((await File.ReadAllBytesAsync(restoredExecutable, token)).SequenceEqual(payload), "file bytes");
            Require(File.GetCreationTimeUtc(restoredExecutable) == timestamp.AddDays(-1), "file creation time");
            Require(File.GetLastWriteTimeUtc(restoredExecutable) == timestamp, "file timestamp precision");
            Require(File.GetAttributes(restoredExecutable).HasFlag(FileAttributes.Hidden), "hidden attribute");
            Require(Directory.Exists(Path.Combine(restored, "empty")), "empty directory");
            Require(await File.ReadAllTextAsync(Path.Combine(restoredMods, "install.json"), token) == "fixture records",
                "managed installation records");
            await ExpectRejectedAsync(() => GameArchive.ExtractAsync(archive, restored, restoredMods, null, token));

            var damaged = await File.ReadAllBytesAsync(archive, token);
            damaged[damaged.Length / 4] ^= 0x10;
            var damagedPath = Path.Combine(fixture.FullName, "damaged" + suffix);
            await File.WriteAllBytesAsync(damagedPath, damaged, token);
            await ExpectRejectedAsync(() => GameArchive.ExtractAsync(damagedPath,
                Path.Combine(fixture.FullName, "damaged-game-" + algorithm),
                Path.Combine(fixture.FullName, "damaged-mods-" + algorithm), null, token));
        }

        File.SetAttributes(executable, FileAttributes.Normal);
        var changed = (byte[])payload.Clone();
        changed[^1] ^= 0x01;
        await File.WriteAllBytesAsync(executable, changed, token);
        File.SetLastWriteTimeUtc(executable, timestamp);
        File.SetAttributes(executable, FileAttributes.Archive | FileAttributes.Hidden);
        await ExpectRejectedAsync(() => GameArchive.VerifySourceAsync(
            Path.Combine(fixture.FullName, "Lzma2.tar.xz"), source.FullName, mods.FullName, token));

        if (OperatingSystem.IsWindows())
        {
            await VerifyWindowsAccessControlAsync(fixture.FullName, token);
            var sourceFile = Path.Combine(source.FullName, "ordinary.dat");
            var alternate = sourceFile + ":fixture";
            await File.WriteAllTextAsync(sourceFile, "ordinary", token);
            await File.WriteAllTextAsync(alternate, "alternate data stream", token);
            await ExpectRejectedAsync(() => GameArchive.ValidateSourceAsync(source.FullName, token));
            File.Delete(alternate);

            var hardLink = Path.Combine(source.FullName, "linked.dat");
            Require(CreateHardLink(hardLink, sourceFile, IntPtr.Zero), "a test hard link");
            await ExpectRejectedAsync(() => GameArchive.ValidateSourceAsync(source.FullName, token));
            File.Delete(hardLink);
            await GameArchive.ValidateSourceAsync(source.FullName, token);
        }

        var traversal = Path.Combine(fixture.FullName, "traversal.tar.zst");
        var pathEscape = "game/../../escape";
        var digest = Convert.ToHexString(SHA256.HashData("unexpected"u8));
        var manifest = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            Algorithm = ArchiveAlgorithm.ZStandard,
            Executable = "game/game.exe",
            Entries = new[]
            {
                Metadata("game", directory: true),
                Metadata("game/game.exe", directory: false),
                Metadata(pathEscape, directory: false)
            }
        });
        await using (var output = File.Create(traversal))
        await using (var compression = new CompressionStream(output))
        await using (var writer = new TarWriter(compression))
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "loosey-archive.json")
            {
                DataStream = new MemoryStream(manifest)
            }, token);
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, "game"), token);
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "game/game.exe")
            {
                DataStream = new MemoryStream("unexpected"u8.ToArray())
            }, token);
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, pathEscape)
            {
                DataStream = new MemoryStream("unexpected"u8.ToArray())
            }, token);
        }
        await ExpectRejectedAsync(() => GameArchive.ExtractAsync(traversal,
            Path.Combine(fixture.FullName, "unsafe-stage"), null, null, token));
        Require(!File.Exists(Path.Combine(fixture.FullName, "escape")), "traversal stayed inside staging");

        object Metadata(string name, bool directory) => new
        {
            Name = name,
            Directory = directory,
            Length = directory ? 0 : "unexpected"u8.Length,
            Digest = directory ? null : digest,
            Created = timestamp.Ticks,
            Modified = timestamp.Ticks,
            Accessed = timestamp.Ticks,
            Attributes = directory ? FileAttributes.Directory : FileAttributes.Normal
        };
    }

    private static async Task VerifyZoneIdentifierAsync(string fixture, CancellationToken token)
    {
        const string stream = ":Zone.Identifier";
        var source = Directory.CreateDirectory(Path.Combine(fixture, "zone-game")).FullName;
        var executable = Path.Combine(source, "game.exe");
        var mark = "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=https://example.invalid/game\r\n"u8.ToArray();
        await File.WriteAllTextAsync(executable, "game", token);
        await File.WriteAllBytesAsync(executable + stream, mark, token);
        await File.WriteAllBytesAsync(source + stream, [], token);

        foreach (var algorithm in Enum.GetValues<ArchiveAlgorithm>())
        {
            var archive = Path.Combine(fixture, $"zone-{algorithm}.looseyarchive");
            var restored = Path.Combine(fixture, $"zone-restored-{algorithm}");
            var result = await GameArchive.CreateAsync(source, "game.exe", archive, algorithm, ArchiveEffort.Fast, null, null, token);
            Require(result.AccessControlDigest != null, "a marked archive binds its markers to the saved record");
            await ExpectRejectedAsync(() => GameArchive.ExtractAsync(archive, restored, null, null, token));
            Require(!Directory.Exists(restored), "a marked archive requires its matching record before staging");
            await GameArchive.ExtractAsync(archive, restored, null, null, token, expectedAccessControlDigest: result.AccessControlDigest);
            Require((await File.ReadAllBytesAsync(Path.Combine(restored, "game.exe") + stream, token)).SequenceEqual(mark),
                "restored file carries its original Mark of the Web");
            Require((await File.ReadAllBytesAsync(restored + stream, token)).Length == 0,
                "restored directory carries its empty named stream");
            await GameArchive.VerifySourceAsync(archive, source, null, token);

            var lastWrite = File.GetLastWriteTimeUtc(executable);
            var checkpoints = 0;
            // The sixth checkpoint is inside the single executable's unnamed-stream hash, after scanning its marker.
            await ExpectRejectedAsync(() => GameArchive.VerifySourceAsync(result.VerifiedManifest, source, null, token, async ct =>
            {
                if (++checkpoints != 6)
                    return;
                await File.WriteAllBytesAsync(executable + stream, "[ZoneTransfer]\r\nZoneId=2\r\n"u8.ToArray(), ct);
            }, allowGameOwnerReplacement: false));
            Require((await File.ReadAllBytesAsync(executable + stream, token)).AsSpan().SequenceEqual("[ZoneTransfer]\r\nZoneId=2\r\n"u8),
                "the test changed the marker during the hash");
            await File.WriteAllBytesAsync(executable + stream, mark, token);
            File.SetLastWriteTimeUtc(executable, lastWrite);
        }

        var copy = Path.Combine(fixture, "zone-copy");
        GameArchiveFiles.CopyDirectory(source, copy, token);
        var snapshot = await GameArchiveFiles.SnapshotAsync(source, token);
        Require(await GameArchiveFiles.SnapshotAsync(copy, token) == snapshot,
            "a staging copy preserves its markers");
        var copiedExecutable = Path.Combine(copy, "game.exe");
        var modified = File.GetLastWriteTimeUtc(copiedExecutable);
        await File.WriteAllBytesAsync(copiedExecutable + stream, "[ZoneTransfer]\r\nZoneId=2\r\n"u8.ToArray(), token);
        File.SetLastWriteTimeUtc(copiedExecutable, modified);
        Require(await GameArchiveFiles.SnapshotAsync(copy, token) != snapshot,
            "a staging fingerprint detects changed marker bytes");
    }

    private static async Task VerifySystemPoolGrowthAsync(CancellationToken token)
    {
        const ArchiveAlgorithm algorithm = ArchiveAlgorithm.Lzma2;
        const ArchiveEffort effort = ArchiveEffort.Fast;
        var allowance = GameArchiveCompression.WorkerMemoryMiB(algorithm, effort);
        long available = GameArchiveCompression.SystemReserveMiB + allowance;
        var frame = new byte[CheckpointGameArchiveStream.FrameSize(algorithm)];
        var reported = 0;
        using var archive = new MemoryStream();
        using (var writer = CheckpointGameArchiveStream.OpenWriter(archive, algorithm, effort, _ => Task.CompletedTask,
            token, GameArchiveCompression.SystemMemoryBudget, _ => reported++, frame.LongLength * 3, () => available))
        {
            await writer.WriteAsync(frame, token);
            available = GameArchiveCompression.SystemReserveMiB + allowance - 1;
            await writer.WriteAsync(frame, token);
            Require(reported == 1, "system pool stays at one worker below the growth threshold");

            available = GameArchiveCompression.SystemReserveMiB + 2L * allowance;
            await Task.Delay(1050, token);
            await writer.WriteAsync(frame, token);
            Require(reported == 1, "system pool rechecks available memory and sends another frame without draining");
            await writer.FinishAsync(token);
        }
        Require(reported == 3, "growing the system pool preserves all frames");
    }

    private static async Task VerifyTinyFrameAsync(ArchiveAlgorithm algorithm, string path, CancellationToken token)
    {
        var expected = new byte[] { 12, 34, 56 };
        await using (var output = File.Create(path))
            await GameArchiveCompression.WriteAsync(output, algorithm, ArchiveEffort.Fast,
                (stream, writeToken) => stream.WriteAsync(expected, writeToken).AsTask(), token,
                _ => Task.CompletedTask, estimatedBytes: expected.Length);

        await using var input = File.OpenRead(path);
        var budget = GameArchiveCompression.MinimumCustomMiB;
        await using var reader = GameArchiveCompression.OpenReader(input, out _, token, decodeMemoryMiB: budget);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var actual = new byte[expected.Length];
        await reader.ReadExactlyAsync(actual, deadline.Token);
        Require(actual.SequenceEqual(expected) && reader.ReadByte() == -1, "tiny frame delivered by a single isolated decoder");
    }

    private static async Task VerifyParallelFramesAsync(ArchiveAlgorithm algorithm, string fixture, CancellationToken token)
    {
        var frameSize = CheckpointGameArchiveStream.FrameSize(algorithm);
        var frame = new byte[frameSize];
        frame[0] = 17;
        frame[^1] = 97;
        var reported = new List<int>();
        using var archive = new MemoryStream();
        await GameArchiveCompression.WriteAsync(archive, algorithm, ArchiveEffort.Fast, async (stream, writeToken) =>
        {
            await stream.WriteAsync(frame, writeToken);
            await stream.WriteAsync(frame.AsMemory(1), writeToken);
        }, token, _ => Task.CompletedTask, 1024, reported.Add, estimatedBytes: 2L * frameSize - 1);
        Require(reported.SequenceEqual(new[] { frameSize, frameSize - 1 }), "only written frames advance compression progress");
        using var decoder = GameArchiveCompression.OpenReader(archive, out _, token);
        var first = new byte[frameSize];
        await decoder.ReadExactlyAsync(first, token);
        Require(first.AsSpan().SequenceEqual(frame), "parallel archive first frame");
        await decoder.ReadExactlyAsync(first.AsMemory(0, frameSize - 1), token);
        Require(first.AsSpan(0, frameSize - 1).SequenceEqual(frame.AsSpan(1)) && decoder.ReadByte() == -1,
            "parallel archive frame order");
        Require(GameArchiveCompression.WorkerCount(algorithm, ArchiveEffort.Maximum, 1024) == 1,
            "minimum budget limits maximum effort to one worker");
        if (Environment.ProcessorCount > 2)
            await VerifyParallelDecodeAsync(archive.ToArray(), frame, first, Path.Combine(fixture, $"{algorithm}-frames.looseyarchive"), token);

        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var partial = new MemoryStream();
        try
        {
            await GameArchiveCompression.WriteAsync(partial, algorithm, ArchiveEffort.Fast, async (stream, writeToken) =>
            {
                await stream.WriteAsync(frame, writeToken);
                canceled.Cancel();
            }, canceled.Token, _ => Task.CompletedTask, 1024);
            throw new InvalidOperationException("Cancellation completed an archive with pending worker output.");
        }
        catch (OperationCanceledException) when (canceled.IsCancellationRequested)
        {
            Require(partial.Length == CheckpointGameArchiveStream.Magic.Length + 1, "canceled worker output was discarded");
        }
    }

    private static async Task VerifyParallelDecodeAsync(byte[] archive, byte[] frame, byte[] restored, string path,
        CancellationToken token)
    {
        await File.WriteAllBytesAsync(path, archive, token);
        Task? resumeTask = null;
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var input = File.OpenRead(path))
        await using (var reader = GameArchiveCompression.OpenReader(input, out _, token,
            readToken => resumeTask?.WaitAsync(readToken) ?? Task.CompletedTask, decodeMemoryMiB: 384))
        {
            var parallel = reader as ParallelArchiveFrameReader ??
                throw new InvalidOperationException("File-backed verification did not select the frame decoder pool.");
            await reader.ReadExactlyAsync(restored.AsMemory(0, 256), token);
            using var pausedWorker = Process.GetProcessById(parallel.WorkerProcessIds.First());
            resumeTask = resume.Task;
            var remainder = reader.ReadExactlyAsync(restored.AsMemory(256), token).AsTask();
            try
            {
                await pausedWorker.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(10), token);
                Require(!remainder.IsCompleted, "parallel decode exits its workers and waits at a partially consumed frame");
            }
            finally { resume.SetResult(); }
            await remainder.WaitAsync(TimeSpan.FromSeconds(10), token);
            Require(restored.AsSpan().SequenceEqual(frame), "parallel decode resumes at the exact cursor");
            await reader.ReadExactlyAsync(restored.AsMemory(0, frame.Length - 1), token);
            using var finishedWorker = Process.GetProcessById(parallel.WorkerProcessIds.First());
            Require(restored.AsSpan(0, frame.Length - 1).SequenceEqual(frame.AsSpan(1)) && reader.ReadByte() == -1,
                "parallel decode maintains frame order across a pause");
            Require(finishedWorker.HasExited && !parallel.WorkerProcessIds.Any(), "parallel decode reaps workers at end of data");
        }

        using (var canceled = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (var input = File.OpenRead(path))
        {
            await using var reader = GameArchiveCompression.OpenReader(input, out _, canceled.Token, decodeMemoryMiB: 384);
            await reader.ReadExactlyAsync(restored.AsMemory(0, 1), token);
            using var canceledWorker = Process.GetProcessById(((ParallelArchiveFrameReader)reader).WorkerProcessIds.First());
            canceled.Cancel();
            try
            {
                await reader.ReadExactlyAsync(restored.AsMemory(0, 1), canceled.Token);
                throw new InvalidOperationException("A canceled parallel reader returned bytes.");
            }
            catch (OperationCanceledException) when (canceled.IsCancellationRequested) { }
            await reader.DisposeAsync();
            Require(canceledWorker.HasExited, "parallel decode reaps canceled workers on disposal");
        }

        var header = CheckpointGameArchiveStream.Magic.Length + 1;
        var secondFrame = header + CheckpointGameArchiveStream.FrameHeaderSize +
            BinaryPrimitives.ReadInt32LittleEndian(archive.AsSpan(header + sizeof(int)));
        archive[secondFrame + CheckpointGameArchiveStream.FrameHeaderSize] ^= 0x10;
        await File.WriteAllBytesAsync(path, archive, token);
        await ExpectRejectedAsync(async () =>
        {
            using var input = File.OpenRead(path);
            await using var reader = GameArchiveCompression.OpenReader(input, out _, token, decodeMemoryMiB: 384);
            await reader.ReadExactlyAsync(restored, token);
            Require(restored.AsSpan().SequenceEqual(frame), "corruption does not reorder an earlier verified frame");
            var read = await reader.ReadAsync(restored.AsMemory(0, 1), token);
            throw new InvalidOperationException($"A damaged frame returned {read} bytes without reporting corruption.");
        });
    }

    [SupportedOSPlatform("windows")]
    private static async Task VerifyWindowsAccessControlAsync(string fixture, CancellationToken token)
    {
        var source = Directory.CreateDirectory(Path.Combine(fixture, "acl-game"));
        var child = source.CreateSubdirectory("child");
        var executable = new FileInfo(Path.Combine(child.FullName, "game.exe"));
        await File.WriteAllTextAsync(executable.FullName, "ACL fixture executable", token);

        using var identity = WindowsIdentity.GetCurrent();
        var user = identity.User ?? throw new InvalidOperationException("The ACL fixture requires a Windows user SID.");
        var users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        const InheritanceFlags inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        const AccessControlSections sections = AccessControlSections.Access;
        var rootAccess = source.GetAccessControl(sections);
        rootAccess.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rootAccess.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, inheritance,
            PropagationFlags.None, AccessControlType.Allow));
        rootAccess.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.Modify, inheritance,
            PropagationFlags.None, AccessControlType.Allow));
        var descriptor = new RawSecurityDescriptor(rootAccess.GetSecurityDescriptorBinaryForm(), 0);
        var rootAcl = descriptor.DiscretionaryAcl ?? throw new InvalidOperationException("The ACL fixture requires a DACL.");
        rootAcl.InsertAce(rootAcl.Count, new CommonAce(AceFlags.ContainerInherit | AceFlags.ObjectInherit | AceFlags.InheritOnly,
            AceQualifier.AccessAllowed, 0x10000000, new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null), false, null));
        var aclBytes = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(aclBytes, 0);
        rootAccess.SetSecurityDescriptorBinaryForm(aclBytes, sections);
        source.SetAccessControl(rootAccess);

        var fileAccess = executable.GetAccessControl(sections);
        fileAccess.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        executable.SetAccessControl(fileAccess);

        var rootBefore = source.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections);
        var childBefore = child.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections);
        var fileBefore = executable.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections);
        var archive = Path.Combine(fixture, "acl-game.tar.zst");
        var result = await GameArchive.CreateAsync(source.FullName, @"child\game.exe", archive, ArchiveAlgorithm.ZStandard,
            ArchiveEffort.Fast, null, null, token);
        Require(result.AccessControlDigest?.Length == 64, "access control digest");
        await GameArchive.VerifySourceAsync(archive, source.FullName, null, token);

        var unauthenticated = Path.Combine(fixture, "acl-unauthenticated");
        await ExpectRejectedAsync(() => GameArchive.ExtractAsync(archive, unauthenticated, null, null, token));
        await ExpectRejectedAsync(() => GameArchive.ExtractAsync(archive, unauthenticated, null, null, token,
            expectedAccessControlDigest: new string('0', 64)));
        Require(!Directory.Exists(unauthenticated), "refusing unauthenticated permissions before extraction");

        var restored = new DirectoryInfo(Path.Combine(fixture, "acl-restored"));
        await GameArchive.ExtractAsync(archive, restored.FullName, null, null, token,
            expectedAccessControlDigest: result.AccessControlDigest);
        var restoredChild = new DirectoryInfo(Path.Combine(restored.FullName, "child"));
        var restoredExecutable = new FileInfo(Path.Combine(restoredChild.FullName, "game.exe"));
        Require(restored.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == rootBefore,
            "protected directory permissions");
        Require(restoredChild.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == childBefore,
            "inheritable directory permissions");
        Require(restoredExecutable.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == fileBefore,
            "explicit file permissions");

        var copied = new DirectoryInfo(Path.Combine(fixture, "acl-copied"));
        GameArchiveFiles.CopyDirectory(source.FullName, copied.FullName, token);
        Require(copied.GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == rootBefore &&
            new FileInfo(Path.Combine(copied.FullName, "child", "game.exe"))
                .GetAccessControl(sections).GetSecurityDescriptorSddlForm(sections) == fileBefore,
            "permissions on game and mod staging copies");

        using var tar = new MemoryStream();
        await using (var input = File.OpenRead(archive))
        await using (var decoder = GameArchiveCompression.OpenReader(input, out _, token))
            await decoder.CopyToAsync(tar, token);
        var payloadOffset = tar.GetBuffer().AsSpan(0, checked((int)tar.Length)).IndexOf("ACL fixture executable"u8);
        Require(payloadOffset >= 0, "locating the archived payload");
        tar.GetBuffer()[payloadOffset] ^= 0x20;
        tar.Position = 0;
        var corrupt = Path.Combine(fixture, "acl-corrupt.tar.zst");
        await using (var output = File.Create(corrupt))
            await GameArchiveCompression.WriteAsync(output, ArchiveAlgorithm.ZStandard, ArchiveEffort.Fast, tar.CopyToAsync, token);
        var corruptStage = Path.Combine(fixture, "acl-corrupt-stage");
        await ExpectRejectedAsync(() => GameArchive.ExtractAsync(corrupt, corruptStage, null, null, token,
            expectedAccessControlDigest: result.AccessControlDigest));
        Require(Directory.Exists(corruptStage) && GameArchiveAccessControl.ReadSource(corruptStage, directory: true) == null,
            "keeping staging permissions until every content hash is verified");

        await VerifyWindowsOwnerReplacementAsync(fixture, source, executable, identity, fileBefore, token);
        fileAccess.AddAccessRule(new FileSystemAccessRule(users, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        executable.SetAccessControl(fileAccess);
        await ExpectRejectedAsync(() => GameArchive.VerifySourceAsync(archive, source.FullName, null, token));
    }

    [SupportedOSPlatform("windows")]
    private static async Task VerifyWindowsOwnerReplacementAsync(string fixture, DirectoryInfo source, FileInfo executable,
        WindowsIdentity identity, string expectedAccess, CancellationToken token)
    {
        var foreignOwner = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        if (Equals(foreignOwner, identity.Owner))
            foreignOwner = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        Require(GameArchiveAccessControl.HasReproducibleOwner(executable.FullName, directory: false), "original file owner");

        var originalSecurity = executable.GetAccessControl(AccessControlSections.Owner);
        var originalOwner = originalSecurity.GetOwner(typeof(SecurityIdentifier))
            ?? throw new InvalidOperationException("The ACL fixture requires a reproducible file owner.");
        var foreignSecurity = new FileSecurity();
        foreignSecurity.SetOwner(foreignOwner);
        // The policy check remains testable even when a standard Windows account cannot assign another owner.
        await ExpectRejectedAsync(() =>
        {
            GameArchiveAccessControl.RequireSourceOwner(foreignSecurity, identity, executable.FullName, allowGameOwnerReplacement: false);
            return Task.CompletedTask;
        });
        GameArchiveAccessControl.RequireSourceOwner(foreignSecurity, identity, executable.FullName, allowGameOwnerReplacement: true);

        var ownerChanged = false;
        try
        {
            executable.SetAccessControl(foreignSecurity);
            ownerChanged = true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException)
        {
            // Owner assignment depends on the test account's Windows privileges.
        }

        try
        {
            if (ownerChanged)
            {
                Require(!GameArchiveAccessControl.HasReproducibleOwner(executable.FullName, directory: false), "a foreign file owner");
                await ExpectRejectedAsync(() => GameArchive.ValidateSourceAsync(source.FullName, token));
            }

            await GameArchive.ValidateSourceAsync(source.FullName, token, allowGameOwnerReplacement: true);
            var copied = Path.Combine(fixture, "acl-owner-move");
            GameArchiveFiles.CopyDirectory(source.FullName, copied, token, allowGameOwnerReplacement: true);
            var copy = new FileInfo(Path.Combine(copied, "child", "game.exe"));
            Require(GameArchiveAccessControl.HasReproducibleOwner(copy.FullName, directory: false) &&
                copy.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access) == expectedAccess &&
                await GameArchiveFiles.SnapshotAsync(copied, token) ==
                await GameArchiveFiles.SnapshotAsync(source.FullName, token, allowGameOwnerReplacement: true),
                "verified game copy preserves permissions under the current Windows owner");

            var archive = Path.Combine(fixture, "acl-owner.tar.zst");
            var result = await GameArchive.CreateAsync(source.FullName, @"child\game.exe", archive, ArchiveAlgorithm.ZStandard,
                ArchiveEffort.Fast, null, null, token, allowGameOwnerReplacement: true);
            await GameArchive.VerifySourceAsync(archive, source.FullName, null, token, allowGameOwnerReplacement: true);
            if (ownerChanged)
                Require(!GameArchiveAccessControl.HasReproducibleOwner(executable.FullName, directory: false), "leaving the original owner intact");

            var restored = Path.Combine(fixture, "acl-owner-restored");
            await GameArchive.ExtractAsync(archive, restored, null, null, token, expectedAccessControlDigest: result.AccessControlDigest);
            var file = new FileInfo(Path.Combine(restored, "child", "game.exe"));
            Require(GameArchiveAccessControl.HasReproducibleOwner(file.FullName, directory: false) &&
                file.GetAccessControl(AccessControlSections.Access).GetSecurityDescriptorSddlForm(AccessControlSections.Access) == expectedAccess,
                "normal restored ownership with the archived permissions");
        }
        finally
        {
            if (ownerChanged)
            {
                originalSecurity.SetOwner(originalOwner);
                executable.SetAccessControl(originalSecurity);
            }
        }
    }

    private static async Task VerifyCheckpointsAsync(ArchiveAlgorithm algorithm, byte[] payload, CancellationToken token)
    {
        using var framed = new CheckpointFixtureStream();
        var resumeWriter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateAfterFirstWrite = false;
        var write = GameArchiveCompression.WriteAsync(framed, algorithm, ArchiveEffort.Fast, async (stream, writeToken) =>
        {
            await stream.WriteAsync(payload.AsMemory(0, 4096), writeToken);
            gateAfterFirstWrite = true;
            await stream.WriteAsync(payload.AsMemory(4096), writeToken);
        }, token, writeToken => gateAfterFirstWrite ? resumeWriter.Task.WaitAsync(writeToken) : Task.CompletedTask);
        try
        {
            await Task.WhenAny(write, framed.Persisted.Task).WaitAsync(TimeSpan.FromSeconds(10), token);
            if (write.IsCompleted)
                await write;
            Require(!write.IsCompleted, "writer waiting at a frame boundary");
            Require(await framed.Persisted.Task == 4096, "partial frame checkpoint written before waiting");
        }
        finally
        {
            resumeWriter.TrySetResult();
        }
        await write.WaitAsync(TimeSpan.FromSeconds(10), token);

        using (var reader = GameArchiveCompression.OpenReader(framed, out var detected, token))
        {
            Require(detected == algorithm, "framed codec detection");
            using var restored = new MemoryStream();
            await reader.CopyToAsync(restored, token);
            Require(restored.ToArray().SequenceEqual(payload), "independent compressed frames");
        }

        using var legacy = new MemoryStream();
        await GameArchiveCompression.WriteAsync(legacy, algorithm, ArchiveEffort.Fast,
            (stream, writeToken) => stream.WriteAsync(payload, writeToken).AsTask(), token);
        foreach (var source in new[] { framed, legacy })
        {
            var resumeReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var pauseReader = false;
            using var reader = GameArchiveCompression.OpenReader(source, out _, token,
                readToken => pauseReader ? resumeReader.Task.WaitAsync(readToken) : Task.CompletedTask);
            var restored = new byte[payload.Length];
            await reader.ReadExactlyAsync(restored.AsMemory(0, 256), token);
            pauseReader = true;
            var pending = reader.ReadExactlyAsync(restored.AsMemory(256), token).AsTask();
            var waiting = !pending.IsCompleted;
            resumeReader.SetResult();
            Require(waiting, "reader waiting with an open frame");
            await pending.WaitAsync(TimeSpan.FromSeconds(10), token);
            var end = await reader.ReadAsync(new byte[1], token);
            Require(restored.SequenceEqual(payload) && end == 0, "reopening at the decoded cursor");
        }

        var bytes = framed.ToArray();
        var damaged = (byte[])bytes.Clone();
        damaged[damaged.Length / 2] ^= 0x10;
        var oversized = (byte[])bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(oversized.AsSpan(CheckpointGameArchiveStream.Magic.Length + 1), Int32.MaxValue);
        await RejectFrame(damaged);
        await RejectFrame(oversized);
        await RejectFrame(bytes[..^1]);
        await RejectFrame([.. bytes, 1]);

        async Task RejectFrame(byte[] input)
        {
            using var source = new MemoryStream(input);
            await ExpectRejectedAsync(async () =>
            {
                using var reader = GameArchiveCompression.OpenReader(source, out _, token);
                await reader.CopyToAsync(Stream.Null, token);
            });
        }
    }

    private sealed class CheckpointFixtureStream : MemoryStream
    {
        public TaskCompletionSource<int> Persisted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            var offset = CheckpointGameArchiveStream.Magic.Length + 1;
            if (Length >= offset + sizeof(int))
            {
                var rawLength = BinaryPrimitives.ReadInt32LittleEndian(GetBuffer().AsSpan(offset));
                if (rawLength > 0)
                    Persisted.TrySetResult(rawLength);
            }
            return base.FlushAsync(cancellationToken);
        }
    }

    private static async Task ExpectRejectedAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception error) when (error is IOException or InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException("The archive fixture expected the operation to be rejected.");
    }

    private static void Require(bool condition, string check)
    {
        if (!condition)
            throw new InvalidOperationException($"The archive fixture failed to preserve {check}.");
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr attributes);
}
