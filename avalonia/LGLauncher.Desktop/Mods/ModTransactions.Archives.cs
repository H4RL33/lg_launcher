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

    internal async Task MoveGameAsync(string source, string destination, Func<Task> publish, Func<bool> save, CancellationToken token)
    {
        if (!_operations.Wait(0)) throw new IOException("Wait for the mod file operation to finish.");
        try
        {
            var state = await Task.Run(() => FindMovingInstallation(source, destination, token), token);
            await publish();
            if (state?.Installation is not { } record)
            {
                if (!save()) throw new IOException("The library could not be saved. The original game was kept.");
                return;
            }

            var root = Path.GetFullPath(Path.Combine(destination, Path.GetRelativePath(source, record.Target.Root)));
            var target = await Task.Run(() => CaptureArchiveTarget(record, root));
            if (target.Build != record.Target.Build)
                throw new InvalidDataException("The managed game executable changed during the move.");

            // Only the root and its creation time move. Keep ownership, user edits and original backups intact.
            var path = StatePath(Folder(record.Id));
            var saved = false;
            ModInstallState.Write(path, state with { Installation = record with { Target = target } });
            try
            {
                saved = save();
                if (!saved) throw new IOException("The library could not be saved. The original game was kept.");
            }
            finally
            {
                if (!saved) ModInstallState.Write(path, state);
            }
        }
        finally { _operations.Release(); }
    }

    private State? FindMovingInstallation(string source, string destination, CancellationToken token)
    {
        State? moving = null;
        foreach (var folder in Folders())
        {
            token.ThrowIfCancellationRequested();
            if (ReadJournal(folder) is { } journal && (Overlaps(source, journal.Target.Root) || Overlaps(destination, journal.Target.Root)))
                throw new InvalidDataException("Recover the pending mod operation before moving this game.");
            var state = ReadState(folder);
            if (state?.Installation is not { } record) continue;
            if (Overlaps(destination, record.Target.Root))
                throw new InvalidDataException("A managed mod installation already uses the destination.");
            if (!Overlaps(source, record.Target.Root)) continue;
            if (moving != null || Contains(record.Target.Root, source) ||
                !String.Equals(folder, Folder(record.Id), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Managed mod ownership overlaps the game folder. Review the installation before moving.");
            ReadArchiveRecord(record.Id, folder, record.Target.Root);
            var live = CaptureArchiveTarget(record, record.Target.Root);
            if (!record.Target.Matches(live))
                throw new InvalidDataException("The managed game folder or build changed. Review its mods before moving.");
            RequireIdle(live);
            VerifyArchiveBackups(record, folder, token);
            moving = state;
        }
        return moving;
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
