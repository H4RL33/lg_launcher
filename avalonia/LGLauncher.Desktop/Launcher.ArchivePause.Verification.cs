using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task VerifyArchiveGameplayPause(string root)
    {
        var testRoot = Directory.CreateDirectory(Path.Combine(root, "gameplay-pause")).FullName;
        await VerifyArchiveStagingCheckpoints(testRoot);
        var install = Directory.CreateDirectory(Path.Combine(testRoot, "game")).FullName;
        var game = new Game { Title = "Gameplay pause fixture", Path = Path.Combine(install, "game.exe") };
        var record = new GameArchiveRecord
        {
            File = Path.Combine(testRoot, "game.looseyarchive"),
            InstallRoot = install,
            Algorithm = ArchiveAlgorithm.ZStandard
        };
        File.WriteAllText(game.Path, "gameplay pause test payload");
        _library.Games.Add(game);
        var preferences = _library.Preferences;
        var previous = preferences.PauseArchivesDuringGameplay;
        var size = (Width, Height);
        const string firstSession = "archive-pause-first-session";
        const string secondSession = "archive-pause-second-session";
        try
        {
            Navigate(Page.Storage);
            var setting = await PauseToggle();
            Require(!previous && setting.IsChecked == false, "Archive pausing did not default to off.");
            setting.IsChecked = true;
            Require(_store.Load().Preferences.PauseArchivesDuringGameplay, "The archive pause preference was not saved.");
            var narrow = FitVerificationWindow(730, 645);
            (Width, Height) = narrow;
            await WaitFor(() => Math.Abs(ClientSize.Width - narrow.Width) < 3, "The pause setting window did not resize.");
            UpdateLayout();
            if (setting.TranslatePoint(default, PageBody) is { } settingPosition)
                ContentScroll.Offset = new Vector(0, Math.Max(0, settingPosition.Y - ContentScroll.Viewport.Height / 2));
            await Task.Delay(150);
            Capture(Path.Combine(root, "archive-gameplay-setting-730.png"));

            _playing.Add(firstSession);
            _playing.Add(secondSession);
            var archive = RunGameArchive(game, record, restoring: false, removeMods: false, installation: null, ArchiveEffort.Fast);
            var operation = _footerOperations[0];
            await WaitFor(() => operation.IsPaused, "Archiving did not wait for games already running.");
            Require(!File.Exists(record.File) && File.Exists(game.Path) && !operation.Elapsed.IsRunning,
                "Archiving changed files or counted gameplay time while paused.");
            _playing.Remove(firstSession);
            ApplyGameplayArchivePreference();
            Require(operation.IsPaused && !archive.IsCompleted, "The first game exit resumed archiving while another was running.");

            foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
            {
                var fitted = FitVerificationWindow(requested.Item1, requested.Item2);
                (Width, Height) = fitted;
                setting.BringIntoView();
                await Task.Delay(110);
                UpdateLayout();
                Require(_footerOperationRows.TryGetValue(operation, out var row) && row.Stage.Text == "Paused during gameplay" &&
                    !row.Estimate.IsVisible && !row.Progress.IsIndeterminate && row.Cancel.IsEnabled,
                    "The paused operation still showed a running estimate or disabled cancellation.");
                Capture(Path.Combine(root, $"archive-gameplay-pause-{fitted.Width}.png"));
            }

            setting.IsChecked = false;
            await archive;
            Require(game.Archive is { } && File.Exists(record.File) && !File.Exists(game.Path),
                "Turning off the setting did not resume archiving.");
            setting = await PauseToggle();
            setting.IsChecked = true;
            var archived = game.Archive!;
            var restore = RunGameArchive(game, archived, restoring: true, removeMods: false, installation: null);
            operation = _footerOperations[0];
            await WaitFor(() => operation.IsPaused, "Restore did not wait for a running game.");
            _footerOperationRows[operation].Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await restore;
            Require(game.Archive == archived && File.Exists(archived.File) && !Directory.Exists(install),
                "Canceling a paused restore changed the archived game.");

            restore = RunGameArchive(game, archived, restoring: true, removeMods: false, installation: null);
            operation = _footerOperations[0];
            await WaitFor(() => operation.IsPaused, "The second restore did not pause.");
            _playing.Remove(secondSession);
            ApplyGameplayArchivePreference();
            await restore;
            Require(game.Archive == null && File.ReadAllText(game.Path) == "gameplay pause test payload" && !File.Exists(archived.File),
                "Restore did not finish after the last game closed.");
        }
        finally
        {
            _playing.Remove(firstSession);
            _playing.Remove(secondSession);
            preferences.PauseArchivesDuringGameplay = previous;
            ApplyGameplayArchivePreference();
            _library.Games.Remove(game);
            Save();
            (Width, Height) = size;
            Navigate(Page.Home);
        }

        async Task<ToggleSwitch> PauseToggle()
        {
            UpdateLayout();
            ToggleSwitch? setting = null;
            await WaitFor(() => (setting = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                .SingleOrDefault(toggle => AutomationProperties.GetName(toggle) == "Pause archives during gameplay")) != null,
                "The archive gameplay pause setting did not attach.");
            return setting!;
        }
    }

    private async Task VerifyArchiveStagingCheckpoints(string root)
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "copy-source")).FullName;
        var destination = Path.Combine(root, "copy-destination");
        var payload = new byte[1024 * 1024];
        Random.Shared.NextBytes(payload);
        var input = Path.Combine(source, "payload.bin");
        File.WriteAllBytes(input, payload);

        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkpoints = 0;
        long copiedBytes = 0;
        var copy = Task.Run(() => GameArchiveFiles.CopyDirectory(source, destination, CancellationToken.None, Checkpoint,
            reportBytes: count => copiedBytes += count));
        var output = Path.Combine(destination, "payload.bin");
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(new FileInfo(output).Length is > 0 and < 1024 * 1024 && !copy.IsCompleted,
                "Archive staging did not pause partway through copying a large file.");
        }
        finally { resume.SetResult(); }
        await copy;
        long hashedBytes = 0;
        var fingerprint = await GameArchiveFiles.SnapshotAsync(destination, CancellationToken.None, reportBytes: count => hashedBytes += count);
        Require(copiedBytes == payload.Length && hashedBytes == copiedBytes &&
            fingerprint == await GameArchiveFiles.SnapshotAsync(source, CancellationToken.None),
            "Move byte tracking changed the digest or skipped copied data.");
        Require(File.ReadAllBytes(output).SequenceEqual(payload), "A paused staging copy changed the file contents.");

        reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        checkpoints = 0;
        using var cancellation = new CancellationTokenSource();
        var snapshot = Task.Run(() => GameArchiveFiles.SnapshotAsync(source, cancellation.Token, Checkpoint));
        try
        {
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!snapshot.IsCompleted, "Archive staging did not pause partway through hashing a large file.");
        }
        finally { cancellation.Cancel(); }
        try
        {
            await snapshot;
            throw new InvalidOperationException("Canceling a paused staging fingerprint did not stop it.");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }

        Task Checkpoint(CancellationToken token)
        {
            // The directory and its file each have a checkpoint before the first data chunk.
            if (++checkpoints != 4) return Task.CompletedTask;
            reached.SetResult();
            return resume.Task.WaitAsync(token);
        }
    }
}
