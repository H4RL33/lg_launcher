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
        Require(!BuildGameMenu(game, PlacementMode.Pointer).Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Archive")),
            "Archive was offered before Storage was configured.");
        _library.Preferences.ArchiveDirectory = archives;
        _library.Preferences.ArchiveAlgorithm = ArchiveAlgorithm.ZStandard;
        _library.Preferences.ArchiveEffort = ArchiveEffort.Fast;
        Require(BuildGameMenu(game, PlacementMode.Pointer).Items.OfType<MenuItem>().Any(item =>
            Equals(item.Header, "Archive") && item.IsEnabled), "Archive was unavailable for a configured game.");

        var record = new GameArchiveRecord { File = Path.Combine(archives, "fixture.tar.zst"), InstallRoot = install };
        var archiveWork = RunGameArchive(game, record, restoring: false, removeMods: false, installation: null);
        Require(IsFooterFlyoutOpen(OpenOperations) && !DialogHost.HasModal && ActiveOperationCount.IsVisible,
            "Archiving did not start as a non-modal footer operation.");
        CloseFooterFlyout();
        await archiveWork;
        Require(game.Archive == record && _store.Load().Games.Single(item => item.Id == game.Id).Archive == record &&
            !Directory.Exists(install) && File.Exists(record.File) && game.CollectionIds.SequenceEqual(sample.CollectionIds),
            "The archive did not replace the installed files and persist the same library entry.");
        var backup = Directory.CreateDirectory(Path.Combine(root, "profile-backup")).FullName;
        File.Copy(Path.Combine(ArchiveProfile, "library.json.bak"), Path.Combine(backup, "library.json"));
        Require(new LibraryStore(backup).Load().Games.Single(item => item.Id == game.Id).Archive == record,
            "The recovery profile did not record that the game was archived.");

        foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            var size = FitVerificationWindow(requested.Item1, requested.Item2);
            (Width, Height) = size;
            Navigate(Page.Storage);
            await WaitFor(() => Math.Abs(ClientSize.Width - size.Item1) < 3, "The archive settings window did not resize.");
            Capture(Path.Combine(root, $"storage-{size.Width}.png"));

            SelectGame(game);
            await WaitFor(() => _detailsRequest == null && _artwork.Picture != null, "Archived detail artwork did not load.");
            Require(PlayActionLabel.Text == "Unarchive" && PlayGame.IsEnabled, "Archived game details did not offer Unarchive.");
            Require(IsGrayscale(_artwork.Picture!), "Archived detail artwork retained color.");
            Capture(Path.Combine(root, $"archived-details-{size.Width}.png"));

            Navigate(Page.Home);
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<LandscapeGameCard>().Any(card =>
                card.Title == game.Title && card.IsArchived && card.Artwork is Bitmap image && IsGrayscale(image)),
                "The archived landscape card did not render grayscale artwork.");
            Require(PageBody.GetVisualDescendants().OfType<GameCard>().Any(card => card.Title == game.Title && card.IsArchived),
                "The archived portrait did not expose its badge state.");
            Capture(Path.Combine(root, $"archived-home-{size.Width}.png"));

            var collection = _library.Collections.First(item => game.CollectionIds.Contains(item.Id));
            Navigate(Page.Collections, collection);
            await WaitFor(() => PageBody.GetVisualDescendants().OfType<GameCard>().Any(card =>
                card.Title == game.Title && card.IsArchived && card.Artwork is Bitmap image && IsGrayscale(image)),
                "The archived portrait did not render grayscale artwork.");
            Capture(Path.Combine(root, $"archived-portrait-{size.Width}.png"));
        }
        Capture(preview);

        Directory.CreateDirectory(install);
        var collision = Path.Combine(install, "occupied.txt");
        File.WriteAllText(collision, "keep me");
        try
        {
            await RunGameArchive(game, record, restoring: true, removeMods: false, installation: null);
            throw new InvalidOperationException("Unarchive accepted an occupied destination.");
        }
        catch (IOException)
        {
            Require(File.ReadAllText(collision) == "keep me" && File.Exists(record.File) && game.Archive == record,
                "The restore collision damaged the destination, archive or library record.");
        }
        File.Delete(collision);
        Directory.Delete(install);

        var confirming = ManageGameArchive(game);
        await WaitFor(() => ActiveModDialog != null, "The archive confirmation did not open.");
        Capture(Path.Combine(root, "unarchive-confirm.png"));
        ActiveModDialog!.Close(false);
        await confirming;
        await RunGameArchive(game, record, restoring: true, removeMods: false, installation: null);
        Require(File.ReadAllBytes(executable).SequenceEqual(payload) && !File.Exists(record.File) &&
            _store.Load().Games.Single(item => item.Id == game.Id).Archive == null,
            "Unarchive failed to restore the original executable or clean up the archive.");
        File.Copy(Path.Combine(ArchiveProfile, "library.json.bak"), Path.Combine(backup, "library.json"), overwrite: true);
        Require(new LibraryStore(backup).Load().Games.Single(item => item.Id == game.Id).Archive == null,
            "The recovery profile did not record that the game was restored.");

        var cancelledRecord = new GameArchiveRecord { File = Path.Combine(archives, "canceled.tar.zst"), InstallRoot = install };
        var canceledWork = RunGameArchive(game, cancelledRecord, restoring: false, removeMods: false, installation: null);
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
        await GameArchive.CreateAsync(install, "fixture.exe", recovery.ArchiveStage, ArchiveAlgorithm.ZStandard,
            ArchiveEffort.Fast, null, null, CancellationToken.None);
        recovery.Publish();
        var durable = GameArchiveTransaction.Read(ArchiveProfile, _modTransactions.GetArchiveInstallationPath);
        durable!.Reconcile(committed: false);
        Require(File.ReadAllBytes(executable).SequenceEqual(payload) && !File.Exists(stopped.File) &&
            GameArchiveTransaction.Read(ArchiveProfile, _modTransactions.GetArchiveInstallationPath) == null,
            "Recovery did not roll back an interrupted archive publication.");

        var recoveryArchive = new GameArchiveRecord { File = Path.Combine(archives, "recover-restore.tar.zst"), InstallRoot = install };
        await GameArchive.CreateAsync(install, "fixture.exe", recoveryArchive.File, ArchiveAlgorithm.ZStandard,
            ArchiveEffort.Fast, null, null, CancellationToken.None);
        Directory.Move(install, Path.Combine(games, "original-source"));
        var restoreJournal = new GameArchiveJournal(Guid.NewGuid(), game.Id, recoveryArchive, Restoring: true, ModId: null);
        var restore = GameArchiveTransaction.Begin(ArchiveProfile, restoreJournal, _modTransactions.GetArchiveInstallationPath);
        await GameArchive.ExtractAsync(recoveryArchive.File, restore.GameStage, null, null, CancellationToken.None);
        restore.Publish();
        var published = Path.Combine(games, "published-restore");
        Directory.Move(install, published);
        Directory.CreateDirectory(install);
        try
        {
            restore.Reconcile(committed: true);
            throw new InvalidOperationException("Restore cleanup accepted a replacement directory.");
        }
        catch (IOException)
        {
            Require(File.Exists(recoveryArchive.File), "Restore cleanup removed the archive for a replaced directory.");
        }
        Directory.Delete(install);
        Directory.Move(published, install);
        restore.Reconcile(committed: true);

        await GameArchiveVerification.RunAsync(Path.Combine(root, "codecs"), CancellationToken.None);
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
