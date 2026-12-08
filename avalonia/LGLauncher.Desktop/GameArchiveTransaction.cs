using System.Security.Cryptography;
using System.Text.Json;

namespace LGLauncher;

internal sealed record GameArchiveJournal(Guid Id, string GameId, GameArchiveRecord Archive,
    bool Restoring, Guid? ModId, GameArchiveIdentity? Prepared = null, string? MoveSource = null,
    GameArchiveIdentity? MoveSourceIdentity = null, string? MoveSha256 = null);

internal sealed record GameArchiveIdentity(long Length, DateTime Created, DateTime Modified)
{
    internal static GameArchiveIdentity Read(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("The archive file is unavailable.", path);
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("The archive file is a link.");
        return new(file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);
    }
}

internal sealed class GameArchiveTransaction
{
    private readonly string _journalFile;
    private GameArchiveJournal _journal;
    internal GameArchiveJournal Journal => _journal;
    internal string InstallRoot => _journal.Archive.InstallRoot;
    internal string ArchiveFile => _journal.Archive.File;
    internal string GameStage => Sibling(InstallRoot, "stage");
    internal string GameBackup => Sibling(InstallRoot, "retired");
    internal string ArchiveStage => Sibling(ArchiveFile, "partial") +
        (Path.GetExtension(ArchiveFile).ToLowerInvariant() switch
        {
            ".looseyarchive" => ".looseyarchive",
            ".xz" => ".tar.xz",
            _ => ".tar.zst"
        });
    internal string? ModsLive { get; }
    internal string? ModsStage => ModsLive == null ? null : Sibling(ModsLive, "mods-stage");
    internal string? ModsBackup => ModsLive == null ? null : Sibling(ModsLive, "mods-retired");
    internal string? StagedInstallation => ModsStage == null ? null : Path.Combine(ModsStage, _journal.ModId!.Value.ToString("N"));

    private string Marker => $".loosey-archive-{_journal.Id:N}.marker";
    private string Sibling(string path, string type) =>
        Path.Combine(Path.GetDirectoryName(path)!, $".loosey-archive-{_journal.Id:N}.{type}");

    private GameArchiveTransaction(string profile, GameArchiveJournal journal, Func<Guid, string> modPath)
    {
        _journalFile = JournalPath(profile);
        _journal = journal;
        if (journal.Id == Guid.Empty || string.IsNullOrWhiteSpace(journal.GameId) || journal.Archive == null ||
            string.IsNullOrWhiteSpace(InstallRoot) || string.IsNullOrWhiteSpace(ArchiveFile) ||
            !Path.IsPathFullyQualified(InstallRoot) || !Path.IsPathFullyQualified(ArchiveFile) ||
            Path.GetDirectoryName(InstallRoot) == null || Path.GetDirectoryName(ArchiveFile) == null ||
            GameArchiveFiles.Contains(InstallRoot, ArchiveFile) || GameArchiveFiles.Overlaps(InstallRoot, profile))
            throw new InvalidDataException("The archive recovery record contains invalid paths.");
        GameArchiveFiles.CheckAncestors(InstallRoot);
        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(ArchiveFile)!);
        if (journal.MoveSource is { } source)
        {
            if (journal.Restoring || journal.ModId != null || !Path.IsPathFullyQualified(source) ||
                Path.GetDirectoryName(source) is not { } sourceDirectory ||
                String.Equals(source, ArchiveFile, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(Path.GetFileName(source), Path.GetFileName(ArchiveFile), StringComparison.OrdinalIgnoreCase) ||
                GameArchiveFiles.Contains(profile, source) || GameArchiveFiles.Contains(profile, ArchiveFile) ||
                GameArchiveFiles.Contains(InstallRoot, source))
                throw new InvalidDataException("The archive move contains invalid paths.");
            GameArchiveFiles.CheckAncestors(sourceDirectory);
        }
        if (journal.ModId is { } modId)
        {
            ModsLive = modPath(modId);
            GameArchiveFiles.CheckAncestors(ModsLive);
        }
    }

    internal static GameArchiveTransaction Begin(string profile, GameArchiveJournal journal, Func<Guid, string> modPath)
    {
        var transaction = new GameArchiveTransaction(profile, journal, modPath);
        transaction.Write(overwrite: false);
        return transaction;
    }

    internal static GameArchiveTransaction? Read(string profile, Func<Guid, string> modPath)
    {
        var path = JournalPath(profile);
        if (!File.Exists(path)) return null;
        using var input = File.OpenRead(path);
        var journal = JsonSerializer.Deserialize<GameArchiveJournal>(input)
            ?? throw new InvalidDataException("The archive recovery record could not be read.");
        return new GameArchiveTransaction(profile, journal, modPath);
    }

