namespace LGLauncher;

internal sealed partial class Launcher
{
    private sealed record QueuedArchive(Game Game, string Executable, GameArchiveRecord? Original,
        FooterOperation Operation, Func<FooterOperation, Task> Run)
    {
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly List<QueuedArchive> _archiveQueue = [];
    private bool _pumpingArchiveQueue;

    private bool IsGameArchiveQueued(Game game) => _archiveQueue.Any(item => item.Game.Id == game.Id);

    private bool CanRequestGameArchive(Game game) => game.Archive != null ? ArchiveAvailable(game) : CanQueueStorageJob(game);

    private bool CanQueueStorageJob(Game game) =>
        !_closed && !_allowClose && !_updateHandoff && !_archiveRecoveryPending &&
        !ArchiveOwnsGame(game) && !IsGameArchiveQueued(game) && !_playing.Contains(game.Id) &&
        game.SetupTransferId == null && (game.Archive != null || File.Exists(game.Path));

    private Task EnqueueGameArchive(Game game, GameArchiveRecord archive, bool removeMods,
        ModArchiveInstallation? installation, ArchiveEffort effort, int memoryMiB)
    {
        if (!CanRequestGameArchive(game) || game.Archive != null || !_library.Games.Contains(game))
            throw new IOException("The game is unavailable or already has an archive request.");

        var installationId = installation?.Id;
        return EnqueueStorageJob(game, "Archiving game", async operation =>
        {
            ValidateArchiveSource(game, archive.InstallRoot);
            ValidateArchiveDestination(archive.InstallRoot, Path.GetDirectoryName(archive.File)!);
            if (Path.Exists(archive.File))
                throw new IOException("The archive destination is already in use. Queue the game again to choose another location.");
            var current = _modTransactions.FindArchiveInstallation(archive.InstallRoot);
            if (current?.Id != installationId)
                throw new IOException("The game's managed mods changed. Queue it again to review the archive options.");
            _ = GameArchiveCompression.WorkerCount(archive.Algorithm ?? DefaultArchiveAlgorithm, effort, memoryMiB);

            await RunGameArchive(game, archive, restoring: false, removeMods, current,
                effort, memoryMiB, operation);
        });
    }

    private Task EnqueueStorageJob(Game game, string title, Func<FooterOperation, Task> run)
    {
        if (!CanQueueStorageJob(game) || !_library.Games.Contains(game))
            throw new IOException("The game is unavailable or already queued.");

        var operation = BeginFooterOperation(title, game.Title, "Queued", () => CancelQueuedArchive(game),
            openFlyout: false, queuedForArchive: true);
        var request = new QueuedArchive(game, game.Path, game.Archive, operation, run);
        _archiveQueue.Add(request);
        ArchiveActivityChanged?.Invoke();
        UpdateArchiveQueuePositions();
        OpenFooterFlyout(OpenOperations, "Operations", BuildOperations);
        PumpArchiveQueue();
        return request.Completion.Task;
    }

    private bool CanStartQueuedArchive =>
        !_closed && !_allowClose && !_archiveOperation && !_archiveRecoveryPending && !_modFileOperation && !_updateHandoff &&
        _webFileOperationsActive == 0 && _webTransferActions.Count == 0;

    private void PumpArchiveQueue()
    {
        if (_pumpingArchiveQueue || _archiveQueueDragActive || _archiveQueue.Count == 0 || !CanStartQueuedArchive) return;
        _ = RunArchiveQueue();
    }

    private async Task RunArchiveQueue()
    {
        _pumpingArchiveQueue = true;
        try
        {
            while (!_archiveQueueDragActive && _archiveQueue.Count > 0 && CanStartQueuedArchive)
            {
                var item = _archiveQueue[0];
                if (_playing.Contains(item.Game.Id))
                {
                    item.Operation.Stage = "Waiting for the game to close…";
                    UpdateOperationRow(item.Operation);
                    break;
                }

                _archiveQueue.RemoveAt(0);
                UpdateArchiveQueuePositions();
                try
                {
                    if (!_library.Games.Contains(item.Game) || item.Game.Archive != item.Original || !ArchiveAvailable(item.Game) ||
                        !String.Equals(item.Game.Path, item.Executable, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The game changed or is unavailable. Queue it again after checking its installation.");

                    await item.Run(item.Operation);
                }
                catch (Exception error) when (IsArchiveError(error) || ModTransactions.ModFailure(error))
                {
                    if (!item.Operation.Finished) FinishFooterOperation(item.Operation, error.Message);
                    ArchiveActivityChanged?.Invoke();
                }
                finally
                {
                    item.Operation.QueuedForArchive = false;
                    if (!item.Operation.Finished) FinishFooterOperation(item.Operation, "The operation could not start.");
                    item.Completion.TrySetResult();
                    if (!_archiveQueueDragActive) RefreshFooterFlyout(OpenOperations);
                }
            }
        }
        finally
        {
            _pumpingArchiveQueue = false;
        }
    }

    private void BeginQueuedMove(FooterOperation operation, Action cancel, string stage)
    {
        operation.QueuedForArchive = false;
        operation.Cancel = cancel;
        operation.Stage = stage;
        operation.Elapsed.Restart();
        RefreshFooterFlyout(OpenOperations);
    }

    private void BeginQueuedArchiveOperation(FooterOperation operation, Action cancel)
    {
        operation.QueuedForArchive = false;
        operation.Cancel = cancel;
        operation.Stage = "Preparing and verifying the archive…";
        operation.IsPaused = ShouldPauseArchivesForGameplay;
        if (!operation.IsPaused) operation.Elapsed.Restart();
        RefreshFooterFlyout(OpenOperations);
    }

    private void CancelQueuedArchive(Game game)
    {
        var index = _archiveQueue.FindIndex(item => item.Game.Id == game.Id);
        if (index == -1) return;
        var item = _archiveQueue[index];
        _archiveQueue.RemoveAt(index);
        item.Operation.QueuedForArchive = false;
        ArchiveActivityChanged?.Invoke();
        FinishFooterOperation(item.Operation, "Queued operation canceled.");
        item.Completion.TrySetResult();
        UpdateArchiveQueuePositions();
        RefreshFooterFlyout(OpenOperations);
        PumpArchiveQueue();
    }

    private void ClearArchiveQueue()
    {
        foreach (var item in _archiveQueue) item.Completion.TrySetResult();
        _archiveQueue.Clear();
    }

    private void UpdateArchiveQueuePositions()
    {
        for (var index = 0; index < _archiveQueue.Count; index++)
        {
            var operation = _archiveQueue[index].Operation;
            operation.Stage = $"Queued · {index + 1} of {_archiveQueue.Count}";
            UpdateOperationRow(operation);
        }
    }

    private bool MoveQueuedArchive(FooterOperation operation, int targetIndex)
    {
        var oldIndex = _archiveQueue.FindIndex(item => item.Operation == operation);
        if (oldIndex < 0 || targetIndex < 0 || targetIndex >= _archiveQueue.Count || targetIndex == oldIndex) return false;
        var item = _archiveQueue[oldIndex];
        _archiveQueue.RemoveAt(oldIndex);
        _archiveQueue.Insert(targetIndex, item);
        UpdateArchiveQueuePositions();
        RefreshFooterFlyout(OpenOperations);
        PumpArchiveQueue();
        return true;
    }
}
