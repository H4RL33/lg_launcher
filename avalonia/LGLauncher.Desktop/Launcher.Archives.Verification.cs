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
        var games = Directory.CreateDirectory(Path.Combine(root, "games")).FullName;
        var install = Directory.CreateDirectory(Path.Combine(games, "Fixture")).FullName;
        var archives = Directory.CreateDirectory(Path.Combine(root, "archives")).FullName;
        var executable = Path.Combine(install, "fixture.exe");
        var payload = "fixture executable"u8.ToArray();
        File.WriteAllBytes(executable, payload);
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
        _library.Preferences.ArchiveDirectory = archives;
        _library.Preferences.ArchiveAlgorithm = ArchiveAlgorithm.ZStandard;
        _library.Preferences.ArchiveEffort = ArchiveEffort.Fast;
        _library.Preferences.ArchiveInPlace = true;
        var outside = ShowArchiveOptions(game, install, hasManagedMods: true);
        UpdateLayout();
        var outsideDialog = ActiveModDialog!;
        var outsideToggle = ArchiveToggle(outsideDialog);
        var outsideFolder = ArchiveButton(outsideDialog, "Choose archive folder");
        Require(outsideToggle.IsChecked == true && outsideFolder.IsVisible && !outsideFolder.IsEnabled &&
            outsideFolder.Content is TextBlock { Text: var fullPath } && fullPath == games &&
            Equals(ToolTip.GetTip(outsideFolder), games) && ToolTip.GetShowOnDisabled(outsideFolder) &&
            outsideDialog.Body.Children.OfType<CheckBox>().All(choice => choice.IsChecked != true),
            "The options did not show the full in-place path or default to keeping existing mods.");
        var destinationHeight = outsideFolder.Bounds.Height;
        var dialogHeight = outsideDialog.Bounds.Height;
        outsideToggle.IsChecked = false;
        UpdateLayout();
        Require(outsideFolder.IsVisible && outsideFolder.IsEnabled && Equals(ToolTip.GetTip(outsideFolder), archives),
            "Turning off in-place archiving did not return to the configured folder.");
        Require(outsideFolder.Bounds.Height == destinationHeight && outsideDialog.Bounds.Height == dialogHeight,
            "Changing the archive destination shifted the dialog layout.");
        outsideFolder.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await AcceptArchivePicker("Choose where to store the archive");
        await WaitFor(() => ActiveModDialog == outsideDialog, "The destination picker did not return to Archive.");
        ArchiveSubmit(outsideDialog, "Archive");
        Require(await outside == new ArchiveOptions(archives, ArchiveAlgorithm.ZStandard, ArchiveEffort.Fast, false, false) &&
            _library.Preferences.ArchiveInPlace, "The destination override changed the global archive defaults.");
        _library.Preferences.ArchiveInPlace = false;

        Navigate(Page.Storage);
        var ownerDefault = await ArchiveOwnerToggle();
        Require(ownerDefault.IsChecked == false, "The owner default was enabled on an existing profile.");
        ownerDefault.IsChecked = true;
        Require(_store.Load().Preferences.ArchiveUseCurrentOwner, "Storage did not save the owner default.");
        var overrideWork = ShowArchiveOptions(game, install, hasManagedMods: false);
        var overrideDialog = ActiveModDialog!;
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
        var inPlace = ArchiveToggle(options);
        var destination = ArchiveButton(options, "Choose archive folder");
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
            Require(destination.Bounds.Height == chooserHeight,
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
            _library.Preferences.ArchiveEffort == ArchiveEffort.Fast && !_library.Preferences.ArchiveInPlace,
            "The actual archive did not use the per-game overrides independently of Storage.");
        Require(game.Archive == record && _store.Load().Games.Single(item => item.Id == game.Id).Archive == record &&
            !Directory.Exists(install) && File.Exists(record.File) && game.CollectionIds.SequenceEqual(sample.CollectionIds),
            "The archive did not replace the installed files and persist the same library entry.");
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
            PageBody.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == expectedSizes).BringIntoView();
            await Task.Delay(40);
            Capture(Path.Combine(root, $"archived-games-{size.Width}.png"));

            SelectGame(game);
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
        var restore = ArchiveButton(PageBody, $"Restore {game.Title}");
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => ActiveModDialog != null, "The archive confirmation did not open.");
        Require(ActiveModDialog!.Body.Children.OfType<TextBlock>().Any(label =>
            label.Text?.Contains("Windows will assign your account as owner", StringComparison.Ordinal) == true),
            "Restore did not remind the user of the recorded ownership choice.");
        Capture(Path.Combine(root, "restore-confirm.png"));
        ArchiveSubmit(ActiveModDialog!, "Restore");
        await WaitFor(() => game.Archive == null && !_archiveOperation, "Restore from Storage did not complete.");
        Require(File.ReadAllBytes(executable).SequenceEqual(payload) && !File.Exists(record.File) &&
            _store.Load().Games.Single(item => item.Id == game.Id).Archive == null,
            "Restore did not recover the executable or clean up the archive.");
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
        var cancel = ((Control)StatusFlyout.Content!).GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => Equals(button.Content, "Cancel"));
        if (cancel == null)
        {
            StatusFlyout.UpdateLayout();
            cancel = ((Control)StatusFlyout.Content!).GetVisualDescendants().OfType<Button>()
                .First(button => Equals(button.Content, "Cancel") && button.IsVisible);
        }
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

        await GameArchiveVerification.RunAsync(Path.Combine(root, "codecs"), CancellationToken.None);

        async Task AcceptArchivePicker(string name)
        {
            Button? choose = null;
            await WaitFor(() =>
            {
                var dialog = ActiveModDialog;
                if (dialog == null || AutomationProperties.GetName(dialog) != name) return false;
                choose = dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Use this folder"));
                return choose.IsEnabled;
            }, "The archive folder picker did not load the selected folder.");
            choose!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }

        async Task<ToggleSwitch> ArchiveOwnerToggle()
        {
            UpdateLayout();
            ToggleSwitch? setting = null;
            await WaitFor(() => (setting = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                .SingleOrDefault(toggle => AutomationProperties.GetName(toggle) == ArchiveOwnerLabel)) != null,
                "The archive owner default did not attach.");
            return setting!;
        }

        static CheckBox ArchiveOwnerChoice(ModalDialog dialog) => dialog.Body.Children.OfType<CheckBox>()
            .Single(choice => Equals(choice.Content, ArchiveOwnerLabel));

        static Button ArchiveButton(Control surface, string name) => surface.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == name);

        static ToggleSwitch ArchiveToggle(ModalDialog dialog) => dialog.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == "Archive in place");

        static void ArchiveSubmit(ModalDialog dialog, string action) => dialog.Footer.Children.OfType<Button>()
            .Single(button => Equals(button.Content, action)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private async Task VerifyOperationsFlyout(string root)
    {
        var previous = _page;
        ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations);
        Require(IsFooterFlyoutOpen(OpenOperations) && _page == previous && !DialogHost.HasModal,
            "Opening Operations changed or blocked the current page.");
        ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations);
        Require(!IsFooterFlyoutOpen(OpenOperations), "Pressing Operations again did not dismiss the fly-out.");
        ToggleFooterFlyout(OpenOperations, "Operations", BuildOperations);
        HandleKeys(this, new KeyEventArgs { Key = Key.Escape });
        Require(!IsFooterFlyoutOpen(OpenOperations), "Escape did not dismiss the Operations fly-out.");
        await VerifyFooterSlide(root);
        var canceled = false;
        var operation = BeginFooterOperation("Archiving game", "Progress fixture", "Compressing files…", () => canceled = true);
        operation.Progress = 42;
        UpdateOperationRow(operation);
        Require(FormatOperationEstimate(42, TimeSpan.FromSeconds(30)).Contains("42 s left", StringComparison.Ordinal),
            "The Operations ETA did not use elapsed time and progress.");
        await WaitFor(() => _footerOperationRows[operation].Estimate.Text?.Contains(" s left", StringComparison.Ordinal) == true,
            "The active operation did not replace its estimating state with a countdown.");
        foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            var size = FitVerificationWindow(requested.Item1, requested.Item2);
            (Width, Height) = size;
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 3 && StatusFlyout.Bounds.Width > 0,
                "Operations did not fit the window.");
            Capture(Path.Combine(root, $"operations-{size.Width}.png"));
        }
        _footerOperationRows[operation].Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(canceled && !operation.CanCancel, "Operations did not forward Cancel to its owner.");
        FinishFooterOperation(operation, "Game archiving canceled.");
        CloseFooterFlyout();
        _footerOperations.Clear();
    }

    private async Task VerifyFooterSlide(string root)
    {
        var previousMotion = _motion;
        try
        {
            _motion = true;
            OpenFooterFlyout(OpenOperations, "Operations", BuildOperations);
            Require(IsFooterFlyoutOpen(OpenOperations) && Offset() > 0,
                "Operations did not begin below its resting position.");
            await WaitFor(() => Offset() == 0 && StatusFlyout.Opacity == 1,
                "Operations did not finish sliding into view.");
            CloseFooterFlyout();
            Require(_footerPopup.IsOpen && !IsFooterFlyoutOpen(OpenOperations) && !StatusFlyout.IsHitTestVisible,
                "The footer popup closed before its exit animation or could still take input.");
            await WaitFor(() => Offset() > 0 && Offset() < FooterFlyoutSlide && StatusFlyout.Opacity < 1,
                "Operations did not slide out before closing.");
            Capture(Path.Combine(root, "operations-slide-out.png"));
            OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
            await WaitFor(() => IsFooterFlyoutOpen(OpenNotifications) && Offset() == 0 && StatusFlyout.Opacity == 1,
                "Switching to Notifications during an exit did not reverse the motion.");
            _footerPopup.Popup.Close();
            Require(_footerPopup.IsOpen && !IsFooterFlyoutOpen(OpenNotifications),
                "The popup did not animate its light-dismiss close.");
            await WaitFor(() => !_footerPopup.IsOpen, "The exit animation did not close the host.");

            _motion = false;
            OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
            Require(IsFooterFlyoutOpen(OpenNotifications) && Offset() == 0 && StatusFlyout.Opacity == 1,
                "Reduce Motion did not open Notifications immediately.");
            CloseFooterFlyout();
            Require(!_footerPopup.IsOpen, "Reduce Motion did not close Notifications immediately.");
        }
        finally
        {
            DismissFooterFlyout();
            _motion = previousMotion;
        }

        double Offset() => StatusFlyout.RenderTransform?.Value.M32 ?? 0;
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
