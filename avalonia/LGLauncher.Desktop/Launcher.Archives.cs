using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private bool _archiveOperation;
    private string? _activeArchiveGameId;
    private volatile GameArchiveRecord? _activeArchivePaths;
    private bool _archiveRecoveryPending;
    private string ArchiveProfile => Path.GetDirectoryName(_store.ArtworkDirectory)!;
    private ArchiveAlgorithm EffectiveArchiveAlgorithm => _library.Preferences.ArchiveAlgorithm == ArchiveAlgorithm.ZStandard
        ? ArchiveAlgorithm.ZStandard : ArchiveAlgorithm.Lzma2;
    private ArchiveEffort EffectiveArchiveEffort => _library.Preferences.ArchiveEffort switch
    {
        ArchiveEffort.Fast => ArchiveEffort.Fast,
        ArchiveEffort.Maximum => ArchiveEffort.Maximum,
        _ => ArchiveEffort.Balanced
    };

    private static string ArchiveAlgorithmLabel(ArchiveAlgorithm algorithm) =>
        algorithm == ArchiveAlgorithm.Lzma2 ? "LZMA2" : "Zstandard";

    private Control BuildArchiveSettings()
    {
        var prefs = _library.Preferences;
        var directory = ActionButton("Choose folder", () => _ = ChangeDirectory());
        if (prefs.ArchiveDirectory is { } configured)
        {
            var path = Label(configured);
            path.TextWrapping = TextWrapping.NoWrap;
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            directory.Content = path;
            directory.HorizontalContentAlignment = HorizontalAlignment.Left;
            ToolTip.SetTip(directory, configured);
            AutomationProperties.SetName(directory, "Change archive directory");
        }
        var directoryRow = PreferenceRow("Archive directory", directory,
            "Choose where compressed games are stored.");
        var algorithm = BuildChoicePicker("Algorithm", Enum.GetValues<ArchiveAlgorithm>(), EffectiveArchiveAlgorithm,
            ArchiveAlgorithmLabel, selected => SavePreference(prefs.ArchiveAlgorithm, selected, value => prefs.ArchiveAlgorithm = value, null));
        var effort = BuildChoicePicker("Effort", Enum.GetValues<ArchiveEffort>(), EffectiveArchiveEffort,
            value => value.ToString(), selected => SavePreference(prefs.ArchiveEffort, selected, value => prefs.ArchiveEffort = value, null));
        return Section("Game archives", new StackPanel
        {
            Spacing = 10,
            Children =
            {
                directoryRow,
                PreferenceRow("Algorithm", algorithm, "LZMA2 prioritizes smaller archives. Zstandard restores faster."),
                PreferenceRow("Effort", effort, "Higher effort uses more processing time and memory.")
            }
        });

        async Task ChangeDirectory()
        {
            if (await PickLocalPath("Choose the game archive directory", prefs.ArchiveDirectory) is not { } selected) return;
            try
            {
                GameArchiveFiles.CheckAncestors(selected);
                if (GameArchiveFiles.Overlaps(ArchiveProfile, selected))
                    throw new IOException("Choose an archive directory outside the launcher profile.");
                if (SavePreference(prefs.ArchiveDirectory, selected, value => prefs.ArchiveDirectory = value, null)) Render();
            }
            catch (IOException error) { await Notice("Archive directory unavailable", error.Message); }
        }
    }

    private bool ArchiveAvailable(Game game) =>
        !_closed && !_allowClose && !_archiveOperation && !_archiveRecoveryPending && !_modFileOperation && !_updateHandoff &&
        _webFileOperationsActive == 0 && _webTransferActions.Count == 0 &&
        !_playing.Contains(game.Id) && game.SetupTransferId == null &&
        (game.Archive != null || _library.Preferences.ArchiveDirectory != null && File.Exists(game.Path));

    private bool ArchiveOwnsGame(Game game) => _archiveOperation && (_activeArchiveGameId == null || _activeArchiveGameId == game.Id);

    private bool ArchiveProtectsPath(string path)
    {
        var active = _activeArchivePaths;
        return active != null && (GameArchiveFiles.Overlaps(path, active.InstallRoot) || GameArchiveFiles.Overlaps(path, active.File) ||
            Path.GetFileName(path).StartsWith(".loosey-archive-", StringComparison.OrdinalIgnoreCase));
    }

    private async Task ManageGameArchive(Game game)
    {
        if (!ArchiveAvailable(game)) return;
        try
        {
            if (game.Archive is { } archive)
            {
                if (await Confirm("Unarchive game", $"Restore “{game.Title}” to {archive.InstallRoot}?", "Unarchive"))
                    await StartGameArchive(game, archive, restoring: true, removeMods: false, installation: null);
                return;
            }

            var archiveDirectory = _library.Preferences.ArchiveDirectory!;
            var mods = _modTransactions.FindForGame(game.Path);
            var start = mods.Count == 1 ? mods[0].Target.Root : Path.GetDirectoryName(game.Path);
            if (await PickLocalPath("Choose the folder that contains " + game.Title, start) is not { } root) return;
            ValidateArchiveRoot(game, root, archiveDirectory);
            var installation = _modTransactions.FindArchiveInstallation(root);
            var dialog = new ModalDialog("Archive game", 490);
            dialog.Body.Children.Add(Label($"Compress “{game.Title}” with {ArchiveAlgorithmLabel(EffectiveArchiveAlgorithm)} at {EffectiveArchiveEffort.ToString().ToLowerInvariant()} effort."));
            dialog.Body.Children.Add(Label($"Game folder: {root}", muted: true));
            dialog.Body.Children.Add(Label($"Archive directory: {archiveDirectory}", muted: true));
            var removeMods = new CheckBox { Content = "Remove launcher-managed mods before archiving" };
            if (installation != null) dialog.Body.Children.Add(removeMods);
            DialogActions(dialog, "Archive", () => dialog.Close(true), defaultAction: false);
            if (!await ShowModal(dialog)) return;

            var name = SafeArchiveName(game.Title);
            var extension = EffectiveArchiveAlgorithm == ArchiveAlgorithm.Lzma2 ? ".tar.xz" : ".tar.zst";
            var record = new GameArchiveRecord
            {
                File = Path.Combine(archiveDirectory, $"{name}-{Guid.NewGuid():N}{extension}"),
                InstallRoot = root,
                ModInstallationId = removeMods.IsChecked == true ? null : installation?.Id
            };
            await StartGameArchive(game, record, restoring: false, removeMods.IsChecked == true, installation);
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            await Notice(game.Archive == null ? "Could not archive game" : "Could not unarchive game", error.Message);
        }
    }

    private static string SafeArchiveName(string? title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((title ?? "").Take(64).Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim(' ', '.');
        return name.Length == 0 ? "game" : name;
    }

    private void ValidateArchiveRoot(Game game, string root, string archiveDirectory)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) || !File.Exists(game.Path) ||
            Path.GetDirectoryName(root) == null || !GameArchiveFiles.Contains(root, game.Path))
            throw new IOException("Choose the dedicated game folder containing the executable.");
        if (GameArchiveFiles.Overlaps(root, ArchiveProfile) || GameArchiveFiles.Overlaps(root, archiveDirectory) ||
            _library.Folder is { } libraryFolder && GameArchiveFiles.Contains(root, libraryFolder) ||
            _library.Games.Any(other => other != game && Path.IsPathFullyQualified(other.Path ?? "") &&
                GameArchiveFiles.Contains(root, other.Path)))
            throw new IOException("The chosen folder overlaps the library, archive directory or another game.");
        GameArchiveFiles.CheckAncestors(root);
        GameArchiveFiles.CheckAncestors(archiveDirectory);
        if (IsWebDownloadIncomplete(game.Path) || _webTransfers?.IsTorrentPayloadActive(root) == true)
            throw new IOException("Stop the active download or seed before archiving this game.");
    }

    private async Task RunGameArchive(Game game, GameArchiveRecord archive, bool restoring, bool removeMods,
        ModArchiveInstallation? installation)
    {
        if (!ArchiveAvailable(game)) return;
        _archiveOperation = true;
        _activeArchiveGameId = game.Id;
        _activeArchivePaths = archive;
        if (_game == game)
        {
            EditGameButton.IsEnabled = false;
            UpdateGamePlayAction(game, _playing.Contains(game.Id));
        }
        using var cancellation = new CancellationTokenSource();
        var operation = BeginFooterOperation(restoring ? "Unarchiving game" : "Archiving game", game.Title,
            restoring ? "Verifying and restoring files…" : "Preparing and verifying the archive…", cancellation.Cancel);
        var codecProgress = new Progress<int>(value =>
        {
            if (operation.Finished || operation.Progress == value || !operation.CanCancel) return;
            operation.Progress = value;
            UpdateOperationRow(operation);
        });
        var algorithm = EffectiveArchiveAlgorithm;
        var effort = EffectiveArchiveEffort;
        var token = cancellation.Token;
        try
        {
            await _modTransactions.WithArchiveLockAsync(async () =>
            {
                await ExecuteArchive(game, archive, restoring, removeMods, installation, algorithm, effort, codecProgress, token,
                    saving =>
                    {
                        operation.CanCancel = !saving;
                        operation.Progress = null;
                        operation.Stage = saving ? "Saving the library…" : "Checking the staged files…";
                        UpdateOperationRow(operation);
                    });
                return true;
            }, token);
            var status = restoring ? "Game restored." : "Game archived.";
            FinishFooterOperation(operation, status, succeeded: true);
            Status(status);
            StorageChanged?.Invoke();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            var status = restoring ? "Game restoration canceled." : "Game archiving canceled.";
            FinishFooterOperation(operation, status);
            Status(status);
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            FinishFooterOperation(operation, error.Message);
            Status(restoring ? "Game restoration failed." : "Game archiving failed.");
            throw;
        }
        finally
        {
            _archiveOperation = false;
            _activeArchiveGameId = null;
            _activeArchivePaths = null;
            RefreshManagedGameStatus();
            if (!_closed && (_page is Page.Home or Page.Collections || _page == Page.Game && _game == game))
            {
                var position = ContentScroll.Offset;
                Render();
                ContentScroll.Offset = position;
            }
        }
    }

    private async Task StartGameArchive(Game game, GameArchiveRecord archive, bool restoring, bool removeMods,
        ModArchiveInstallation? installation)
    {
        try { await RunGameArchive(game, archive, restoring, removeMods, installation); }
        catch (Exception error) when (IsArchiveError(error)) { /* The operation shows its failure in the footer. */ }
    }

    private async Task ExecuteArchive(Game game, GameArchiveRecord archive, bool restoring, bool removeMods,
        ModArchiveInstallation? installation, ArchiveAlgorithm algorithm, ArchiveEffort effort, IProgress<int> progress,
        CancellationToken token, Action<bool> committing)
    {
        var profile = ArchiveProfile;
        var original = game.Archive;
        var originalPath = game.Path;
        var executable = Path.GetRelativePath(archive.InstallRoot, originalPath);
        if (Path.IsPathRooted(executable) || executable == "." || !GameArchiveFiles.Contains(archive.InstallRoot, game.Path))
            throw new IOException("The game executable is outside the selected folder.");
        var operation = new GameArchiveJournal(Guid.NewGuid(), game.Id, archive, restoring, installation?.Id ?? archive.ModInstallationId);
        var transaction = GameArchiveTransaction.Begin(profile, operation, _modTransactions.GetArchiveInstallationPath);
        var committed = false;
        var backupUpdated = false;
        try
        {
            var verified = await Task.Run(async () =>
            {
                GameArchiveIdentity identity;
                string? originalGame = null;
                string? originalMods = null;
                if (restoring)
                {
                    identity = GameArchiveIdentity.Read(archive.File);
                    if (Directory.Exists(archive.InstallRoot) || File.Exists(archive.InstallRoot))
                        throw new IOException("The original game folder is already in use.");
                    Directory.CreateDirectory(Path.GetDirectoryName(archive.InstallRoot)!);
                    if (transaction.ModsStage is { } modsStage) Directory.CreateDirectory(Path.GetDirectoryName(modsStage)!);
                    await GameArchive.ExtractAsync(archive.File, transaction.GameStage, transaction.ModsStage, progress, token);
                    if (!File.Exists(Path.Combine(transaction.GameStage, executable)))
                        throw new InvalidDataException("The archived game executable is missing.");
                    if (archive.ModInstallationId is { } id)
                        _modTransactions.ValidateArchiveInstallation(id, transaction.StagedInstallation!, archive.InstallRoot,
                            transaction.GameStage, token);
                }
                else
                {
                    if (_modTransactions.FindArchiveInstallation(archive.InstallRoot)?.Id != installation?.Id)
                        throw new IOException("The game’s managed mods changed. Review the archive options again.");
                    await GameArchive.ValidateSourceAsync(archive.InstallRoot, token);
                    var source = archive.InstallRoot;
                    if (installation != null) await GameArchive.ValidateSourceAsync(installation.LiveFolder, token);
                    originalMods = installation == null ? null : await GameArchiveFiles.SnapshotAsync(installation.LiveFolder, token);
                    if (removeMods)
                    {
                        originalGame = await GameArchiveFiles.SnapshotAsync(source, token);
                        GameArchiveFiles.CopyDirectory(source, transaction.GameStage, token);
                        source = transaction.GameStage;
                    }
                    if (installation != null)
                        _modTransactions.StageArchiveInstallation(installation, archive.InstallRoot, removeMods ? source : null,
                            transaction.StagedInstallation!, token);
                    var modData = installation != null && !removeMods ? transaction.ModsStage : null;
                    await GameArchive.CreateAsync(source, executable, transaction.ArchiveStage, algorithm, effort, modData, progress, token);
                    identity = GameArchiveIdentity.Read(transaction.ArchiveStage);
                }
                token.ThrowIfCancellationRequested();
                return (Identity: identity, OriginalGame: originalGame, OriginalMods: originalMods);
            }, token);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!_library.Games.Contains(game) || _playing.Contains(game.Id) || game.Archive != original ||
                    !game.Path.Equals(originalPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The game changed during the operation.");
                if (!restoring) ValidateArchiveRoot(game, archive.InstallRoot, Path.GetDirectoryName(archive.File)!);
                committing(false);
            });
            await Task.Run(async () =>
            {
                token.ThrowIfCancellationRequested();
                transaction.Publish(verified.Identity);
                if (restoring) return;

                if (verified.OriginalGame == null)
                {
                    await GameArchive.VerifySourceAsync(archive.File, transaction.GameBackup,
                        archive.ModInstallationId == null ? null : transaction.ModsStage, token);
                }
                else
                {
                    await GameArchive.ValidateSourceAsync(transaction.GameBackup, token);
                    if (await GameArchiveFiles.SnapshotAsync(transaction.GameBackup, token) != verified.OriginalGame)
                        throw new IOException("The game changed while creating the archive.");
                }
                if (transaction.ModsBackup is { } modBackup)
                {
                    await GameArchive.ValidateSourceAsync(modBackup, token);
                    if (await GameArchiveFiles.SnapshotAsync(modBackup, token) != verified.OriginalMods)
                        throw new IOException("The managed mods changed while creating the archive.");
                }
            }, CancellationToken.None);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                committing(true);
                game.Archive = restoring ? null : archive;
                if (Save())
                {
                    committed = true;
                    // Both profile copies must refer to the surviving files before retiring either side.
                    if (!Save()) throw new IOException("The game was saved, but the recovery copy has not been updated. Reopen the launcher to finish.");
                    backupUpdated = true;
                    return;
                }
                game.Archive = original;
                throw new IOException("The library could not be saved.");
            });
        }
        finally
        {
            if (committed && !backupUpdated)
            {
                _archiveRecoveryPending = true;
            }
            else
            {
                try { await Task.Run(() => transaction.Reconcile(committed), CancellationToken.None); }
                catch (Exception error) when (IsArchiveError(error))
                {
                    _archiveRecoveryPending = true;
                    throw new IOException("Archive recovery is pending. Close and reopen the launcher after checking that both drives are available.", error);
                }
            }
        }
    }

    private async Task RecoverGameArchive()
    {
        if (!_archiveRecoveryPending) return;
        _archiveOperation = true;
        try
        {
            var transaction = await Task.Run(() => GameArchiveTransaction.Read(ArchiveProfile, _modTransactions.GetArchiveInstallationPath));
            if (transaction != null)
            {
                var record = transaction.Journal;
                _activeArchivePaths = record.Archive;
                var game = _library.Games.FirstOrDefault(entry => entry.Id == record.GameId);
                if (game == null) throw new IOException("The game for the pending archive operation is missing from the library.");
                var committed = record.Restoring ? game.Archive == null : game.Archive == record.Archive;
                if (committed && !Save()) throw new IOException("The recovery copy could not be updated.");
                await Task.Run(() => transaction.Reconcile(committed));
            }
            _archiveRecoveryPending = false;
            RefreshManagedGameStatus();
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            _archiveRecoveryPending = true;
            Status("Could not recover the pending game archive. " + error.Message);
        }
        finally
        {
            _archiveOperation = false;
            _activeArchivePaths = null;
            if (!_closed) Render();
        }
    }

    private static bool IsArchiveError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or NotSupportedException;
}