    private static string JournalPath(string profile) => Path.Combine(profile, "game-archive-operation.json");

    internal static bool HasPending(string profile) => File.Exists(JournalPath(profile));

    private void Write(bool overwrite)
    {
        var temporary = _journalFile + ".tmp";
        using (var output = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(output, _journal);
            output.Flush(flushToDisk: true);
        }
        File.Move(temporary, _journalFile, overwrite);
    }

    internal void Publish(GameArchiveIdentity? verified = null, long? originalSize = null, string? accessControlDigest = null)
    {
        GameArchiveFiles.CheckAncestors(InstallRoot);
        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(ArchiveFile)!);
        if (_journal.Restoring)
        {
            WriteMarker(GameStage);
            if (StagedInstallation is { } staged) WriteMarker(staged);
        }
        else if (_journal.Archive.ModInstallationId == null && StagedInstallation is { } replacement)
        {
            WriteMarker(replacement);
        }
        var identity = GameArchiveIdentity.Read(_journal.Restoring ? ArchiveFile : ArchiveStage);
        if (verified != null && identity != verified)
            throw new IOException("The archive was replaced during the operation.");
        var archive = originalSize is { } size
            ? _journal.Archive with { OriginalSize = size, AccessControlDigest = accessControlDigest }
            : _journal.Archive;
        _journal = _journal with { Prepared = identity, Archive = archive };
        Write(overwrite: true);

