namespace LGLauncher;

internal sealed record ModArchiveInstallation(Guid Id, string LiveFolder);

internal sealed partial class ModTransactions
{
    // The archive journal owns publication and recovery. Hold this gate from ownership discovery through publication.
    internal async Task<T> WithArchiveLockAsync<T>(Func<Task<T>> operation, CancellationToken token)
    {
        await _operations.WaitAsync(token).ConfigureAwait(false);
        try { return await operation().ConfigureAwait(false); }
        finally { _operations.Release(); }
    }

    internal ModArchiveInstallation? FindArchiveInstallation(string gameRoot)
    {
        ModArchiveInstallation? installation = null;
        foreach (var folder in Folders())
        {
            if (ReadJournal(folder) is { } journal && Overlaps(gameRoot, journal.Target.Root))
                throw new InvalidDataException("Recover the pending mod operation before archiving this game.");
            if (ReadState(folder)?.Installation is not { } record || !Overlaps(gameRoot, record.Target.Root)) continue;
            if (installation != null || !String.Equals(gameRoot, record.Target.Root, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(folder, Folder(record.Id), StringComparison.OrdinalIgnoreCase) || record.Id == Guid.Empty)
                throw new InvalidDataException("Managed mod ownership overlaps the game folder. Review the installation before archiving.");
            installation = new(record.Id, folder);
        }
        return installation;
    }

    internal string GetArchiveInstallationPath(Guid id) => Folder(id);

    internal void StageArchiveInstallation(ModArchiveInstallation installation, string liveGameRoot, string? stagedGameRoot,
        string stagedInstallation, CancellationToken token, Func<CancellationToken, Task>? checkpoint = null)
    {
        if (FindArchiveInstallation(liveGameRoot) != installation)
            throw new InvalidDataException("The managed mod installation changed before archiving.");
        GameArchiveFiles.CopyDirectory(installation.LiveFolder, stagedInstallation, token, checkpoint);
        var record = ReadArchiveRecord(installation.Id, stagedInstallation, liveGameRoot);
        var liveTarget = CaptureArchiveTarget(record, liveGameRoot);
        if (!record.Target.SameFolder(liveTarget))
            throw new InvalidDataException("The original managed game folder could not be verified.");
        RequireIdle(liveTarget);
        if (stagedGameRoot == null)
        {
            VerifyArchiveBackups(record, stagedInstallation, token);
            return;
        }

        var stagedTarget = CaptureArchiveTarget(record, stagedGameRoot);
        if (stagedTarget.Build != liveTarget.Build)
            throw new InvalidDataException("The staged mod installation belongs to a different game build.");
        Uninstall(stagedInstallation, record, stagedTarget, record.Target.Matches(liveTarget),
            archiveEditedConfiguration: true, token, provider: null, requireFullRemoval: true);
    }

    internal void ValidateArchiveInstallation(Guid id, string restoredInstallation, string originalGameRoot, string restoredGameRoot,
        CancellationToken token)
    {
        if (FindArchiveInstallation(originalGameRoot) != null)
            throw new InvalidDataException("The original game folder already has a managed mod installation.");
        var record = ReadArchiveRecord(id, restoredInstallation, originalGameRoot);
        var target = CaptureArchiveTarget(record, restoredGameRoot);
        if (target.RootCreatedUtc != record.Target.RootCreatedUtc)
            throw new InvalidDataException("The archived mod record belongs to a different game folder.");
        VerifyArchiveBackups(record, restoredInstallation, token);
    }

    private static ModInstallationRecord ReadArchiveRecord(Guid id, string folder, string gameRoot)
    {
        var record = ReadState(folder)?.Installation;
        if (ReadJournal(folder) != null || record?.Target == null || record.Id != id || id == Guid.Empty ||
            !String.Equals(gameRoot, record.Target.Root, StringComparison.OrdinalIgnoreCase) || record.Files is not { Length: > 0 } ||
            record.Packages == null || record.CreatedDirectories == null)
            throw new InvalidDataException("The archive does not contain a matching managed mod record.");

        var executable = ModPaths.Relative(record.Target.Executable);
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var backups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in record.Files)
        {
            var relative = ModPaths.Relative(file.Relative);
            if (!owned.Add(relative) || relative.Equals(executable, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Ambiguous managed mod ownership for {relative}.");
            if (file.Original == null && file.OriginalBackup == null) continue;
            if (file.Original != null && file.OriginalBackup is { } backup)
            {
                var backupPath = ModPaths.Relative(backup);
                if (backupPath.StartsWith("original/", StringComparison.OrdinalIgnoreCase) && backups.Add(backupPath)) continue;
            }
            throw new InvalidDataException($"Invalid rollback record for {relative}.");
        }
        foreach (var relative in record.CreatedDirectories) ModPaths.Relative(relative);
        return record;
    }

    private static GameInstallTarget CaptureArchiveTarget(ModInstallationRecord record, string root) =>
        GameInstallTarget.Capture(root, ModPaths.Within(root, record.Target.Executable));

    private static void VerifyArchiveBackups(ModInstallationRecord record, string folder, CancellationToken token)
    {
        foreach (var file in record.Files)
        {
            token.ThrowIfCancellationRequested();
            if (file.Original is { } original && !MatchesBackup(folder, file.OriginalBackup, original))
                throw new InvalidDataException($"The managed mod rollback file is unavailable or damaged: {file.Relative}");
        }
    }

    private static bool Overlaps(string left, string right) =>
        String.Equals(left, right, StringComparison.OrdinalIgnoreCase) || Contains(left, right) || Contains(right, left);
}
