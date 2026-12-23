namespace LGLauncher;

internal sealed partial class Launcher
{
    private bool _movingInstallation;

    private bool SaveMovedGame(Game game, string source, string target, string destination)
    {
        var prefix = Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar;
        string Relocate(string path) => path?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true
            ? Path.Combine(target, path[prefix.Length..]) : path;

        var ignored = _library.IgnoredPaths;
        var pending = _discoveries.Select(item =>
        {
            var path = Relocate(item.Path);
            return path == item.Path ? item : item.WithPath(path);
        }).ToList();
        var relocated = ignored.Select(Relocate).ToList();
        game.Path = destination;
        _library.IgnoredPaths = relocated;
        if (!Save())
        {
            _library.IgnoredPaths = ignored;
            return false;
        }
        _discoveries = pending;
        return true;
    }

    private string GameMoveRoot(Game game)
    {
        var library = _library.GameFolders.Where(folder => GameArchiveFiles.Contains(folder, game.Path))
            .MaxBy(folder => folder.Length);
        if (library == null) throw new IOException("Register the game's library in Storage before moving it.");
        var relative = Path.GetRelativePath(library, game.Path);
        var separator = relative.IndexOf(Path.DirectorySeparatorChar);
        if (separator <= 0)
            throw new IOException("Moving a game requires its own folder inside the library.");
        var root = Path.Combine(library, relative[..separator]);
        ValidateArchiveSource(game, root);
        return root;
    }

    private async Task ManageInstalledMove(Game game)
    {
        if (!CanMove()) return;
        try
        {
            var executable = game.Path;
            var source = GameMoveRoot(game);
            var choice = await ChooseMoveLibrary(game, source, archive: false);
            if (choice == null || !CanMove() || game.Path != executable || GameMoveRoot(game) != source) return;
            await EnqueueInstalledMove(game, source, choice);
        }
        catch (Exception error) when (IsArchiveError(error) || ModTransactions.ModFailure(error))
        {
            await Notice("Could not move game", error.Message);
        }

        bool CanMove() => game.Archive == null && game.WindowsAppId == null && CanQueueStorageJob(game) && _library.Games.Contains(game);
    }

    private Task EnqueueInstalledMove(Game game, string source, MoveDestination choice) =>
        EnqueueStorageJob(game, "Moving game", operation =>
        {
            if (game.Archive != null || game.WindowsAppId != null || GameMoveRoot(game) != source)
                throw new IOException("The game installation changed before the move.");
            var folder = choice.Folder;
            var target = Path.Combine(folder, Path.GetFileName(source));
            if (!_library.GameFolders.Any(path => SameDirectory(path, folder)) || !Directory.Exists(folder) ||
                GameArchiveFiles.Overlaps(source, target) || GameArchiveFiles.Overlaps(target, ArchiveProfile) ||
                _library.Libraries.Any(entry => GameArchiveFiles.Contains(target, entry.Path)))
                throw new IOException("Choose another available game library outside the game folder.");
            GameArchiveFiles.CheckAncestors(folder);
            if (Path.Exists(target)) throw new IOException("The destination already contains a file or folder with that name.");
            return MoveInstalledGame(game, source, target, !ProfileStorage.SameVolume(source, folder), choice.UseCurrentOwner, operation);
        });

