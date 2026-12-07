namespace LGLauncher;

internal sealed partial class Launcher
{
    private sealed record QueuedArchive(Game Game, string Executable, GameArchiveRecord Archive, bool RemoveMods,
        Guid? ModInstallationId, ArchiveEffort Effort, int MemoryMiB, FooterOperation Operation)
    {
        internal TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly List<QueuedArchive> _archiveQueue = [];
    private bool _pumpingArchiveQueue;

    private bool IsGameArchiveQueued(Game game) => _archiveQueue.Any(item => item.Game.Id == game.Id);

    private bool CanRequestGameArchive(Game game) => game.Archive != null ? ArchiveAvailable(game) :
        !_closed && !_allowClose && !_updateHandoff && !_archiveRecoveryPending &&
        !ArchiveOwnsGame(game) && !IsGameArchiveQueued(game) && !_playing.Contains(game.Id) &&
        game.SetupTransferId == null && File.Exists(game.Path);

    private Task EnqueueGameArchive(Game game, GameArchiveRecord archive, bool removeMods,
        ModArchiveInstallation? installation, ArchiveEffort effort, int memoryMiB)
    {
        if (!CanRequestGameArchive(game) || game.Archive != null || !_library.Games.Contains(game))
            throw new IOException("The game is unavailable or already has an archive request.");

        var operation = BeginFooterOperation("Archiving game", game.Title, "Queued", () => CancelQueuedArchive(game),
            openFlyout: false, queuedForArchive: true);
        var request = new QueuedArchive(game, game.Path, archive, removeMods, installation?.Id, effort, memoryMiB, operation);
        _archiveQueue.Add(request);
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
                    if (!_library.Games.Contains(item.Game) || item.Game.Archive != null || !ArchiveAvailable(item.Game) ||
                        !String.Equals(item.Game.Path, item.Executable, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The game changed or is unavailable. Queue it again after checking its installation.");

                    ValidateArchiveSource(item.Game, item.Archive.InstallRoot);
                    ValidateArchiveDestination(item.Archive.InstallRoot, Path.GetDirectoryName(item.Archive.File)!);
                    if (Path.Exists(item.Archive.File))
                        throw new IOException("The archive destination is already in use. Queue the game again to choose another location.");
                    var installation = _modTransactions.FindArchiveInstallation(item.Archive.InstallRoot);
                    if (installation?.Id != item.ModInstallationId)
                        throw new IOException("The game's managed mods changed. Queue it again to review the archive options.");
                    _ = GameArchiveCompression.WorkerCount(item.Archive.Algorithm ?? DefaultArchiveAlgorithm, item.Effort, item.MemoryMiB);

                    await RunGameArchive(item.Game, item.Archive, restoring: false, item.RemoveMods, installation,
                        item.Effort, item.MemoryMiB, item.Operation);
                }
                catch (Exception error) when (IsArchiveError(error))
                {
                    if (!item.Operation.Finished) FinishFooterOperation(item.Operation, error.Message);
                }
                finally
                {
                    item.Operation.QueuedForArchive = false;
                    if (!item.Operation.Finished) FinishFooterOperation(item.Operation, "The game archive could not start.");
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

    private void BeginQueuedArchiveOperation(FooterOperation operation, Action cancel)
    {
        operation.QueuedForArchive = false;
        operation.Cancel = cancel;
        operation.Stage = "Preparing and verifying the archive…";
        operation.PausedForGameplay = ShouldPauseArchivesForGameplay;
        if (!operation.PausedForGameplay) operation.Elapsed.Restart();
        RefreshFooterFlyout(OpenOperations);
    }

    private void CancelQueuedArchive(Game game)
    {
        var index = _archiveQueue.FindIndex(item => item.Game.Id == game.Id);
        if (index == -1) return;
        var item = _archiveQueue[index];
        _archiveQueue.RemoveAt(index);
        item.Operation.QueuedForArchive = false;
        FinishFooterOperation(item.Operation, "Queued archive canceled.");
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
