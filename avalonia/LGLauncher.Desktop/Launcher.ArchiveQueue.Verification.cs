using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private async Task VerifyArchiveQueue(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "archive-queue")).FullName;
        var first = Create("Current archive");
        var second = Create("Waiting archive");
        var priority = Create("Priority archive");
        var canceled = Create("Canceled archive");
        var changed = Create("Changed archive");
        var games = new[] { first, second, priority, canceled, changed };
        var libraries = _library.Libraries.ToList();
        var jobs = new List<Task>();
        var started = new List<string>();
        var size = (Width, Height);
        var pause = _library.Preferences.PauseArchivesDuringGameplay;
        const string playing = "queue-fixture-gameplay";
        ArchiveActivityChanged += TrackStarted;
        try
        {
            _library.Preferences.PauseArchivesDuringGameplay = true;
            _playing.Add(playing);
            _library.Games.AddRange(games);
            jobs.Add(Enqueue(first));
            await WaitFor(() => _activeArchiveGameId == first.Id && _footerOperations.Any(operation =>
                operation.Target == first.Title && operation.IsPaused),
                "The active archive did not pause before exercising its queue.");

            jobs.Add(Enqueue(second));
            jobs.Add(Enqueue(priority));
            jobs.Add(Enqueue(canceled));
            jobs.Add(Enqueue(changed));
            Require(_archiveQueue.Select(item => item.Game).SequenceEqual(games.Skip(1)) &&
                !CanRequestGameArchive(second) && !CanRequestGameArchive(first),
                "Archive requests did not queue in order or allowed a duplicate.");

            var priorityRow = _footerOperationRows[_archiveQueue[1].Operation];
            Require(priorityRow.QueueHandle is { IsEnabled: true } && !priorityRow.Progress.IsVisible &&
                !priorityRow.Estimate.IsVisible, "A queued archive showed running progress or no reorder handle.");
            priorityRow.QueueHandle!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
            Require(_archiveQueue.Select(item => item.Game).SequenceEqual(new[] { priority, second, canceled, changed }),
                "Moving an archive up did not change queue priority.");

            var canceledOperation = _archiveQueue[2].Operation;
            _footerOperationRows[canceledOperation].Cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(canceledOperation.Finished && !IsGameArchiveQueued(canceled) && File.Exists(canceled.Path),
                "Canceling a queued archive changed the installation or left it queued.");

            var changedOperation = _archiveQueue[2].Operation;
            if (OperatingSystem.IsWindows())
            {
                var typical = FitVerificationWindow(1230, 800);
                (Width, Height) = typical;
                await WaitFor(() => Math.Abs(ClientSize.Width - typical.Width) < 3 && IsFooterFlyoutOpen(OpenOperations),
                    "The Operations queue did not reach the drag fixture size.");
                SettleFooterFlyoutMotion();
                UpdateLayout();
                var sourceGrip = _footerOperationRows[_archiveQueue[1].Operation].QueueHandle!;
                var destinationGrip = _footerOperationRows[changedOperation].QueueHandle!;
                var origin = this.PointToScreen(default);
                var from = sourceGrip.PointToScreen(new Point(sourceGrip.Bounds.Width / 2, sourceGrip.Bounds.Height / 2)) - origin;
                var to = destinationGrip.PointToScreen(new Point(destinationGrip.Bounds.Width / 2, destinationGrip.Bounds.Height / 2)) - origin;
                var window = TryGetPlatformHandle()!.Handle;
                var sourcePoint = new IntPtr((from.Y << 16) | (from.X & 0xffff));
                var targetPoint = new IntPtr((to.Y << 16) | (to.X & 0xffff));
                Require(PostMessage(window, 0x0200, IntPtr.Zero, sourcePoint) &&
                    PostMessage(window, 0x0201, new IntPtr(1), sourcePoint), "Could not press the archive queue grip.");
                await WaitFor(() => _archiveQueueDragActive, "The archive queue grip did not capture the pointer.");
                var lifted = _footerOperationRows[_archiveQueue[1].Operation].Surface;
                var displaced = _footerOperationRows[changedOperation].Surface;
                var previewPoint = new IntPtr((((from.Y + 9 * to.Y) / 10) << 16) | (to.X & 0xffff));
                Require(PostMessage(window, 0x0200, new IntPtr(1), previewPoint), "Could not drag the archive.");
                await WaitFor(() => lifted.ZIndex > 0 && lifted.RenderTransform?.Value.M32 > 0 &&
                    displaced.RenderTransform?.Value.M32 < 0, "The queued rows did not preview the move.");
                Require(_archiveQueue[1].Game == second && _archiveQueue[2].Game == changed,
                    "The queue order changed before drop.");
                await Task.Delay(170);
                Require(_footerOperationRows[changedOperation].Stage.Text == "Queued · 2 of 3", "The drag preview kept old positions.");
                Capture(Path.Combine(root, "archive-queue-drag.png"));
                Require(PostMessage(window, 0x0202, IntPtr.Zero, targetPoint), "Could not drop the queued archive.");
                await WaitFor(() => !_archiveQueueDragActive && _archiveQueue.Select(item => item.Game)
                    .SequenceEqual(new[] { priority, changed, second }), "Dragging the grip did not change queue priority.");
            }
            File.Delete(changed.Path);
            foreach (var requested in new[] { (730, 645), (1230, 800), (1600, 900) })
            {
                var fitted = FitVerificationWindow(requested.Item1, requested.Item2);
                (Width, Height) = fitted;
                await WaitFor(() => Math.Abs(ClientSize.Width - fitted.Width) < 3 && IsFooterFlyoutOpen(OpenOperations),
                    "The Operations queue did not fit the test window.");
                UpdateLayout();
                Capture(Path.Combine(root, $"archive-queue-{fitted.Width}.png"));
            }

            _playing.Add(priority.Id);
            _playing.Remove(playing);
            ApplyGameplayArchivePreference();
            // The active archive observes the gameplay policy. Resume it while the queued title keeps its own launch guard.
            _library.Preferences.PauseArchivesDuringGameplay = false;
            ApplyGameplayArchivePreference();
            await WaitFor(() => _archiveQueue.Count == 3 && _archiveQueue[0].Operation.Stage == "Waiting for the game to close…",
                "The next queued archive did not wait for its game to close.");
            Require(second.Archive == null && priority.Archive == null, "A later request skipped a playing game in the queue.");
            _playing.Remove(priority.Id);
            PumpArchiveQueue();
            await Task.WhenAll(jobs).WaitAsync(TimeSpan.FromSeconds(15));
            Require(started.SequenceEqual(new[] { first.Id, priority.Id, second.Id }) &&
                first.Archive != null && priority.Archive != null && second.Archive != null &&
                canceled.Archive == null && changed.Archive == null && changedOperation.Finished,
                "Archive queue did not honor priority, cancellation, and revalidation.");

            var installed = Directory.CreateDirectory(Path.Combine(root, "moved-games")).FullName;
            var cold = Directory.CreateDirectory(Path.Combine(root, "moved-archives")).FullName;
            _library.SetLibraries([new(directory), new(installed), new(cold, IsArchive: true)]);
            var source = GameMoveRoot(canceled);
            var original = first.Archive!;
            _webFileOperationsActive++;
            try
            {
                jobs.Add(EnqueueInstalledMove(canceled, source, new(installed, false)));
                jobs.Add(EnqueueArchiveMove(first, original, cold));
                jobs.Add(EnqueueArchiveMove(second, second.Archive!, cold));
                Require(_archiveQueue.Count == 3 && !CanQueueStorageJob(canceled) && !CanQueueStorageJob(first),
                    "Moves did not share the queue or allowed duplicate requests.");
                CancelQueuedArchive(second);
                Require(File.Exists(second.Archive!.File) && MoveQueuedArchive(_archiveQueue[1].Operation, 0),
                    "Canceling or reordering moves failed.");
                await Task.Delay(300);
                UpdateLayout();
                Capture(Path.Combine(root, "queued-moves.png"));
                jobs.Add(EnqueueArchiveMove(priority, priority.Archive!, cold));
                MoveQueuedArchive(_archiveQueue[2].Operation, 0);
                File.WriteAllText(Path.Combine(cold, Path.GetFileName(priority.Archive!.File)), "occupied");
            }
            finally
            {
                _webFileOperationsActive--;
            }
            PumpArchiveQueue();
            await Task.WhenAll(jobs).WaitAsync(TimeSpan.FromSeconds(15));
            Require(File.Exists(priority.Archive!.File) &&
                File.ReadAllText(Path.Combine(cold, Path.GetFileName(priority.Archive.File))) == "occupied",
                "A queued move overwrote an occupied destination or lost its source.");
            Require(Path.GetDirectoryName(first.Archive!.File) == cold && File.Exists(first.Archive.File) &&
                !File.Exists(original.File) && GameArchiveFiles.Contains(installed, canceled.Path) &&
                File.Exists(canceled.Path) && !Directory.Exists(source), "Queued archive and game moves did not finish.");
        }
        finally
        {
            ArchiveActivityChanged -= TrackStarted;
            foreach (var game in games) CancelQueuedArchive(game);
            _playing.Remove(playing);
            _playing.Remove(priority.Id);
            _library.Preferences.PauseArchivesDuringGameplay = pause;
            ApplyGameplayArchivePreference();
            await Task.WhenAll(jobs).WaitAsync(TimeSpan.FromSeconds(15));
            _library.SetLibraries(libraries);
            foreach (var game in games) _library.Games.Remove(game);
            Save();
            (Width, Height) = size;
            DismissFooterFlyout();
        }

        void TrackStarted()
        {
            if (_activeArchiveGameId is { } id && !started.Contains(id)) started.Add(id);
        }

        Game Create(string title)
        {
            var install = Directory.CreateDirectory(Path.Combine(directory, title)).FullName;
            var executable = Path.Combine(install, "Game.exe");
            File.WriteAllText(executable, title);
            return new Game { Title = title, Path = executable };
        }

        Task Enqueue(Game game) => EnqueueGameArchive(game, new GameArchiveRecord
        {
            File = Path.Combine(directory, $"{game.Title}.looseyarchive"),
            InstallRoot = Path.GetDirectoryName(game.Path)!,
            Algorithm = ArchiveAlgorithm.ZStandard
        }, removeMods: false, installation: null, ArchiveEffort.Fast, GameArchiveCompression.DefaultMemoryMiB);
    }
}