    private async Task MoveInstalledGame(Game game, string source, string target, bool copy, bool useCurrentOwner,
        FooterOperation? queuedOperation = null)
    {
        var executable = game.Path;
        var destination = Path.Combine(target, Path.GetRelativePath(source, executable));
        _movingInstallation = true;
        _scan?.Cancel();
        _archiveOperation = true;
        _activeArchiveGameId = game.Id;
        _activeArchivePaths = new GameArchiveRecord { InstallRoot = source, File = target };
        ArchiveActivityChanged?.Invoke();
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        const string stageLabel = "Moving the installation…";
        var operation = queuedOperation ?? BeginFooterOperation("Moving game", game.Title, stageLabel, cancellation.Cancel);
        if (queuedOperation != null) BeginQueuedMove(operation, cancellation.Cancel, stageLabel);
        try
        {
            long size = 0;
            Action<int> Pass(string stage, int index) => MovePass(operation, stage, size, index, 5, token);
            string? digest = null;
            var published = false;
            try
            {
                await _modTransactions.MoveGameAsync(source, target, Publish,
                    () => SaveMovedGame(game, source, target, destination), token);
            }
            catch
            {
                game.Path = executable;
                if (published && !copy) Directory.Move(target, source);
                throw;
            }
            if (!Save()) throw new IOException("The game moved, but the recovery profile could not be updated.");
            if (copy)
            {
                await Task.Run(async () =>
                {
                    if (await GameArchiveFiles.SnapshotAsync(target, CancellationToken.None,
                        reportBytes: Pass("Checking destination", 3)) != digest)
                        throw new IOException("The destination changed. Both copies have been kept.");

                    // Verify the retired folder so new files written at the original path cannot be deleted.
                    var retired = Path.Combine(Path.GetDirectoryName(source)!, $".loosey-archive-{Guid.NewGuid():N}");
                    GameArchiveFiles.CheckAncestors(source);
                    Directory.Move(source, retired);
                    try
                    {
                        if (await GameArchiveFiles.SnapshotAsync(retired, CancellationToken.None,
                            allowGameOwnerReplacement: useCurrentOwner, reportBytes: Pass("Checking original before removal", 4)) != digest)
                            throw new IOException("The source changed. Both copies have been kept.");
                    }
                    catch
                    {
                        if (Path.Exists(source))
                            throw new IOException($"The original game folder was retained at {retired}.");
                        Directory.Move(retired, source);
                        throw;
                    }
                    GameArchiveFiles.DeleteDirectory(retired);
                });
            }
            FinishFooterOperation(operation, "Game moved.", succeeded: true);

            async Task Publish()
            {
                token.ThrowIfCancellationRequested();
                if (game.Path != executable || !_library.Games.Contains(game) || GameMoveRoot(game) != source)
                    throw new IOException("The installation changed during the move.");
                if (!copy)
                {
                    try { Directory.Move(source, target); }
                    catch (IOException error) when ((error.HResult & 0xffff) == 17 && OperatingSystem.IsWindows())
                    {
                        // A mounted volume can share the source drive letter.
                        copy = true;
                    }
                }
                if (copy)
                {
                    operation.Stage = "Measuring the installation…";
                    UpdateOperationRow(operation);
                    var stage = Path.Combine(Path.GetDirectoryName(target)!, $".loosey-archive-{Guid.NewGuid():N}");
                    try
                    {
                        digest = await Task.Run(async () =>
                        {
                            size = InstallationBytes(source, token);
                            RequireMoveSpace(ProfileStorage.AvailableBytes(Path.GetDirectoryName(target)!), size);
                            GameArchiveFiles.CopyDirectory(source, stage, token, allowGameOwnerReplacement: useCurrentOwner,
                                reportBytes: Pass("Copying game", 0));
                            var fingerprint = await GameArchiveFiles.SnapshotAsync(stage, token, reportBytes: Pass("Verifying copy", 1));
                            if (fingerprint != await GameArchiveFiles.SnapshotAsync(source, token,
                                allowGameOwnerReplacement: useCurrentOwner, reportBytes: Pass("Verifying source", 2)))
                                throw new IOException("The game changed or its copy could not be verified.");
                            return fingerprint;
                        }, token);
                        token.ThrowIfCancellationRequested();
                        if (game.Path != executable || !_library.Games.Contains(game) || GameMoveRoot(game) != source)
                            throw new IOException("The installation changed during the move.");
                        GameArchiveFiles.CheckAncestors(Path.GetDirectoryName(target)!);
                        Directory.Move(stage, target);
                    }
                    finally
                    {
                        if (Directory.Exists(stage)) await Task.Run(() => GameArchiveFiles.DeleteDirectory(stage));
                    }
                }

                operation.CanCancel = false;
                published = true;
                operation.Progress = copy ? 99 * 3.0 / 5 : 99;
                operation.Stage = "Saving the game location…";
                UpdateOperationRow(operation);
            }
        }
        catch (GameOwnerException error)
        {
            var message = $"The game cannot keep the Windows owner at {error.SourcePath}. Reopen Move game and enable '{MoveOwnerLabel}'.";
            FinishFooterOperation(operation, message);
            throw new IOException(message, error);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            FinishFooterOperation(operation, "Game move cancelled.");
        }
        catch (Exception error) when (IsArchiveError(error) || ModTransactions.ModFailure(error))
        {
            FinishFooterOperation(operation, error.Message);
            throw;
        }
        finally
        {
            _movingInstallation = false;
            _archiveOperation = false;
            _activeArchiveGameId = null;
            _activeArchivePaths = null;
            ArchiveActivityChanged?.Invoke();
            RefreshManagedGameStatus();
            StorageChanged?.Invoke();
            InvalidateEntry(game);
            Scan();
            Render();
            PumpArchiveQueue();
        }
    }
}
