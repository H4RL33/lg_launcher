using System.Formats.Tar;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SharpCompress.Compressors.ZStandard;

namespace LGLauncher;

internal static class GameArchiveVerification
{
    public static async Task RunAsync(string root, CancellationToken token)
    {
        var fixture = Directory.CreateDirectory(Path.Combine(root, "archive-codec"));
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
            var suffix = algorithm == ArchiveAlgorithm.Lzma2 ? ".tar.xz" : ".tar.zst";
            var archive = Path.Combine(fixture.FullName, algorithm + suffix);
            var restored = Path.Combine(fixture.FullName, "restored-" + algorithm);
            var restoredMods = Path.Combine(fixture.FullName, "restored-mods-" + algorithm);
            await GameArchive.CreateAsync(source.FullName, "Binaries\\game-é.exe", archive, algorithm,
                ArchiveEffort.Maximum, mods.FullName, null, token);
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
