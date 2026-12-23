using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const string ArchiveOwnerLabel = "Use my Windows account as owner on restore";
    private bool _archiveOperation;
    private string? _activeArchiveGameId;
    private volatile GameArchiveRecord? _activeArchivePaths;
    private string? _activeArchiveMoveSource;
    private bool _archiveRecoveryPending;
    private ArchivePause? _archiveGameplayPause;
    private event Action? ArchiveActivityChanged;
    private string ArchiveProfile => Path.GetDirectoryName(_store.ArtworkDirectory)!;
    private ArchiveAlgorithm DefaultArchiveAlgorithm => _library.Preferences.ArchiveAlgorithm == ArchiveAlgorithm.ZStandard
        ? ArchiveAlgorithm.ZStandard : ArchiveAlgorithm.Lzma2;
    private ArchiveEffort DefaultArchiveEffort => _library.Preferences.ArchiveEffort switch
    {
        ArchiveEffort.Fast => ArchiveEffort.Fast,
        ArchiveEffort.Maximum => ArchiveEffort.Maximum,
        _ => ArchiveEffort.Balanced
    };

    private static string ArchiveAlgorithmLabel(ArchiveAlgorithm algorithm) =>
        algorithm == ArchiveAlgorithm.Lzma2 ? "LZMA2" : "Zstandard";

    private int DefaultArchiveMemoryMiB => GameArchiveCompression.NormalizeBudget(_library.Preferences.ArchiveMemoryMiB);

    private static string ArchiveMemoryLabel(int memoryMiB) => memoryMiB switch
    {
        GameArchiveCompression.SystemMemoryBudget => "Use system memory",
        _ when GameArchiveCompression.MemoryBudgetsMiB.Contains(memoryMiB) => $"{memoryMiB / 1024} GiB",
        _ => $"{memoryMiB} MiB"
    };

    private Button BuildArchiveMemoryPicker(string title, int current, Func<int, bool> select) =>
        BuildChoicePicker(title, GameArchiveCompression.MemoryBudgetsMiB.Append(GameArchiveCompression.SystemMemoryBudget),
            current, ArchiveMemoryLabel, select, editCustom: EditArchiveMemoryBudget);

    private void EditArchiveMemoryBudget(int current, Action<int> apply)
    {
        var dialog = new ModalDialog("Custom compression memory budget", 390);
        var field = ModalTextField((current > 0 ? current : GameArchiveCompression.DefaultMemoryMiB).ToString(),
            "Compression memory in MiB");
        var error = Label($"Enter a whole number of at least {GameArchiveCompression.MinimumCustomMiB} MiB.", muted: true);
        error.IsVisible = false;
        var warning = Label("This limit would leave less than 4 GiB available for Windows and other apps.");
        warning.Name = "ArchiveMemoryWarning";
        warning.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Warning"));
        Field(dialog.Body, "Memory budget (MiB)", field);
        dialog.Body.Children.Add(error);
        dialog.Body.Children.Add(warning);
        field.TextChanged += (_, _) =>
        {
            error.IsVisible = false;
            UpdateWarning();
        };
        DialogActions(dialog, "Apply", () =>
        {
            if (!TryRead(out var memoryMiB))
            {
                error.IsVisible = true;
                field.Focus();
                return;
            }
            dialog.Close(true);
            apply(memoryMiB);
        });
        UpdateWarning();
        dialog.InitialFocus = field;
        field.SelectAll();
        _ = ShowModal(dialog);

        bool TryRead(out int memoryMiB) =>
            Int32.TryParse(field.Text, out memoryMiB) && memoryMiB >= GameArchiveCompression.MinimumCustomMiB;

        void UpdateWarning() => warning.IsVisible = TryRead(out var memoryMiB) &&
            GameArchiveCompression.LeavesLessThanReserve(memoryMiB, GameArchiveCompression.AvailableMemoryMiB());
    }

    private Control BuildArchiveSettings()
    {
        var prefs = _library.Preferences;
        var directory = ActionButton("Choose folder", null);
        directory.Click += (_, _) => _ = ChangeDirectory();
        void RefreshDirectory() => SetArchiveFolderLabel(directory, prefs.ArchiveDirectory, "Choose default archive folder");
        RefreshDirectory();
        directory.AttachedToVisualTree += (_, _) => StorageChanged += RefreshDirectory;
        directory.DetachedFromVisualTree += (_, _) => StorageChanged -= RefreshDirectory;
        var algorithm = BuildChoicePicker("Default algorithm", Enum.GetValues<ArchiveAlgorithm>(), DefaultArchiveAlgorithm,
            ArchiveAlgorithmLabel, selected => SavePreference(prefs.ArchiveAlgorithm, selected, value => prefs.ArchiveAlgorithm = value, null));
        var effort = BuildChoicePicker("Default effort", Enum.GetValues<ArchiveEffort>(), DefaultArchiveEffort,
            value => value.ToString(), selected => SavePreference(prefs.ArchiveEffort, selected, value => prefs.ArchiveEffort = value, null));
        var memory = BuildArchiveMemoryPicker("Default compression memory budget", DefaultArchiveMemoryMiB,
            selected => SavePreference(prefs.ArchiveMemoryMiB, selected, value => prefs.ArchiveMemoryMiB = value, null));
        var owner = PreferenceToggle(ArchiveOwnerLabel,
            "Set the default for new archives and game copies between drives. You can change it for each job.",
            prefs.ArchiveUseCurrentOwner, value => prefs.ArchiveUseCurrentOwner = value);
        owner.IsVisible = OperatingSystem.IsWindows();
        return Section("Game archives", new StackPanel
        {
            Spacing = 10,
            Children =
            {
                PreferenceToggle("Archive in place by default", "Store the archive beside the game folder.",
                    prefs.ArchiveInPlace, value => prefs.ArchiveInPlace = value),
                PreferenceRow("Default archive folder", directory, "Used when archiving in place is off."),
                PreferenceRow("Default algorithm", algorithm, "LZMA2 prioritizes smaller archives. Zstandard restores faster."),
                PreferenceRow("Default effort", effort, "Higher effort uses more processing time and memory."),
                PreferenceRow("Compression memory budget", memory, "System memory mode leaves 4 GiB available. You can override the default for each game."),
                owner,
                PreferenceToggle("Pause archives during gameplay", "Resume archiving and restoring after the last game closes.",
                    prefs.PauseArchivesDuringGameplay, value => prefs.PauseArchivesDuringGameplay = value, ApplyGameplayArchivePreference)
            }
        });

        async Task ChangeDirectory()
        {
            if (await PickLocalPath("Choose the game archive directory", prefs.ArchiveDirectory) is not { } selected) return;
            var existing = _library.Libraries.FirstOrDefault(item => item.IsArchive &&
                GameArchiveFiles.Contains(item.Path, selected) && GameArchiveFiles.Contains(selected, item.Path));
            if (TrySaveLibrary(existing, existing ?? new(selected, IsArchive: true), true) is { } error)
                await Notice("Archive directory unavailable", error);
        }
    }

    private Control BuildArchivedGamesSection()
    {
        var games = new ContentControl { Content = BuildArchivedGames() };
        games.AttachedToVisualTree += (_, _) => ArchiveActivityChanged += Refresh;
        games.DetachedFromVisualTree += (_, _) => ArchiveActivityChanged -= Refresh;
        return Section("Archived games", games);

        void Refresh()
        {
            if (!_archiveOperation) games.Content = BuildArchivedGames();
        }
    }

    private Control BuildArchivedGames()
    {
        var list = new StackPanel { Spacing = 10 };
        var rows = new List<(Game Game, GameArchiveRecord Archive, Button Move, Button Restore, TextBlock Sizes)>();
        foreach (var game in _library.Games.Where(game => game.Archive != null)
            .OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase))
        {
            var archive = game.Archive!;
            var sizes = Label("Measuring sizes…", muted: true);
            var details = SettingsGameDetails(game, game.Title, sizes);
            var restore = ModSymbolButton($"Restore {game.Title}", "LG.Icon.Archive", () => _ = ManageGameArchive(game), "primary");
            var move = ModSymbolButton($"Move archive for {game.Title}", "LG.Icon.Move", () => _ = ManageArchiveMove(game));
            AddSettingsActionRow(list, SettingsActionRow(details, Actions(move, restore)));
            rows.Add((game, archive, move, restore, sizes));
        }

        if (rows.Count == 0)
        {
            list.Children.Add(Label("No archived games.", muted: true));
            return list;
        }

        CancellationTokenSource? measurement = null;
        list.AttachedToVisualTree += (_, _) =>
        {
            var lifetime = new CancellationTokenSource();
            measurement = lifetime;
            ArchiveActivityChanged += UpdateButtons;
            UpdateButtons();
            _ = ReadSizes(lifetime);
        };
        list.DetachedFromVisualTree += (_, _) =>
        {
            ArchiveActivityChanged -= UpdateButtons;
            measurement?.Cancel();
            measurement = null;
        };
        return list;

        void UpdateButtons()
        {
            foreach (var row in rows)
            {
                row.Move.IsEnabled = CanQueueStorageJob(row.Game);
                row.Restore.IsEnabled = ArchiveAvailable(row.Game);
            }
        }

        async Task ReadSizes(CancellationTokenSource lifetime)
        {
            var token = lifetime.Token;
            try
            {
                foreach (var row in rows)
                {
                    long? original = row.Archive.OriginalSize;
                    long? compressed = null;
                    try
                    {
                        compressed = await Task.Run(() => GameArchiveIdentity.Read(row.Archive.File).Length, token);
                        original ??= await GameArchive.ReadOriginalSizeAsync(row.Archive.File, token);
                    }
                    catch (Exception error) when (IsArchiveError(error)) { }
                    token.ThrowIfCancellationRequested();
                    row.Sizes.Text = $"Original: {FormatSize(original)} · Archive: {FormatSize(compressed)}";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (measurement == lifetime) measurement = null;
                lifetime.Dispose();
            }
        }

        static string FormatSize(long? bytes) => bytes is >= 0 ? FormatWebTransferSize(bytes.Value) : "Unavailable";
    }

    private bool ArchiveAvailable(Game game) =>
        !_closed && !_allowClose && !_archiveOperation && !_archiveRecoveryPending && !_modFileOperation && !_updateHandoff &&
        _webFileOperationsActive == 0 && _webTransferActions.Count == 0 &&
        !IsGameArchiveQueued(game) && !_playing.Contains(game.Id) && game.SetupTransferId == null &&
        (game.Archive != null || File.Exists(game.Path));

    private bool ArchiveOwnsGame(Game game) => _archiveOperation && (_activeArchiveGameId == null || _activeArchiveGameId == game.Id);

    private bool ArchiveProtectsPath(string path)
    {
        var active = _activeArchivePaths;
        return active != null && (GameArchiveFiles.Overlaps(path, active.InstallRoot) || GameArchiveFiles.Overlaps(path, active.File) ||
            _activeArchiveMoveSource is { } source && GameArchiveFiles.Overlaps(path, source) ||
            Path.GetFileName(path).StartsWith(".loosey-archive-", StringComparison.OrdinalIgnoreCase));
    }

    private static bool SameDirectory(string? first, string? second) =>
        first != null && second != null && String.Equals(Path.TrimEndingDirectorySeparator(first),
            Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private static void RequireMoveSpace(long available, long required)
    {
        if (required > available)
            throw new IOException($"Not enough space. This move needs {required / 1073741824d:N2} GiB. " +
                $"The library has {available / 1073741824d:N2} GiB available.");
    }

    private Task<bool> ConfirmArchiveSpace(long available, long uncompressed) =>
        available >= uncompressed ? Task.FromResult(true) : Confirm("Limited archive space",
            $"The game uses {uncompressed / 1073741824d:N2} GiB before compression. The destination has {available / 1073741824d:N2} GiB free. " +
            "The archive may still fit. If space runs out, the game will stay installed.", "Archive anyway");

    private static long InstallationBytes(string source, CancellationToken token)
    {
        long bytes = 0;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(source));
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Folder links are unsupported: " + folder.FullName);
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item is DirectoryInfo child) pending.Push(child);
                else if (item is FileInfo file) bytes = checked(bytes + file.Length);
            }
        }
        return bytes;
    }

    private static async Task ShowAvailableSpace(TextBlock label, string path)
    {
        label.Tag = path;
        label.Text = "…";
        try
        {
            var bytes = await Task.Run(() => ProfileStorage.AvailableBytes(path));
            if (Equals(label.Tag, path)) label.Text = $"{bytes / 1073741824d:N1} GiB free";
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            if (Equals(label.Tag, path)) label.Text = "Unavailable";
        }
    }

    private static Grid WithLibrarySpace(Control title, TextBlock space)
    {
        space.VerticalAlignment = VerticalAlignment.Center;
        space.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(space, 1);
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Children = { title, space } };
    }

    private Control LibraryDestination(bool archive, string? current, string? preferred, Action<string?> selected)
    {
        var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var name = archive ? "Archive library" : "Game library";
        Rebuild(preferred);
        return host;

        void Rebuild(string? path)
        {
            var libraries = _library.Libraries.Where(entry => entry.IsArchive == archive && !SameDirectory(entry.Path, current)).ToArray();
            var choice = libraries.FirstOrDefault(entry => SameDirectory(entry.Path, path)) ?? libraries.FirstOrDefault();
            string Title(LibraryDirectory? entry)
            {
                if (entry == null) return "Choose library";
                if (entry.Nickname == null) return entry.Path;
                return libraries.Count(other => string.Equals(entry.Nickname, other.Nickname, StringComparison.OrdinalIgnoreCase)) == 1
                    ? entry.Nickname : $"{entry.Nickname} · {entry.Path}";
            }

            var space = Label("", muted: true);
            var picker = BuildChoicePicker<LibraryDirectory?>(name, libraries, choice, Title, entry =>
            {
                if (entry != null) _ = ShowAvailableSpace(space, entry.Path);
                ToolTip.SetTip(host, entry?.Path);
                selected(entry?.Path);
                return true;
            }, addNew: () => _ = AddLibrary(), availableSpace: space);
            foreach (var item in picker.ContextMenu!.Items.OfType<MenuItem>())
            {
                if (item.Tag is not LibraryDirectory library) continue;
                ToolTip.SetTip(item, library.Path);
                item.HeaderTemplate = new FuncDataTemplate<string>((text, scope) =>
                {
                    var label = Label(text ?? "");
                    label.TextWrapping = TextWrapping.NoWrap;
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                    var free = Label("", muted: true);
                    _ = ShowAvailableSpace(free, library.Path);
                    var row = WithLibrarySpace(label, free);
                    row.Width = Math.Max(190, picker.Bounds.Width - 62);
                    return row;
                });
            }
            if (choice != null) _ = ShowAvailableSpace(space, choice.Path);
            host.Content = picker;
            ToolTip.SetTip(host, choice?.Path);
            selected(choice?.Path);
        }

        async Task AddLibrary()
        {
            var title = archive ? "Choose archive library directory" : "Choose game library directory";
            if (await PickLocalPath(title, current ?? preferred) is not { } folder) return;
            if (_library.Libraries.Any(item => item.IsArchive == archive && SameDirectory(item.Path, folder)))
            {
                await Notice("Library already configured", "Select a different folder or choose the library from the list.");
                return;
            }
            await EditLibrary(archive, initialPath: folder);
            if (_library.Libraries.Any(item => item.IsArchive == archive && SameDirectory(item.Path, folder)))
                Rebuild(folder);
        }
    }

    private const string MoveOwnerLabel = "Use my Windows account as owner for copied files";

    private sealed record MoveDestination(string Folder, bool UseCurrentOwner);

    private async Task<MoveDestination?> ChooseMoveLibrary(Game game, string source, bool archive)
    {
        var dialog = new ModalDialog(archive ? "Move archive" : "Move game", 490);
        using var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        var current = Path.GetDirectoryName(source)!;
        var location = _library.Libraries.FirstOrDefault(item => item.IsArchive == archive && SameDirectory(current, item.Path))
            ?? _library.Libraries.FirstOrDefault(item => SameDirectory(current, item.Path));
        var from = Label(location?.Nickname ?? current);
        ToolTip.SetTip(from, source);
        Field(dialog.Body, "Current library", from);
        var warning = Label("");
        warning.IsVisible = false;
        warning.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Error"));
        string? selected = null;
        var owner = DialogToggle(MoveOwnerLabel, out var ownerRow);
        owner.IsChecked = !archive && OperatingSystem.IsWindows() && _library.Preferences.ArchiveUseCurrentOwner;
        var move = DialogActions(dialog, "Move", null, defaultAction: false);
        var picker = LibraryDestination(archive, current, null, path =>
        {
            selected = path;
            move.IsEnabled = path != null;
            warning.IsVisible = false;
        });
        Click(move, () => _ = Accept());
        Field(dialog.Body, archive ? "Archive library" : "Game library", picker);
        if (!archive && OperatingSystem.IsWindows())
        {
            dialog.Body.Children.Add(ownerRow);
            dialog.Body.Children.Add(Label("Applies when copying between drives. Supported access rules are preserved. Moving on the same drive keeps the existing owner.", muted: true));
        }
        dialog.Body.Children.Add(warning);
        return await ShowModal(dialog) && selected != null ? new MoveDestination(selected, owner.IsChecked == true) : null;

        async Task Accept()
        {
            if (selected is not { } directory || !move.IsEnabled) return;
            move.IsEnabled = picker.IsEnabled = owner.IsEnabled = false;
            var replaceOwner = owner.IsChecked == true;
            var token = lifetime.Token;
            try
            {
                await Task.Run(() =>
                {
                    if (archive) RequireMoveSpace(ProfileStorage.AvailableBytes(directory), new FileInfo(source).Length);
                    else if (!ProfileStorage.SameVolume(source, directory))
                    {
                        if (!replaceOwner && !GameArchiveAccessControl.HasReproducibleOwner(source, directory: true))
                            throw new IOException($"This folder has a different Windows owner. Enable '{MoveOwnerLabel}' to move it.");
                        RequireMoveSpace(ProfileStorage.AvailableBytes(directory), InstallationBytes(source, token));
                    }
                    else _ = ProfileStorage.AvailableBytes(directory);
                }, token);
                if (!token.IsCancellationRequested) dialog.Close(true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (IsArchiveError(error))
            {
                warning.Text = error.Message;
                warning.IsVisible = true;
                move.IsEnabled = picker.IsEnabled = owner.IsEnabled = true;
            }
        }
    }

    private async Task ManageArchiveMove(Game game)
    {
        if (game.Archive is not { } original || !CanQueueStorageJob(game)) return;
        try
        {
            if (await ChooseMoveLibrary(game, original.File, archive: true) is not { Folder: var directory } ||
                !CanQueueStorageJob(game) || game.Archive != original || !_library.Games.Contains(game))
                return;
            await EnqueueArchiveMove(game, original, directory);
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            await Notice("Could not move archive", error.Message);
        }
    }

    private Task EnqueueArchiveMove(Game game, GameArchiveRecord original, string directory) =>
        EnqueueStorageJob(game, "Moving archive", operation =>
        {
            if (game.Archive != original || !_library.Libraries.Any(entry => entry.IsArchive && SameDirectory(entry.Path, directory)))
                throw new IOException("The archive or destination library changed before the move.");
            ValidateArchiveDestination(original.InstallRoot, directory);
            var path = Path.Combine(directory, Path.GetFileName(original.File));
            if (String.Equals(path, original.File, StringComparison.OrdinalIgnoreCase)) throw new IOException("Choose another archive library.");
            if (Path.Exists(path)) throw new IOException("A file with that archive name already exists in the destination.");
            return MoveGameArchive(game, original, original with { File = path }, operation);
        });

    private async Task MoveGameArchive(Game game, GameArchiveRecord original, GameArchiveRecord destination, FooterOperation operation)
    {
        _archiveOperation = true;
        _activeArchiveGameId = game.Id;
        _activeArchiveMoveSource = original.File;
        _activeArchivePaths = destination;
        ArchiveActivityChanged?.Invoke();
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        BeginQueuedMove(operation, cancellation.Cancel, "Copying the archive…");
        var pause = AttachArchivePause(operation, pauseForGameplay: false);
        GameArchiveTransaction? transaction = null;
        var committed = false;
        var backupUpdated = false;
        try
        {
            var journal = new GameArchiveJournal(Guid.NewGuid(), game.Id, destination, false, null, MoveSource: original.File);
            transaction = GameArchiveTransaction.Begin(ArchiveProfile, journal, _modTransactions.GetArchiveInstallationPath);
            var move = transaction;
            await Task.Run(async () =>
            {
                var size = new FileInfo(original.File).Length;
                RequireMoveSpace(ProfileStorage.AvailableBytes(Path.GetDirectoryName(destination.File)!), size);
                await move.CopyMoveAsync(token, pause.CheckpointAsync,
                    MovePass(operation, "Copying archive", size, 0, 2, token),
                    MovePass(operation, "Verifying archive", size, 1, 2, token));
            }, token);
            await pause.CheckpointAsync(token);
            token.ThrowIfCancellationRequested();
            if (!_library.Games.Contains(game) || game.Archive != original)
                throw new IOException("The game archive changed while it was being copied.");
            operation.CanCancel = false;
            operation.Progress = 99;
            operation.Stage = "Saving the archive location…";
            UpdateOperationRow(operation);
            await Task.Run(move.PublishMove);
            game.Archive = destination;
            if (!SaveArchiveLocation(destination))
            {
                game.Archive = original;
                throw new IOException("The library could not be saved.");
            }
            committed = true;
            if (!Save()) throw new IOException("The recovery copy could not be updated. Reopen the launcher to finish the move.");
            backupUpdated = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            FinishFooterOperation(operation, "Archive move canceled.");
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            FinishFooterOperation(operation, error.Message);
            throw;
        }
        finally
        {
            try
            {
                if (committed && !backupUpdated)
                    _archiveRecoveryPending = true;
                else if (transaction != null)
                    await Task.Run(() => transaction.Reconcile(committed));
                if (backupUpdated)
                {
                    FinishFooterOperation(operation, "Archive moved.", succeeded: true);
                    StorageChanged?.Invoke();
                }
            }
            catch (Exception error) when (IsArchiveError(error))
            {
                _archiveRecoveryPending = true;
                const string recovery = "Archive move recovery is pending. Check that both drives are available and reopen the launcher.";
                FinishFooterOperation(operation, recovery);
                throw new IOException(recovery, error);
            }
            finally
            {
                _archiveOperation = false;
                _activeArchiveGameId = null;
                _activeArchivePaths = null;
                _activeArchiveMoveSource = null;
                ArchiveActivityChanged?.Invoke();
                PumpArchiveQueue();
            }
        }
    }

    private async Task ManageGameArchive(Game game)
    {
        if (!CanRequestGameArchive(game))
        {
            Status("Wait for the game or file operation to finish.");
            return;
        }
        try
        {
            if (game.Archive is { } archive)
            {
                var message = $"Restore “{game.Title}” to {archive.InstallRoot}?";
                if (archive.UseCurrentOwner)
                    message += "\n\nWindows will assign your account as owner. The archive's supported access rules will be restored.";
                if (await Confirm("Restore game", message, "Restore"))
                    await StartGameArchive(game, archive, restoring: true, removeMods: false, installation: null);
                return;
            }

            var mods = _modTransactions.FindForGame(game.Path);
            var installFolder = mods.Count == 1 ? mods[0].Target.Root : Path.GetDirectoryName(game.Path);
            if (installFolder == null || !Path.IsPathFullyQualified(installFolder))
                throw new IOException("The game executable does not have a known installation folder.");
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installFolder));
            ValidateArchiveSource(game, root);
            var installation = _modTransactions.FindArchiveInstallation(root);
            if (await ShowArchiveOptions(game, root, installation != null) is not { } options) return;

            var name = SafeArchiveName(game.Title);
            var record = new GameArchiveRecord
            {
                File = Path.Combine(options.Directory, $"{name}-{Guid.NewGuid():N}.looseyarchive"),
                InstallRoot = root,
                ModInstallationId = options.RemoveMods ? null : installation?.Id,
                Algorithm = options.Algorithm,
                UseCurrentOwner = options.UseCurrentOwner
            };
            await EnqueueGameArchive(game, record, options.RemoveMods, installation, options.Effort, options.MemoryMiB);
        }
        catch (Exception error) when (IsArchiveError(error))
        {
            await Notice(game.Archive == null ? "Could not archive game" : "Could not restore game", error.Message);
        }
    }

    private sealed record ArchiveOptions(string Directory, ArchiveAlgorithm Algorithm, ArchiveEffort Effort, bool RemoveMods,
        bool UseCurrentOwner, int MemoryMiB = GameArchiveCompression.DefaultMemoryMiB);

    private async Task<ArchiveOptions?> ShowArchiveOptions(Game game, string root, bool hasManagedMods)
    {
        var prefs = _library.Preferences;
        var siblingFolder = Path.GetDirectoryName(root)!;
        var chosenFolder = prefs.ArchiveDirectory;
        var algorithm = DefaultArchiveAlgorithm;
        var effort = DefaultArchiveEffort;
        var memoryMiB = DefaultArchiveMemoryMiB;
        var dialog = new ModalDialog("Archive game", 490);
        using var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        var inPlace = CompactToggle(prefs.ArchiveInPlace);
        AutomationProperties.SetName(inPlace, "Archive in place");
        var beside = ActionButton("", null, "choice-picker");
        SetArchiveFolderLabel(beside, siblingFolder, "Archive in-place folder");
        var available = Label("", muted: true);
        _ = ShowAvailableSpace(available, siblingFolder);
        beside.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        beside.Content = WithLibrarySpace((TextBlock)beside.Content!, available);
        beside.IsEnabled = false;
        ToolTip.SetShowOnDisabled(beside, true);
        var removeMods = DialogToggle("Remove launcher-managed mods before archiving", out var modsRow);
        var retainRulesWithNewOwner = DialogToggle(ArchiveOwnerLabel, out var restoreOwnerRow);
        retainRulesWithNewOwner.IsChecked = OperatingSystem.IsWindows() && prefs.ArchiveUseCurrentOwner;
        var error = Label("");
        error.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Error"));
        error.IsVisible = false;
        ArchiveOptions? options = null;

        dialog.Body.Children.Add(Label(game.Title));
        dialog.Body.Children.Add(Label($"Game folder: {root}", muted: true));
        dialog.Body.Children.Add(PreferenceRow("Algorithm",
            BuildChoicePicker("Archive algorithm", Enum.GetValues<ArchiveAlgorithm>(), algorithm,
                ArchiveAlgorithmLabel, selected => { algorithm = selected; return true; })));
        dialog.Body.Children.Add(PreferenceRow("Effort",
            BuildChoicePicker("Archive effort", Enum.GetValues<ArchiveEffort>(), effort,
                value => value.ToString(), selected => { effort = selected; return true; })));
        dialog.Body.Children.Add(PreferenceRow("Compression memory budget",
            BuildArchiveMemoryPicker("Archive memory budget", memoryMiB,
                selected => { memoryMiB = selected; return true; })));
        dialog.Body.Children.Add(PreferenceRow("Archive in place", inPlace, "Store the archive beside the game folder."));
        var folderRow = new Grid { Children = { beside } };
        Field(dialog.Body, "Archive library", folderRow);
        if (OperatingSystem.IsWindows())
        {
            if (!GameArchiveAccessControl.HasReproducibleOwner(root, directory: true))
                dialog.Body.Children.Add(Label("This folder has a different Windows owner. Choose the option below to archive it and preserve its supported access rules.", muted: true));
            dialog.Body.Children.Add(restoreOwnerRow);
        }
        if (hasManagedMods) dialog.Body.Children.Add(modsRow);
        dialog.Body.Children.Add(error);
        var submit = DialogActions(dialog, "Archive", null, defaultAction: false);
        Click(submit, () => _ = Accept());
        var picker = LibraryDestination(true, null, chosenFolder, path =>
        {
            chosenFolder = path;
            submit.IsEnabled = inPlace.IsChecked == true || path != null;
            error.IsVisible = false;
        });
        folderRow.Children.Add(picker);
        inPlace.IsCheckedChanged += (_, _) => UpdateFolder();
        UpdateFolder();
        return await ShowModal(dialog) ? options : null;

        void UpdateFolder()
        {
            var storeBesideGame = inPlace.IsChecked == true;
            beside.IsVisible = storeBesideGame;
            picker.IsVisible = !storeBesideGame;
            submit.IsEnabled = storeBesideGame || chosenFolder != null;
            error.IsVisible = false;
        }

        async Task Accept()
        {
            var destination = inPlace.IsChecked == true ? siblingFolder : chosenFolder;
            if (destination == null || !submit.IsEnabled) return;
            var token = lifetime.Token;
            submit.IsEnabled = dialog.Body.IsEnabled = false;
            try
            {
                ValidateArchiveDestination(root, destination);
                _ = GameArchiveCompression.WorkerCount(algorithm, effort, memoryMiB);
                var size = await Task.Run(() => InstallationBytes(root, token), token);
                var free = await Task.Run(() => ProfileStorage.AvailableBytes(destination), token);
                if (token.IsCancellationRequested) return;
                if (!await ConfirmArchiveSpace(free, size))
                {
                    submit.IsEnabled = dialog.Body.IsEnabled = true;
                    return;
                }
                if (token.IsCancellationRequested) return;
                options = new(destination, algorithm, effort, removeMods.IsChecked == true, retainRulesWithNewOwner.IsChecked == true, memoryMiB);
                dialog.Close(true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) when (IsArchiveError(exception))
            {
                submit.IsEnabled = dialog.Body.IsEnabled = true;
                error.Text = exception.Message;
                error.IsVisible = true;
            }
        }
    }

    private bool SaveArchiveLocation(GameArchiveRecord? archive)
    {
        if (archive == null) return Save();
        var folder = Path.GetDirectoryName(archive.File)!;
        var previous = _library.Libraries;
        if (String.Equals(folder, Path.GetDirectoryName(archive.InstallRoot), StringComparison.OrdinalIgnoreCase) ||
            previous.Any(item => item.IsArchive && GameArchiveFiles.Contains(item.Path, folder))) return Save();

        // Publish a newly used destination in the same save as its first archive.
        _library.SetLibraries([.. previous, new(folder, IsArchive: true)]);
        if (Save()) return true;
        _library.SetLibraries(previous);
        return false;
    }

    private static void SetArchiveFolderLabel(Button button, string? folder, string name)
    {
        var path = Label(folder ?? "Choose folder");
        path.TextWrapping = TextWrapping.NoWrap;
        path.TextTrimming = TextTrimming.PathSegmentEllipsis;
        button.Content = path;
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(button, folder);
        AutomationProperties.SetName(button, name);
    }

    private static string SafeArchiveName(string? title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((title ?? "").Take(64).Select(character => invalid.Contains(character) ? '_' : character).ToArray()).Trim(' ', '.');
        return name.Length == 0 ? "game" : name;
    }

    private void ValidateArchiveSource(Game game, string root)
    {
        if (!Path.IsPathFullyQualified(root) || !Directory.Exists(root) || !File.Exists(game.Path) ||
            Path.GetDirectoryName(root) == null || !GameArchiveFiles.Contains(root, game.Path))
            throw new IOException("The executable must be in a dedicated game folder.");
        if (GameArchiveFiles.Overlaps(root, ArchiveProfile) ||
            _library.Libraries.Any(item => GameArchiveFiles.Contains(root, item.Path)) ||
            _library.Games.Any(other => other != game &&
                (Path.IsPathFullyQualified(other.Path ?? "") && GameArchiveFiles.Contains(root, other.Path) ||
                    other.Archive is { } archive && Path.IsPathFullyQualified(archive.File ?? "") &&
                    GameArchiveFiles.Contains(root, archive.File))))
            throw new IOException("The game folder overlaps the library or contains another game or archive.");
        GameArchiveFiles.CheckAncestors(root);
        if (IsWebDownloadIncomplete(game.Path) || _webTransfers?.IsTorrentPayloadActive(root) == true)
            throw new IOException("Stop the active download or seed before archiving this game.");
    }

    private void ValidateArchiveDestination(string root, string directory)
    {
        if (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
            throw new IOException("Choose an available archive folder.");
        if (GameArchiveFiles.Contains(root, directory) || GameArchiveFiles.Contains(ArchiveProfile, directory))
            throw new IOException("Choose an archive folder outside the game folder and the launcher profile.");
        GameArchiveFiles.CheckAncestors(directory);
    }

    private sealed class ArchivePause(Action<bool> updateOperation)
    {
        private TaskCompletionSource? _resume;
        private bool _gameplay;
        private bool _manual;

        internal void SetGameplayRequested(bool paused)
        {
            _gameplay = paused;
            UpdateRequest();
        }

        internal void SetManualRequested(bool paused)
        {
            _manual = paused;
            UpdateRequest();
        }

        private void UpdateRequest()
        {
            if (_gameplay || _manual)
            {
                if (_resume == null)
                    Volatile.Write(ref _resume, new(TaskCreationOptions.RunContinuationsAsynchronously));
            }
            else if (Interlocked.Exchange(ref _resume, null) is { } resume)
            {
                updateOperation(false);
                resume.SetResult();
            }
        }

        internal async Task CheckpointAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            while (Volatile.Read(ref _resume) is { } resume)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(Volatile.Read(ref _resume), resume)) updateOperation(true);
                }, DispatcherPriority.Normal, token);
                await resume.Task.WaitAsync(token).ConfigureAwait(false);
            }
        }
    }

    private bool ShouldPauseArchivesForGameplay => _library.Preferences.PauseArchivesDuringGameplay && _playing.Count > 0;

    private void ApplyGameplayArchivePreference() => _archiveGameplayPause?.SetGameplayRequested(ShouldPauseArchivesForGameplay);

    private ArchivePause AttachArchivePause(FooterOperation operation, bool pauseForGameplay)
    {
        var pause = new ArchivePause(paused =>
        {
            if (operation.Finished || !operation.CanCancel || operation.IsPaused == paused) return;
            operation.IsPaused = paused;
            if (paused) operation.Elapsed.Stop();
            else
            {
                operation.Compression?.Restart(operation.Elapsed.Elapsed);
                operation.Elapsed.Start();
            }
            UpdateOperationRow(operation);
        });
        operation.RequestPause = pause.SetManualRequested;
        if (pauseForGameplay) pause.SetGameplayRequested(ShouldPauseArchivesForGameplay);
        UpdateOperationRow(operation);
        return pause;
    }

    private async Task RunGameArchive(Game game, GameArchiveRecord archive, bool restoring, bool removeMods,
        ModArchiveInstallation? installation, ArchiveEffort effort = ArchiveEffort.Balanced,
        int memoryMiB = GameArchiveCompression.DefaultMemoryMiB, FooterOperation? queuedOperation = null)
    {
        if (!ArchiveAvailable(game)) return;
        _archiveOperation = true;
        _activeArchiveGameId = game.Id;
        _activeArchivePaths = archive;
        ArchiveActivityChanged?.Invoke();
        if (_game == game) UpdateGamePlayAction(game, _playing.Contains(game.Id));
        using var cancellation = new CancellationTokenSource();
        var operation = queuedOperation ?? BeginFooterOperation(restoring ? "Restoring game" : "Archiving game", game.Title,
            restoring ? "Verifying and restoring files…" : "Preparing and verifying the archive…", cancellation.Cancel,
            pausedForGameplay: ShouldPauseArchivesForGameplay);
        if (queuedOperation != null) BeginQueuedArchiveOperation(operation, cancellation.Cancel);
        operation.CompressionOnlyEstimate = !restoring;
        var pause = _archiveGameplayPause = AttachArchivePause(operation, pauseForGameplay: true);
        var codecProgress = new Progress<int>(value =>
        {
            if (operation.Finished || operation.Progress >= value || !operation.CanCancel) return;
            operation.Progress = value;
            if (!restoring)
            {
                if (value >= 74) operation.Compression = null;
                operation.Stage = value switch
                {
                    < 29 => "Reading and checking game files…",
                    < 74 => "Compressing game files…",
                    _ => "Verifying the compressed archive…"
                };
            }
            UpdateOperationRow(operation);
        });
        var frames = new Progress<(long Written, long EstimatedTotal)>(frame =>
        {
            if (operation.Finished || !operation.CanCancel || operation.Progress >= 74) return;
            operation.Compression ??= new CompressionRate(frame.EstimatedTotal);
            operation.Compression.Record(operation.Elapsed.Elapsed, frame.Written);
            var fraction = Math.Min(1, frame.Written / (double)frame.EstimatedTotal);
            operation.Progress = Math.Max(operation.Progress ?? 0, 29 + 44 * fraction);
            operation.Stage = frame.Written > 0 ? $"Compressing game files · {frame.Written / (1024 * 1024d):N1} MiB processed"
                : "Compressing game files…";
            UpdateOperationRow(operation);
        });
        var token = cancellation.Token;
        try
        {
            await pause.CheckpointAsync(token);
            await _modTransactions.WithArchiveLockAsync(async () =>
            {
                await ExecuteArchive(game, archive, restoring, removeMods, installation, effort, memoryMiB, codecProgress, frames, token, pause.CheckpointAsync,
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
            _archiveGameplayPause = null;
            _archiveOperation = false;
            _activeArchiveGameId = null;
            _activeArchivePaths = null;
            ArchiveActivityChanged?.Invoke();
            RefreshManagedGameStatus();
            if (!_closed && (_page is Page.Home or Page.Collections || _page == Page.Game && _game == game))
            {
                var position = ContentScroll.Offset;
                Render();
                ContentScroll.Offset = position;
            }
            else if (!_closed) RenderSidebar();
            TryReviewMissingExecutables();
            PumpArchiveQueue();
        }
    }

    private async Task StartGameArchive(Game game, GameArchiveRecord archive, bool restoring, bool removeMods,
        ModArchiveInstallation? installation, ArchiveEffort effort = ArchiveEffort.Balanced,
        int memoryMiB = GameArchiveCompression.DefaultMemoryMiB)
    {
        try { await RunGameArchive(game, archive, restoring, removeMods, installation, effort, memoryMiB); }
        catch (Exception error) when (IsArchiveError(error)) { /* The operation shows its failure in the footer. */ }
    }

    private async Task ExecuteArchive(Game game, GameArchiveRecord archive, bool restoring, bool removeMods,
        ModArchiveInstallation? installation, ArchiveEffort effort, int memoryMiB, IProgress<int> progress,
        IProgress<(long Written, long EstimatedTotal)> frames,
        CancellationToken token, Func<CancellationToken, Task> checkpoint, Action<bool> committing)
    {
        var profile = ArchiveProfile;
        var original = game.Archive;
        var originalPath = game.Path;
        var restoreMemoryMiB = DefaultArchiveMemoryMiB;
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
                await checkpoint(token);
                GameArchiveIdentity identity;
                string? originalGame = null;
                string? originalMods = null;
                long? originalSize = null;
                string? accessControlDigest = null;
                GameArchive.Manifest? archiveManifest = null;
                if (restoring)
                {
                    identity = GameArchiveIdentity.Read(archive.File);
                    if (Directory.Exists(archive.InstallRoot) || File.Exists(archive.InstallRoot))
                        throw new IOException("The original game folder is already in use.");
                    Directory.CreateDirectory(Path.GetDirectoryName(archive.InstallRoot)!);
                    if (transaction.ModsStage is { } modsStage) Directory.CreateDirectory(Path.GetDirectoryName(modsStage)!);
                    await GameArchive.ExtractAsync(archive.File, transaction.GameStage, transaction.ModsStage, progress, token,
                        archive.Algorithm, checkpoint, archive.AccessControlDigest, restoreMemoryMiB);
                    if (!File.Exists(Path.Combine(transaction.GameStage, executable)))
                        throw new InvalidDataException("The archived game executable is missing.");
                    if (archive.ModInstallationId is { } id)
                        _modTransactions.ValidateArchiveInstallation(id, transaction.StagedInstallation!, archive.InstallRoot,
                            transaction.GameStage, token);
                }
                else
                {
                    var algorithm = archive.Algorithm ?? throw new InvalidDataException("The archive algorithm was not selected.");
                    if (_modTransactions.FindArchiveInstallation(archive.InstallRoot)?.Id != installation?.Id)
                        throw new IOException("The game’s managed mods changed. Review the archive options again.");
                    if (installation != null || removeMods)
                        await GameArchive.ValidateSourceAsync(archive.InstallRoot, token, checkpoint, archive.UseCurrentOwner);
                    await checkpoint(token);
                    var source = archive.InstallRoot;
                    if (installation != null) await GameArchive.ValidateSourceAsync(installation.LiveFolder, token, checkpoint);
                    originalMods = installation == null ? null : await GameArchiveFiles.SnapshotAsync(installation.LiveFolder, token, checkpoint);
                    if (removeMods)
                    {
                        originalGame = await GameArchiveFiles.SnapshotAsync(source, token, checkpoint, archive.UseCurrentOwner);
                        GameArchiveFiles.CopyDirectory(source, transaction.GameStage, token, checkpoint, archive.UseCurrentOwner);
                        source = transaction.GameStage;
                    }
                    await checkpoint(token);
                    if (installation != null)
                        _modTransactions.StageArchiveInstallation(installation, archive.InstallRoot, removeMods ? source : null,
                            transaction.StagedInstallation!, token, checkpoint);
                    var modData = installation != null && !removeMods ? transaction.ModsStage : null;
                    var created = await GameArchive.CreateAsync(source, executable, transaction.ArchiveStage,
                        algorithm, effort, modData, progress, token, checkpoint, archive.UseCurrentOwner, memoryMiB, frames);
                    originalSize = created.OriginalSize;
                    accessControlDigest = created.AccessControlDigest;
                    archiveManifest = created.VerifiedManifest;
                    identity = created.Identity;
                }
                await checkpoint(token);
                return (Identity: identity, OriginalGame: originalGame, OriginalMods: originalMods,
                    OriginalSize: originalSize, AccessControlDigest: accessControlDigest, Manifest: archiveManifest);
            }, token);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                if (!_library.Games.Contains(game) || _playing.Contains(game.Id) || game.Archive != original ||
                    !game.Path.Equals(originalPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The game changed during the operation.");
                if (!restoring)
                {
                    ValidateArchiveSource(game, archive.InstallRoot);
                    ValidateArchiveDestination(archive.InstallRoot, Path.GetDirectoryName(archive.File)!);
                }
                committing(false);
            });
            await Task.Run(async () =>
            {
                await checkpoint(token);
                transaction.Publish(verified.Identity, verified.OriginalSize, verified.AccessControlDigest);
                if (restoring) return;

                await using var published = File.OpenRead(archive.File);
                if (GameArchiveIdentity.Read(archive.File) != verified.Identity)
                    throw new IOException("The archive changed before checking the staged files.");
                if (verified.OriginalGame == null)
                {
                    await GameArchive.VerifySourceAsync(verified.Manifest!, transaction.GameBackup,
                        archive.ModInstallationId == null ? null : transaction.ModsStage, token, checkpoint, archive.UseCurrentOwner);
                }
                else
                {
                    await GameArchive.ValidateSourceAsync(transaction.GameBackup, token, checkpoint, archive.UseCurrentOwner);
                    if (await GameArchiveFiles.SnapshotAsync(transaction.GameBackup, token, checkpoint, archive.UseCurrentOwner) != verified.OriginalGame)
                        throw new IOException("The game changed while creating the archive.");
                }
                if (transaction.ModsBackup is { } modBackup)
                {
                    await GameArchive.ValidateSourceAsync(modBackup, token, checkpoint);
                    if (await GameArchiveFiles.SnapshotAsync(modBackup, token, checkpoint) != verified.OriginalMods)
                        throw new IOException("The managed mods changed while creating the archive.");
                }
            }, CancellationToken.None);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                token.ThrowIfCancellationRequested();
                committing(true);
                game.Archive = restoring ? null : transaction.Journal.Archive;
                if (SaveArchiveLocation(game.Archive))
                {
                    committed = true;
                    if (_entries.TryGetValue(game, out var entry)) entry.RefreshIcon();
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
                await Task.Run(() => transaction.Reconcile(committed, recovering: true));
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
            ArchiveActivityChanged?.Invoke();
            if (!_closed) Render();
        }
    }

    private static bool IsArchiveError(Exception error) =>
        error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException
            or System.ComponentModel.Win32Exception or System.Text.Json.JsonException or NotSupportedException;
}
