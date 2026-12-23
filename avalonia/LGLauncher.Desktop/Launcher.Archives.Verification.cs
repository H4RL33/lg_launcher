using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyGameArchives(string preview)
    {
        Require(this.FindControl<Button>("OpenOperations") is { IsVisible: true },
            "The footer did not expose an Operations action.");
        var root = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(preview)!, "archive-fixture")).FullName;
        await VerifyOperationsFlyout(root);
        await VerifyArchiveGameplayPause(root);
        await VerifyArchiveQueue(root);
        var games = Directory.CreateDirectory(Path.Combine(root, "games")).FullName;
        var install = Directory.CreateDirectory(Path.Combine(games, "Fixture")).FullName;
        var archives = Directory.CreateDirectory(Path.Combine(root, "archives")).FullName;
        var executable = Path.Combine(install, "fixture.exe");
        var payload = "fixture executable"u8.ToArray();
        File.WriteAllBytes(executable, payload);
        var zoneIdentifier = "[ZoneTransfer]\r\nZoneId=3\r\n"u8.ToArray();
        if (OperatingSystem.IsWindows())
            File.WriteAllBytes(executable + ":Zone.Identifier", zoneIdentifier);
        var sample = _library.Games.First();
        var game = new Game
        {
            Title = "Archive fixture",
            Path = executable,
            SteamId = sample.SteamId,
            LastPlayedUtc = DateTime.UtcNow,
            CustomArtworkId = sample.CustomArtworkId,
            CollectionIds = sample.CollectionIds.ToList(),
        };
        _library.Games.Add(game);
        Require(BuildGameMenu(game, PlacementMode.Pointer).Items.OfType<MenuItem>().Any(item =>
            Equals(item.Header, "Archive") && item.IsEnabled), "Archive did not support choosing a destination per game.");
        _library.SetLibraries([new(games, "Installed"), new(archives, "Cold storage", true)]);
        _library.Preferences.ArchiveAlgorithm = ArchiveAlgorithm.ZStandard;
        _library.Preferences.ArchiveEffort = ArchiveEffort.Fast;
        _library.Preferences.ArchiveInPlace = true;
        var outside = ShowArchiveOptions(game, install, hasManagedMods: true);
        UpdateLayout();
        var outsideDialog = ActiveModDialog!;
        var outsideToggle = ArchiveToggle(outsideDialog);
        var outsideFolder = ArchiveButton(outsideDialog, "Archive in-place folder");
        Require(outsideToggle.IsChecked == true && outsideFolder.IsVisible && !outsideFolder.IsEnabled &&
            outsideFolder.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == games) &&
            Equals(ToolTip.GetTip(outsideFolder), games) && ToolTip.GetShowOnDisabled(outsideFolder) &&
            outsideDialog.GetVisualDescendants().OfType<ToggleSwitch>().All(choice => choice == outsideToggle || choice.IsChecked != true),
            "The options did not show the full in-place path or default to keeping existing mods.");
        var destinationHeight = outsideFolder.Bounds.Height;
        var dialogHeight = outsideDialog.Bounds.Height;
        outsideToggle.IsChecked = false;
        UpdateLayout();
        var library = ArchiveButton(outsideDialog, "Archive library");
        Require(library.IsEffectivelyVisible && AutomationProperties.GetHelpText(library) == "Current value Cold storage",
            "Turning off in-place archiving did not return to the named library.");
        Require(library.Bounds.Height == destinationHeight && outsideDialog.Bounds.Height == dialogHeight,
            "Changing the archive destination shifted the dialog layout.");
        await WaitFor(() => library.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.EndsWith("GiB free") == true),
            "The archive selector did not show available space.");
        var libraryMenu = PreferenceMenu(library);
        library.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => libraryMenu.RevealProgress == 1 && libraryMenu.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.Text?.EndsWith("GiB free") == true), "The dropdown omitted available space.");
        VerifyMenuTheme(libraryMenu, Path.Combine(root, "library-destinations.png"));
        libraryMenu.Close();
        await WaitFor(() => !libraryMenu.IsOpen, "The library menu did not close.");
        await ChoosePreference(library, "Cold storage");
        RequireMoveSpace(4096, 4096);
        try
        {
            RequireMoveSpace(4095, 4096);
            throw new InvalidOperationException("A destination short by one byte was accepted.");
        }
        catch (IOException exception) when (exception.Message.Contains("Not enough space")) { }
        Require(await ConfirmArchiveSpace(4096, 4096), "An exact fit warned unnecessarily.");
        var lowSpace = ConfirmArchiveSpace(2L << 30, 3L << 30);
        UpdateLayout();
        Capture(Path.Combine(root, "archive-space-warning.png"));
        ArchiveSubmit(ActiveModDialog!, "Archive anyway");
        Require(await lowSpace, "Low free space blocked archiving after confirmation.");
        ArchiveSubmit(outsideDialog, "Archive");
        Require(await outside == new ArchiveOptions(archives, ArchiveAlgorithm.ZStandard, ArchiveEffort.Fast, false, false) &&
            _library.Preferences.ArchiveInPlace, "The destination override changed the global archive defaults.");
        _library.Preferences.ArchiveInPlace = false;

        Navigate(Page.Storage);
        var ownerDefault = await ArchiveOwnerToggle();
        Require(ownerDefault.IsChecked == false, "The owner default was enabled on an existing profile.");
        ownerDefault.IsChecked = true;
        Require(_store.Load().Preferences.ArchiveUseCurrentOwner, "Storage did not save the owner default.");
        var memoryDefault = ArchiveButton(PageBody, "Default compression memory budget");
        Require(AutomationProperties.GetHelpText(memoryDefault) == "Current value 2 GiB", "The compression budget did not default to 2 GiB.");
        await ChoosePreference(memoryDefault, "Use system memory");
        Require(_store.Load().Preferences.ArchiveMemoryMiB == GameArchiveCompression.SystemMemoryBudget,
            "Storage did not save the system memory option.");
        await SelectPreferenceOption(memoryDefault, "Custom…");
        await WaitFor(() => ActiveModDialog is { } editor &&
            AutomationProperties.GetName(editor) == "Custom compression memory budget", "Custom did not open the archive budget editor.");
        var budgetDialog = ActiveModDialog!;
        var budgetField = budgetDialog.Body.GetVisualDescendants().OfType<TextBox>().Single(field =>
            AutomationProperties.GetName(field) == "Compression memory in MiB");
        budgetField.Text = Int32.MaxValue.ToString();
        await WaitFor(() => budgetDialog.Body.Children.OfType<TextBlock>().Any(
            label => label.Name == "ArchiveMemoryWarning" && label.IsVisible), "The custom budget did not warn below the memory reserve.");
        foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            var size = FitVerificationWindow(requested.Item1, requested.Item2);
            (Width, Height) = size;
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3, "The custom budget dialog did not resize.");
            Capture(Path.Combine(root, $"archive-memory-warning-{size.Width}.png"));
        }
        budgetField.Text = "3072";
        ArchiveSubmit(budgetDialog, "Apply");
        Require(_store.Load().Preferences.ArchiveMemoryMiB == 3072 &&
            AutomationProperties.GetHelpText(memoryDefault) == "Current value 3072 MiB", "Storage did not save the custom MiB budget.");
        await ChoosePreference(memoryDefault, "4 GiB");
        Require(_store.Load().Preferences.ArchiveMemoryMiB == 4096, "Storage did not save the compression budget.");
        var overrideWork = ShowArchiveOptions(game, install, hasManagedMods: false);
        var overrideDialog = ActiveModDialog!;
        UpdateLayout();
        var ownerOverride = ArchiveOwnerChoice(overrideDialog);
        Require(ownerOverride.IsChecked == true, "Archive did not start with the saved owner default.");
        ownerOverride.IsChecked = false;
        ArchiveSubmit(overrideDialog, "Archive");
        Require((await overrideWork)?.UseCurrentOwner == false && _library.Preferences.ArchiveUseCurrentOwner,
            "Changing the owner for one archive changed the saved default.");

        var archiveWork = ManageGameArchive(game);
        Require(ActiveModDialog is { } active && AutomationProperties.GetName(active) == "Archive game",
            "Archive did not open the options directly for the known game folder.");
        UpdateLayout();
        var options = ActiveModDialog!;
        Require(options.Body.Children.OfType<TextBlock>().Any(label => label.Text == $"Game folder: {install}"),
            "Archive options did not identify the resolved game folder.");
        var algorithm = ArchiveButton(options, "Archive algorithm");
        var effort = ArchiveButton(options, "Archive effort");
        Require(AutomationProperties.GetHelpText(algorithm) == "Current value Zstandard" &&
            AutomationProperties.GetHelpText(effort) == "Current value Fast",
            "The dialog did not start with the Storage compression defaults.");
        await ChoosePreference(algorithm, "LZMA2");
        await ChoosePreference(effort, "Balanced");
        var memory = ArchiveButton(options, "Archive memory budget");
        Require(AutomationProperties.GetHelpText(memory) == "Current value 4 GiB", "Archive did not use the saved compression budget.");
        await SelectPreferenceOption(memory, "Custom…");
        await WaitFor(() => ActiveModDialog is { } editor &&
            AutomationProperties.GetName(editor) == "Custom compression memory budget", "Archive did not open the per-game budget editor.");
        var perGameBudget = ActiveModDialog!;
        perGameBudget.Body.GetVisualDescendants().OfType<TextBox>().Single(field =>
            AutomationProperties.GetName(field) == "Compression memory in MiB").Text = "1536";
        ArchiveSubmit(perGameBudget, "Apply");
        await WaitFor(() => ActiveModDialog == options && AutomationProperties.GetHelpText(memory) == "Current value 1536 MiB",
            "The Archive dialog did not apply the per-game custom budget.");
        var inPlace = ArchiveToggle(options);
        var destination = ArchiveButton(options, "Archive library");
        foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            var size = FitVerificationWindow(requested.Item1, requested.Item2);
            (Width, Height) = size;
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3 && options.Bounds.Width > 0,
                "The archive options did not fit the window.");
            inPlace.IsChecked = false;
            UpdateLayout();
            var chooserHeight = destination.Bounds.Height;
            Capture(Path.Combine(root, $"archive-options-custom-{size.Width}.png"));
            inPlace.IsChecked = true;
            UpdateLayout();
            Require(ArchiveButton(options, "Archive in-place folder").Bounds.Height == chooserHeight,
                $"The in-place folder control changed height at width {size.Width}.");
            Capture(Path.Combine(root, $"archive-options-{size.Width}.png"));
        }
        Require(ArchiveOwnerChoice(options).IsChecked == true, "The archive dialog did not use the saved owner default.");
        ArchiveSubmit(options, "Archive");
        await archiveWork;
        var record = game.Archive ?? throw new InvalidOperationException("The Archive action did not save the archived game.");
        Require(record.Algorithm == ArchiveAlgorithm.Lzma2 && record.OriginalSize == payload.Length && record.UseCurrentOwner &&
            Path.GetDirectoryName(record.File) == games && record.File.EndsWith(".looseyarchive", StringComparison.Ordinal) &&
            _library.Preferences.ArchiveAlgorithm == ArchiveAlgorithm.ZStandard &&
            _library.Preferences.ArchiveEffort == ArchiveEffort.Fast && !_library.Preferences.ArchiveInPlace &&
            _library.Preferences.ArchiveMemoryMiB == 4096,
            "The actual archive did not use the per-game overrides independently of Storage.");
        Require(game.Archive == record && _store.Load().Games.Single(item => item.Id == game.Id).Archive == record &&
            !Directory.Exists(install) && File.Exists(record.File) && game.CollectionIds.SequenceEqual(sample.CollectionIds),
            "The archive did not replace the installed files and persist the same library entry.");
        Require(!_shownEntries.Any(entry => entry.Game == game) && _shownArchivedEntries.Any(entry => entry.Game == game),
            "Archiving did not move the game from Library to Archived in the sidebar.");
        var backup = Directory.CreateDirectory(Path.Combine(root, "profile-backup")).FullName;
        File.Copy(Path.Combine(ArchiveProfile, "library.json.bak"), Path.Combine(backup, "library.json"));
        Require(new LibraryStore(backup).Load().Games.Single(item => item.Id == game.Id).Archive == record,
            "The recovery profile did not record that the game was archived.");

        DismissFooterFlyout();
        // The next.4 profile stored no size or algorithm. Read the same archive as that older profile would.
        game.Archive = record with { Algorithm = null, OriginalSize = null };
        foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            var size = FitVerificationWindow(requested.Item1, requested.Item2);
            (Width, Height) = size;
            Navigate(Page.Storage);
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Item1) < 3, "The archive settings window did not resize.");
            Capture(Path.Combine(root, $"storage-{size.Width}.png"));
            var setting = await ArchiveOwnerToggle();
            (setting.Parent as Control ?? setting).BringIntoView();
            await Task.Delay(40);
            Capture(Path.Combine(root, $"archive-owner-default-{size.Width}.png"));
            var expectedSizes = $"Original: {FormatWebTransferSize(payload.Length)} · Archive: {FormatWebTransferSize(new FileInfo(record.File).Length)}";
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == expectedSizes),
                "Storage did not show the original game size and the actual archive length.");
            var moveAction = ArchiveButton(PageBody, $"Move archive for {game.Title}");
            var restoreAction = ArchiveButton(PageBody, $"Restore {game.Title}");
            Require(moveAction.Content is SymbolIcon && !moveAction.Classes.Contains("quiet") &&
                restoreAction.Classes.Contains("primary") &&
                restoreAction.GetVisualDescendants().OfType<SymbolIcon>().Any(icon => Equals(icon.Data, this.FindResource("LG.Icon.Archive"))) &&
                moveAction.FindAncestorOfType<Grid>()?.GetVisualDescendants().OfType<Border>()
                    .Any(border => border.Classes.Contains("lg-game-icon")) == true,
                "The archived game row did not use its icon, bordered Move, and primary Restore styles.");
            PageBody.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == expectedSizes).BringIntoView();
            await Task.Delay(40);
            Capture(Path.Combine(root, $"archived-games-{size.Width}.png"));

            ArchivedGames.SelectedItem = _shownArchivedEntries.Single(entry => entry.Game == game);
            Require(_page == Page.Game && _game == game && LibraryGames.SelectedItem == null,
                "Selecting a sidebar archive did not open its game page.");
            ArchivedGames.ScrollIntoView(ArchivedGames.SelectedItem);
            await WaitFor(() => _detailsRequest == null && _artwork.Picture != null, "Archived detail artwork did not load.");
            Require(PlayActionLabel.Text == "Restore" && PlayGame.IsEnabled, "Archived game details did not offer Restore.");
            Require(IsGrayscale(_artwork.Picture!), "Archived detail artwork retained color.");
            Capture(Path.Combine(root, $"archived-details-{size.Width}.png"));

            Navigate(Page.Home);
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<LandscapeGameCard>().Any(card =>
                card.Title == game.Title && card.IsArchived && card.Artwork is Bitmap image && IsGrayscale(image)),
                "The archived landscape card did not render grayscale artwork.");
            Capture(Path.Combine(root, $"archived-home-{size.Width}.png"));
            // The Library grid can start below the viewport at narrow widths.
            ContentScroll.Offset = new Vector(0, ContentScroll.Extent.Height);
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<GameCard>().Any(card => card.Title == game.Title && card.IsArchived),
                "The archived Home Library portrait did not expose its badge state after scrolling.");
            Capture(Path.Combine(root, $"archived-home-library-{size.Width}.png"));

            var collection = _library.Collections.First(item => game.CollectionIds.Contains(item.Id));
            Navigate(Page.Collections, collection);
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<GameCard>().Any(card =>
                card.Title == game.Title && card.IsArchived && card.Artwork is Bitmap image && IsGrayscale(image)),
                "The archived portrait did not render grayscale artwork.");
            Capture(Path.Combine(root, $"archived-portrait-{size.Width}.png"));
        }
        game.Archive = record;
        Capture(preview);

        Directory.CreateDirectory(install);
        var collision = Path.Combine(install, "occupied.txt");
        File.WriteAllText(collision, "keep me");
        try
        {
            await RunGameArchive(game, record, restoring: true, removeMods: false, installation: null);
            throw new InvalidOperationException("Restore accepted an occupied destination.");
        }
        catch (IOException)
        {
            Require(File.ReadAllText(collision) == "keep me" && File.Exists(record.File) && game.Archive == record,
                "The restore collision damaged the destination, archive or library record.");
        }
        File.Delete(collision);
        Directory.Delete(install);

        try
        {
            await RunGameArchive(game, record with { Algorithm = ArchiveAlgorithm.ZStandard }, restoring: true,
                removeMods: false, installation: null);
            throw new InvalidOperationException("Restore accepted a mismatched recorded algorithm.");
        }
        catch (InvalidDataException)
        {
            Require(File.Exists(record.File) && !Directory.Exists(install) && game.Archive == record,
                "A codec mismatch changed the retained archive or its record.");
        }

        Navigate(Page.Storage);
        (await ArchiveOwnerToggle()).IsChecked = false;
        Require(!_store.Load().Preferences.ArchiveUseCurrentOwner && game.Archive == record,
            "Changing the owner default changed an existing archive.");
        UpdateLayout();
        var previousArchive = record;
        var archiveBytes = File.ReadAllBytes(previousArchive.File);
        ArchiveButton(PageBody, $"Move archive for {game.Title}").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        var archiveMove = ActiveModDialog!;
        var archivePicker = ArchiveButton(archiveMove, "Archive library");
        Require(archivePicker.ContextMenu!.Items.OfType<MenuItem>().Select(item => item.Header).SequenceEqual(["Cold storage", "Add new"]),
            "The archive picker included game destinations or omitted Add new.");
        await WaitFor(() => archivePicker.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.EndsWith("GiB free") == true),
            "The archive move did not show available space.");
        Capture(Path.Combine(root, "move-archive.png"));
        ArchiveSubmit(archiveMove, "Move");
        await WaitFor(() => game.Archive != previousArchive && !_archiveOperation, "The archive did not move.");
        record = previousArchive with { File = Path.Combine(archives, Path.GetFileName(previousArchive.File)) };
        Require(game.Archive == record && !File.Exists(previousArchive.File) && File.ReadAllBytes(record.File).SequenceEqual(archiveBytes) &&
            _store.Load().Games.Single(item => item.Id == game.Id).Archive == record,
            "Moving the archive altered its data or failed to save its destination.");
        DismissFooterFlyout();
        UpdateLayout();
        var restore = ArchiveButton(PageBody, $"Restore {game.Title}");
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => ActiveModDialog != null, "The archive confirmation did not open.");
        Require(ActiveModDialog!.Body.Children.OfType<TextBlock>().Any(label =>
            label.Text?.Contains("Windows will assign your account as owner", StringComparison.Ordinal) == true),
            "Restore did not remind the user of the recorded ownership choice.");
        Capture(Path.Combine(root, "restore-confirm.png"));
        ArchiveSubmit(ActiveModDialog!, "Restore");
        await WaitFor(() => game.Archive == null && !_archiveOperation, "Restore from Storage did not complete.");
        Require(_shownEntries.Any(entry => entry.Game == game) && !_shownArchivedEntries.Any(entry => entry.Game == game),
            "Restoring from Storage did not move the game back to Library in the sidebar.");
        Require(File.ReadAllBytes(executable).SequenceEqual(payload) && !File.Exists(record.File) &&
            _store.Load().Games.Single(item => item.Id == game.Id).Archive == null,
            "Restore did not recover the executable or clean up the archive.");
        if (OperatingSystem.IsWindows())
            Require(File.ReadAllBytes(executable + ":Zone.Identifier").SequenceEqual(zoneIdentifier),
                "Restore from Storage did not recover the Mark of the Web.");
        await WaitFor(() => PageBody.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "No archived games."),
            "The archived games list did not refresh after restoring the game.");
        File.Copy(Path.Combine(ArchiveProfile, "library.json.bak"), Path.Combine(backup, "library.json"), overwrite: true);
        Require(new LibraryStore(backup).Load().Games.Single(item => item.Id == game.Id).Archive == null,
            "The recovery profile did not record that the game was restored.");

        var cancelledRecord = new GameArchiveRecord
        {
            File = Path.Combine(archives, "canceled.tar.zst"), InstallRoot = install, Algorithm = ArchiveAlgorithm.ZStandard
        };
        var canceledWork = RunGameArchive(game, cancelledRecord, restoring: false, removeMods: false, installation: null, ArchiveEffort.Fast);
        Require(IsFooterFlyoutOpen(OpenOperations) && !DialogHost.HasModal && ActiveOperationCount.IsVisible,
            "Archiving did not start as a non-modal footer operation.");
        Require(ArchiveProtectsPath(install) && ArchiveProtectsPath(archives) &&
            !ArchiveProtectsPath(Path.Combine(root, "other-file.txt")),
            "The active archive did not reserve the affected paths independently of other files.");
        try
        {
            ValidateWebFileOperationItem(executable);
            throw new InvalidOperationException("Files accepted a game executable during the archive operation.");
        }
        catch (IOException) { }
        var cancel = _footerOperationRows[_footerOperations.Single(item => !item.Finished && item.Target == game.Title)].Cancel;
        cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await canceledWork;
        Require(game.Archive == null && File.ReadAllBytes(executable).SequenceEqual(payload) &&
            !File.Exists(cancelledRecord.File) && !ActiveOperationCount.IsVisible,
            "Canceling an archive from Operations did not preserve its installed game.");

        var stopped = new GameArchiveRecord { File = Path.Combine(archives, "interrupted.tar.zst"), InstallRoot = install };
        var journal = new GameArchiveJournal(Guid.NewGuid(), game.Id, stopped, Restoring: false, ModId: null);
        var recovery = GameArchiveTransaction.Begin(ArchiveProfile, journal, _modTransactions.GetArchiveInstallationPath);
        var recovered = await GameArchive.CreateAsync(install, "fixture.exe", recovery.ArchiveStage, ArchiveAlgorithm.ZStandard,
            ArchiveEffort.Fast, null, null, CancellationToken.None);
        recovery.Publish(originalSize: recovered.OriginalSize, accessControlDigest: recovered.AccessControlDigest);
        var durable = GameArchiveTransaction.Read(ArchiveProfile, _modTransactions.GetArchiveInstallationPath);
        Require(durable?.Journal.Archive.OriginalSize == payload.Length, "The recovery journal did not retain the final archive size.");
        durable!.Reconcile(committed: false);
        Require(File.ReadAllBytes(executable).SequenceEqual(payload) && !File.Exists(stopped.File) &&
            GameArchiveTransaction.Read(ArchiveProfile, _modTransactions.GetArchiveInstallationPath) == null,
            "Recovery did not roll back an interrupted archive publication.");

        var recoveryArchive = new GameArchiveRecord { File = Path.Combine(archives, "recover-restore.tar.zst"), InstallRoot = install };
        var recoveryMetadata = await GameArchive.CreateAsync(install, "fixture.exe", recoveryArchive.File, ArchiveAlgorithm.ZStandard,
            ArchiveEffort.Fast, null, null, CancellationToken.None);
        Directory.Move(install, Path.Combine(games, "original-source"));
        var restoreJournal = new GameArchiveJournal(Guid.NewGuid(), game.Id, recoveryArchive, Restoring: true, ModId: null);
        var restoreTransaction = GameArchiveTransaction.Begin(ArchiveProfile, restoreJournal, _modTransactions.GetArchiveInstallationPath);
        await GameArchive.ExtractAsync(recoveryArchive.File, restoreTransaction.GameStage, null, null, CancellationToken.None,
            expectedAccessControlDigest: recoveryMetadata.AccessControlDigest);
        restoreTransaction.Publish();
        var published = Path.Combine(games, "published-restore");
        Directory.Move(install, published);
        Directory.CreateDirectory(install);
        try
        {
            restoreTransaction.Reconcile(committed: true);
            throw new InvalidOperationException("Restore cleanup accepted a replacement directory.");
        }
        catch (IOException)
        {
            Require(File.Exists(recoveryArchive.File), "Restore cleanup removed the archive for a replaced directory.");
        }
        Directory.Delete(install);
        Directory.Move(published, install);
        restoreTransaction.Reconcile(committed: true);

        await VerifyArchiveMoveRecovery(archives, install, game);
        var other = Directory.CreateDirectory(Path.Combine(root, "second-games")).FullName;
        var renderer = Directory.CreateDirectory(Path.Combine(install, "bin")).FullName;
        var renderExe = Path.Combine(renderer, "render.exe");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), renderExe);
        var original = Path.Combine(install, "bin", "loader.dll");
        File.WriteAllText(original, "original");
        var package = ModPackageStore.Approved(ModProviderId.OptiScaler).Key;
        var token = CancellationToken.None;
        await _modTransactions.InstallAsync(new(GameInstallTarget.Capture(install, renderExe),
            [new("bin/loader.dll", ModFileSnapshot.Read(original)?.Hash, "managed"u8.ToArray(), package.Provider)], [package]), token);
        var installed = _modTransactions.FindForGame(executable).Single();
        RefreshManagedGameStatus();
        var ignored = Path.Combine(install, "ignored.exe");
        File.WriteAllText(ignored, "ignored");
        _library.IgnoredPaths.Add(ignored);
        await ScanLibrary();
        Require(_discoveries.Any(item => item.Path == renderExe), "Missing secondary executable before moving.");
        Navigate(Page.Storage);
        (await ArchiveOwnerToggle()).IsChecked = true;
        var moving = ManageInstalledMove(game);
        UpdateLayout();
        var moveGame = ActiveModDialog!;
        var gamePicker = ArchiveButton(moveGame, "Game library");
        Require(gamePicker.ContextMenu!.Items.OfType<MenuItem>().Single().Header is "Add new",
            "Game moves offered the current library or an archive destination.");
        await SelectPreferenceOption(gamePicker, "Add new");
        await WaitFor(() => ActiveModDialog != moveGame, "Add new did not open the directory picker.");
        await PickFixtureDirectory(other);
        await WaitFor(() => ActiveModDialog is { } add && AutomationProperties.GetName(add) == "Add game library",
            "The new game library was not offered for naming.");
        UpdateLayout();
        var addLibrary = ActiveModDialog!;
        addLibrary.GetVisualDescendants().OfType<TextBox>().Single().Text = "Second drive";
        Capture(Path.Combine(root, "add-game-library.png"));
        ArchiveSubmit(addLibrary, "Add library");
        await WaitFor(() => ActiveModDialog == moveGame && moveGame.GetVisualDescendants().OfType<Button>()
            .Any(button => AutomationProperties.GetHelpText(button) == "Current value Second drive"), "New library not selected.");
        await WaitFor(() => moveGame.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.EndsWith("GiB free") == true),
            "The destination game library omitted available space.");
        Require(moveGame.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Installed"),
            "Move game did not show the current library nickname.");
        if (OperatingSystem.IsWindows())
        {
            var owner = moveGame.GetVisualDescendants().OfType<ToggleSwitch>().Single(choice => AutomationProperties.GetName(choice) == MoveOwnerLabel);
            Require(owner.IsChecked == true, "The move did not use the Storage ownership default.");
            owner.IsChecked = false;
            UpdateLayout();
        }
        Capture(Path.Combine(root, "move-game.png"));
        ArchiveSubmit(moveGame, "Move");
        await moving;
        var movedPath = Path.Combine(other, "Fixture", "fixture.exe");
        Require(game.Path == movedPath && !Directory.Exists(install) && File.ReadAllBytes(movedPath).SequenceEqual(payload) &&
            _store.Load().Games.Single(entry => entry.Id == game.Id).Path == movedPath, "Game move did not preserve the installation.");
        Require(_discoveries.Any(item => item.Path == Path.Combine(other, "Fixture", "bin", "render.exe")),
            "Pending discoveries did not follow the game before the next scan.");
        var movedIgnored = Path.Combine(other, "Fixture", "ignored.exe");
        Require(_store.Load().Preferences.ArchiveUseCurrentOwner && _store.Load().IgnoredPaths.Contains(movedIgnored),
            "Moving changed the owner preference or lost an ignored executable.");
        var unrelated = Path.Combine(other, "fixture.exe");
        File.WriteAllText(unrelated, "new");
        await ScanLibrary();
        Require(!_discoveries.Any(item => item.Path == movedPath || item.Path == movedIgnored || item.Path == executable) &&
            _discoveries.Any(item => item.Path == unrelated), "Move discovery hid a new game or rediscovered a known executable.");
        var moved = _modTransactions.FindForGame(movedPath).Single();
        Require(game.IsModded && moved.Id == installed.Id && moved.Target.ExePath == Path.Combine(other, "Fixture", "bin", "render.exe") &&
            !_modTransactions.FindForGame(executable).Any(), "The move lost the managed renderer or left stale ownership.");
        await _modTransactions.InstallAsync(new(moved.Target,
            [new("bin/loader.dll", moved.Files.Single().DeployedHash, "updated"u8.ToArray(), package.Provider)],
            [package], ExistingInstallation: moved.Id, ReplacingPackage: package), token);
        await MoveInstalledGame(game, Path.GetDirectoryName(movedPath)!, install, copy: true, useCurrentOwner: true);
        Require(game.Path == executable && File.ReadAllBytes(executable).SequenceEqual(payload) && !File.Exists(movedPath) &&
            _store.Load().Games.Single(item => item.Id == game.Id).Path == executable,
            "Staged installation move failed to verify and retire its source.");
        await ScanLibrary();
        Require(_library.IgnoredPaths.Contains(ignored) && !_discoveries.Any(item => item.Path == ignored || item.Path == executable),
            "The staged copy did not preserve discovery exclusions.");
        var inspection = await _modTransactions.InspectAsync(installed.Id, token);
        Require(inspection.Installation?.Target.ExePath == renderExe && !inspection.BuildChanged &&
            inspection.Missing.Length == 0 && inspection.Changed.Length == 0 && File.ReadAllText(original) == "updated",
            "The copied installation lost its managed update.");
        await _modTransactions.UninstallAsync(installed.Id, false, token);
        Require(File.ReadAllText(original) == "original", "Uninstall after moving did not restore the original game file.");
        await GameArchiveVerification.RunAsync(Path.Combine(root, "codecs"), CancellationToken.None);

        async Task<ToggleSwitch> ArchiveOwnerToggle()
        {
            UpdateLayout();
            ToggleSwitch? setting = null;
            await WaitFor(() => (setting = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                .SingleOrDefault(toggle => AutomationProperties.GetName(toggle) == ArchiveOwnerLabel)) != null,
                "The archive owner default did not attach.");
            return setting!;
        }

        static ToggleSwitch ArchiveOwnerChoice(ModalDialog dialog) => dialog.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(choice => AutomationProperties.GetName(choice) == ArchiveOwnerLabel);

        static Button ArchiveButton(Control surface, string name) => surface.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == name);

        static ToggleSwitch ArchiveToggle(ModalDialog dialog) => dialog.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == "Archive in place");

        static void ArchiveSubmit(ModalDialog dialog, string action) => dialog.Footer.Children.OfType<Button>()
            .Single(button => Equals(button.Content, action)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private async Task VerifyArchiveMoveRecovery(string archives, string install, Game game)
    {
        var source = Path.Combine(archives, "move-recovery.looseyarchive");
        var destination = Path.Combine(Directory.CreateDirectory(Path.Combine(archives, "move-recovery")).FullName,
            Path.GetFileName(source));
        File.WriteAllText(source, "verified copy");
        var record = new GameArchiveRecord { File = destination, InstallRoot = install };
        var journal = new GameArchiveJournal(Guid.NewGuid(), game.Id, record, false, null, MoveSource: source);
        var move = GameArchiveTransaction.Begin(ArchiveProfile, journal, _modTransactions.GetArchiveInstallationPath);
        long copied = 0;
        long verified = 0;
        await move.CopyMoveAsync(CancellationToken.None, _ => Task.CompletedTask,
            count => copied += count, count => verified += count);
        Require(copied == new FileInfo(source).Length && verified == copied, "Archive move byte counts were incomplete.");
        Require(File.Exists(source) && !File.Exists(destination) && move.Journal.MoveSha256 != null,
            "Move removed the source or published an uncommitted copy.");
        move.PublishMove();
        Require(File.Exists(source) && File.ReadAllText(destination) == "verified copy",
            "Publishing a verified move did not keep the source.");
        var modified = File.GetLastWriteTimeUtc(destination);
        File.WriteAllText(destination, "corrupted!!!!");
        File.SetLastWriteTimeUtc(destination, modified);
        var recovery = GameArchiveTransaction.Read(ArchiveProfile, _modTransactions.GetArchiveInstallationPath)!;
        try
        {
            recovery.Reconcile(committed: true, recovering: true);
            throw new InvalidOperationException("Recovery accepted a modified archive copy.");
        }
        catch (IOException error) when (error.Message.Contains("checksum", StringComparison.OrdinalIgnoreCase))
        {
            Require(File.Exists(source) && File.Exists(destination), "Failed checksum recovery removed an archive.");
        }
        File.WriteAllText(destination, "verified copy");
        File.SetLastWriteTimeUtc(destination, modified);
        recovery.Reconcile(committed: true, recovering: true);
        Require(!File.Exists(source) && File.ReadAllText(destination) == "verified copy",
            "Recovery did not retire the original after verifying the destination.");
    }

    private static unsafe bool IsGrayscale(Bitmap source)
    {
        using var copy = new WriteableBitmap(source.PixelSize, source.Dpi, Avalonia.Platform.PixelFormat.Bgra8888,
            Avalonia.Platform.AlphaFormat.Premul);
        using var pixels = copy.Lock();
        source.CopyPixels(pixels);
        for (var y = 0; y < pixels.Size.Height; y += 7)
        {
            var row = (byte*)pixels.Address + y * pixels.RowBytes;
            for (var x = 0; x < pixels.Size.Width * 4; x += 28)
                if (row[x] != row[x + 1] || row[x] != row[x + 2]) return false;
        }
        return true;
    }
}