        if (_journal.Restoring)
        {
            Directory.Move(GameStage, InstallRoot);
            if (StagedInstallation is { } staged) Directory.Move(staged, ModsLive!);
        }
        else
        {
            File.Move(ArchiveStage, ArchiveFile);
            Directory.Move(InstallRoot, GameBackup);
            if (ModsLive is { } current)
            {
                Directory.Move(current, ModsBackup!);
                if (_journal.Archive.ModInstallationId == null) Directory.Move(StagedInstallation!, current);
            }
        }
    }

    internal async Task CopyMoveAsync(IProgress<int>? progress, CancellationToken token, Func<CancellationToken, Task> checkpoint)
    {
        var source = _journal.MoveSource ?? throw new InvalidOperationException("This archive is not being moved.");
        var identity = GameArchiveIdentity.Read(source);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        var percent = -1;
        string checksum;
        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, true))
        {
            await using (var output = new FileStream(ArchiveStage, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, true))
            {
                while (true)
                {
                    await checkpoint(token);
                    var read = await input.ReadAsync(buffer, token);
                    if (read == 0) break;
                    digest.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read), token);
                    Report(input.Position, 0, 79);
                }
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            Report(0, 80, 19);
            await using var copied = File.OpenRead(ArchiveStage);
            checksum = Convert.ToHexString(digest.GetHashAndReset());
            while (true)
            {
                await checkpoint(token);
                var read = await copied.ReadAsync(buffer, token);
                if (read == 0) break;
                digest.AppendData(buffer, 0, read);
                Report(copied.Position, 80, 19);
            }
            if (copied.Length != identity.Length || checksum != Convert.ToHexString(digest.GetHashAndReset()))
                throw new IOException("The archive copy did not match the original.");
        }
        if (GameArchiveIdentity.Read(source) != identity)
            throw new IOException("The source archive changed while it was being copied.");
        _journal = _journal with { MoveSourceIdentity = identity, Prepared = GameArchiveIdentity.Read(ArchiveStage), MoveSha256 = checksum };

        void Report(long position, int start, int range)
        {
            var next = start + (int)(range * Math.Min(1, position / (double)Math.Max(1, identity.Length)));
            if (next == percent) return;
            percent = next;
            progress?.Report(percent);
        }
    }

    internal void PublishMove()
    {
        var source = _journal.MoveSource ?? throw new InvalidOperationException("This archive is not being moved.");
        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(source)!);
        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(ArchiveFile)!);
        if (GameArchiveIdentity.Read(source) != _journal.MoveSourceIdentity ||
            GameArchiveIdentity.Read(ArchiveStage) != _journal.Prepared)
            throw new IOException("The archive changed before the move could complete.");
        Write(overwrite: true);
        File.Move(ArchiveStage, ArchiveFile);
    }

    internal void Reconcile(bool committed, bool recovering = false)
    {
        if (_journal.MoveSource is { } source)
        {
            ReconcileMove(source, committed, recovering);
            return;
        }
        if (committed)
        {
            if (_journal.Restoring)
            {
                if (!Directory.Exists(InstallRoot) || ModsLive is { } restoredMods && !Directory.Exists(restoredMods))
                    throw new IOException("The restored game or its mod data is unavailable. The archive was kept.");
                if (File.Exists(ArchiveFile))
                {
                    if (!File.Exists(Path.Combine(InstallRoot, Marker)) ||
                        ModsLive is { } restoredState && !File.Exists(Path.Combine(restoredState, Marker)))
                        throw new IOException("The restored folder was replaced. The archive was kept.");
                    RequireVerifiedArchive();
                    File.Delete(ArchiveFile);
                }
                RemoveMarker(InstallRoot);
            }
            else
            {
                RequireVerifiedArchive();
                GameArchiveFiles.DeleteDirectory(GameBackup);
                if (ModsBackup is { } backup) GameArchiveFiles.DeleteDirectory(backup);
            }
            if (ModsLive is { } live) RemoveMarker(live);
        }
        else if (_journal.Restoring)
        {
            RollBackPublication(InstallRoot, GameStage);
            if (ModsLive is { } live) RollBackPublication(live, StagedInstallation!);
        }
        else
        {
            if (ModsBackup is { } backup && Directory.Exists(backup))
            {
                RollBackPublication(ModsLive!, StagedInstallation!);
                Directory.Move(backup, ModsLive!);
            }
            if (Directory.Exists(GameBackup)) Directory.Move(GameBackup, InstallRoot);
            if (_journal.Prepared != null && Directory.Exists(InstallRoot) && !File.Exists(ArchiveStage) && File.Exists(ArchiveFile))
            {
                RequireVerifiedArchive();
                File.Delete(ArchiveFile);
            }
        }

        File.Delete(ArchiveStage);
        GameArchiveFiles.DeleteDirectory(GameStage);
        if (ModsStage is { } mods) GameArchiveFiles.DeleteDirectory(mods);
        File.Delete(_journalFile);
    }

    private void ReconcileMove(string source, bool committed, bool recovering)
    {
        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(source)!);
        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(ArchiveFile)!);
        if (committed)
        {
            RequireVerifiedArchive();
            if (Path.Exists(source))
            {
                if (GameArchiveIdentity.Read(source) != _journal.MoveSourceIdentity)
                    throw new IOException("The original archive changed after copying. Both files were kept.");
                if (recovering && _journal.MoveSha256 is { } expected)
                {
                    using var destination = File.OpenRead(ArchiveFile);
                    if (Convert.ToHexString(SHA256.HashData(destination)) != expected)
                        throw new IOException("The recovered archive copy failed checksum verification. Both files were kept.");
                }
                File.Delete(source);
            }
        }
        else if (_journal.Prepared != null && !File.Exists(ArchiveStage) && File.Exists(ArchiveFile))
        {
            if (GameArchiveIdentity.Read(source) != _journal.MoveSourceIdentity)
                throw new IOException("The original archive is unavailable. The copy was kept.");
            RequireVerifiedArchive();
            File.Delete(ArchiveFile);
        }
        File.Delete(ArchiveStage);
        File.Delete(_journalFile);
    }
    private void RollBackPublication(string live, string staged)
    {
        if (_journal.Prepared != null && File.Exists(Path.Combine(live, Marker)))
            Directory.Move(live, staged);
    }

    private void RequireVerifiedArchive()
    {
        if (_journal.Prepared == null || !File.Exists(ArchiveFile) || GameArchiveIdentity.Read(ArchiveFile) != _journal.Prepared)
            throw new IOException("The verified archive was replaced or is unavailable. The remaining files were kept.");
    }

    private void WriteMarker(string directory)
    {
        var timestamp = Directory.GetLastWriteTimeUtc(directory);
        using var file = new FileStream(Path.Combine(directory, Marker), FileMode.CreateNew, FileAccess.Write, FileShare.None);
        file.Write(BitConverter.GetBytes(timestamp.Ticks));
        file.Flush(flushToDisk: true);
        Directory.SetLastWriteTimeUtc(directory, timestamp);
    }

    private void RemoveMarker(string directory)
    {
        var marker = Path.Combine(directory, Marker);
        if (!File.Exists(marker)) return;
        var timestamp = Directory.GetLastWriteTimeUtc(directory);
        var ticks = File.ReadAllBytes(marker);
        File.Delete(marker);
        var originalTicks = ticks.Length == sizeof(long) ? BitConverter.ToInt64(ticks) : timestamp.Ticks;
        if (originalTicks >= 0 && originalTicks <= DateTime.MaxValue.Ticks)
            Directory.SetLastWriteTimeUtc(directory, new DateTime(originalTicks, DateTimeKind.Utc));
    }
}
