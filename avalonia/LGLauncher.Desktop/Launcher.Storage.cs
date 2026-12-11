using System.Diagnostics;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private readonly ArtworkOptimizer _artworkOptimizer;
    private readonly SemaphoreSlim _optimizationWorker = new(1);
    private CancellationTokenSource? _optimizationLifetime;
    private volatile Channel<string>? _fetchedArtwork;
    private bool _deletingOptimizedArtwork;
    private event Action? StorageChanged;

    private void OnFetchedArtwork(string path)
    {
        if (_fetchedArtwork?.Writer.TryWrite(path) != true)
            Dispatcher.UIThread.Post(() => StorageChanged?.Invoke());
    }

    private void UpdateArtworkOptimization()
    {
        _fetchedArtwork = null;
        _optimizationLifetime?.Cancel();
        _optimizationLifetime = null;
        if (!_library.Preferences.OptimizeFetchedArtwork || _closed || _playing.Count != 0 || _deletingOptimizedArtwork) return;
        var queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        var lifetime = new CancellationTokenSource();
        _optimizationLifetime = lifetime;
        _fetchedArtwork = queue;
        _ = RunArtworkOptimization(queue.Reader, lifetime);
    }

    private async Task RunArtworkOptimization(ChannelReader<string> queue, CancellationTokenSource lifetime)
    {
        var token = lifetime.Token;
        try
        {
            await _optimizationWorker.WaitAsync(token);
            try
            {
                await Task.Run(async () =>
                {
                    var timer = Stopwatch.StartNew();
                    async Task ProcessAsync(string path)
                    {
                        const int maximumRetries = 3;
                        const int windowsAccessDenied = 5;
                        const int windowsSharingViolation = 32;
                        for (var attempt = 0; ; attempt++)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                _artworkOptimizer.Process(path, token);
                                break;
                            }
                            catch (Exception error) when (attempt < maximumRetries && OperatingSystem.IsWindows() &&
                                error is IOException or UnauthorizedAccessException &&
                                (error.HResult & 0xffff) is windowsAccessDenied or windowsSharingViolation)
                            {
                                // Windows can report access denied when a reader prevents replacing the destination.
                                await Task.Delay(TimeSpan.FromMilliseconds(500), token);
                            }
                            catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { break; }
                        }
                        if (timer.Elapsed < TimeSpan.FromSeconds(5)) return;
                        Dispatcher.UIThread.Post(() => StorageChanged?.Invoke());
                        timer.Restart();
                    }

                    foreach (var path in _artworkOptimizer.FetchedFiles()) await ProcessAsync(path);
                    do
                    {
                        while (queue.TryRead(out var path)) await ProcessAsync(path);
                        Dispatcher.UIThread.Post(() => StorageChanged?.Invoke());
                    } while (await queue.WaitToReadAsync(token));
                }, token);
            }
            finally { _optimizationWorker.Release(); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { }
        finally
        {
            if (_optimizationLifetime == lifetime)
            {
                _optimizationLifetime = null;
                _fetchedArtwork = null;
            }
            lifetime.Dispose();
        }
    }

    private async Task DeleteOptimizedArtwork()
    {
        if (_deletingOptimizedArtwork || !await Confirm("Delete optimized artwork?",
            "Remove the optimized Steam images from the cache. The launcher can download them again as you browse. Custom imports will be kept.",
            "Delete artwork", destructive: true) || _closed) return;
        _deletingOptimizedArtwork = true;
        UpdateArtworkOptimization();
        StorageChanged?.Invoke();
        try
        {
            await _optimizationWorker.WaitAsync();
            ArtworkOptimizer.Removal removed;
            try
            {
                removed = await Task.Run(_artworkOptimizer.DeleteOptimized);
            }
            finally
            {
                _optimizationWorker.Release();
            }

            if (_closed) return;
            await InvalidateDeletedArtwork(removed.Paths);
            if (_closed) return;
            Status(removed.IsPartial ? "Some optimized artwork could not be removed." :
                removed.Paths.Count > 0 ? "Deleted optimized artwork." : "There is no optimized artwork to delete.");
        }
        catch (Exception error) when (ArtworkOptimizer.IsFileError(error))
        {
            if (!_closed) Status("Could not delete optimized artwork.");
        }
        finally
        {
            _deletingOptimizedArtwork = false;
            UpdateArtworkOptimization();
            if (!_closed) StorageChanged?.Invoke();
        }
    }

    private async Task InvalidateDeletedArtwork(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var cards = new List<Task>();
        var icons = new HashSet<int>();
        foreach (var path in paths)
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(path), out var id)) continue;
            switch (Path.GetDirectoryName(Path.GetRelativePath(_store.ArtworkDirectory, path)))
            {
                case "":
                    if (_artworkSteamId == id) _artworkGame = null;
                    cards.Add(RefreshCardCache((id, false)));
                    break;
                case "portraits":
                    cards.Add(RefreshCardCache((id, true)));
                    break;
                case "backdrops":
                    if (_artworkSteamId == id) _artworkGame = null;
                    _attemptedBackdrops.Remove(id);
                    break;
                case "shelf-backdrops":
                    _unavailableShelfBackdrops.Remove(id);
                    break;
                case "logos":
                    _unavailableGameLogos.Remove(id);
                    var index = _recentGameLogos.FindIndex(entry => entry.Id == id);
                    if (index >= 0)
                    {
                        var picture = _recentGameLogos[index].Picture;
                        if (_presentedGameLogo == picture) ClearGameLogo();
                        _recentGameLogos.RemoveAt(index);
                        picture.Dispose();
                    }
                    break;
                case "icons":
                    icons.Add(id);
                    break;
            }
        }

        foreach (var game in _library.Games.Where(game => icons.Contains(game.SteamId)))
            InvalidateEntry(game);
        await Task.WhenAll(cards);
        if (!_closed && _page is Page.Home or Page.Collections or Page.Game) Render();
        else if (!_closed && icons.Count > 0) RenderSidebar();
    }

    private Control BuildLibraryDirectorySettings()
    {
        var directory = Label("", muted: true);
        var choose = ActionButton("Choose directory", null);
        AutomationProperties.SetName(choose, "Choose game library directory");
        var rescan = ActionButton("Rescan", RescanLibraryFolder, "quiet");
        AutomationProperties.SetAutomationId(rescan, "rescan-library-folder");
        var clear = ActionButton("Clear", null, "quiet");
        Click(choose, () => _ = ChooseDirectory());
        Click(clear, () =>
        {
            if (ChangeLibraryDirectory(null)) Refresh();
        });
        AutomationProperties.SetName(clear, "Clear game library directory");
        Refresh();
        return Section("Game library", new StackPanel
        {
            Spacing = 10,
            Children =
            {
                PreferenceRow("Game library directory", choose, "New games found here appear in Discoveries for review."),
                SettingsActionRow(directory, Actions(rescan, clear))
            }
        });

        async Task ChooseDirectory()
        {
            if (await PickLibraryDirectory() is { } selected && ChangeLibraryDirectory(selected)) Refresh();
        }

        void Refresh()
        {
            var selected = _library.Folder;
            directory.Text = selected ?? "No directory selected";
            ToolTip.SetTip(directory, selected);
            choose.Content = selected == null ? "Choose directory" : "Change directory";
            rescan.IsEnabled = clear.IsEnabled = selected != null;
        }
    }

    private Control BuildStorage()
    {
        var profile = Path.GetDirectoryName(_store.ArtworkDirectory)!;
        var usage = new StackPanel { Spacing = 16, Children = { Label("Measuring disk usage…", muted: true) } };
        var savings = Label("Measuring artwork savings…", muted: true);
        const string deleteTitle = "Delete optimized artwork";
        var delete = ModDeleteButton(deleteTitle, () => _ = DeleteOptimizedArtwork());
        delete.IsEnabled = false;
        var prefs = _library.Preferences;
        var page = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                Section("Profile volume", usage),
                BuildLibraryDirectorySettings(),
                BuildArchiveSettings(),
                BuildArchivedGamesSection(),
                Section("Artwork", new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        PreferenceToggle("Optimize fetched artwork", "Reduce the size of existing and newly downloaded Steam artwork. Custom imports keep their original files.",
                            prefs.OptimizeFetchedArtwork, value => prefs.OptimizeFetchedArtwork = value, UpdateArtworkOptimization),
                        SettingsActionRow(savings, delete),
                        BuildSteamGridDbSetting()
                    }
                })
            }
        };

        bool attached = false, requested = false;
        CancellationTokenSource? measurement = null;
        void RequestMeasurement()
        {
            requested = true;
            if (measurement == null && attached)
                _ = Refresh();
        }

        async Task Refresh()
        {
            using var lifetime = new CancellationTokenSource();
            measurement = lifetime;
            var token = lifetime.Token;
            try
            {
                while (attached && requested)
                {
                    requested = false;
                    var gamePaths = _library.Games.Select(game => new ProfileStorage.GamePaths(game.Path, game.Archive?.File,
                        game.Archive == null && game.SetupTransferId == null)).ToArray();
                    var libraryDirectory = _library.Folder;
                    var result = await Task.Run(() => (Volume: ProfileStorage.Measure(profile, libraryDirectory, gamePaths, token),
                        Savings: _artworkOptimizer.Savings()), token);
                    if (!attached || token.IsCancellationRequested)
                        return;
                    usage.Children.Clear();
                    var primary = new StackPanel { Spacing = 10 };
                    AddVolumeUsage(primary, result.Volume);
                    usage.Children.Add(primary);
                    foreach (var archiveVolume in result.Volume.ArchiveVolumes)
                        usage.Children.Add(BuildArchiveVolumeUsage(archiveVolume));
                    var reduction = result.Savings;
                    savings.Text = $"{FormatWebTransferSize(reduction.Reclaimed)} reclaimed · {reduction.Percent:0.#}% reduction";
                    ToolTip.SetTip(savings, $"{reduction.Reclaimed:N0} bytes saved across processed artwork currently in the cache.");
                    delete.IsEnabled = reduction.Reclaimed > 0 && !_deletingOptimizedArtwork;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (ArtworkOptimizer.IsFileError(error))
            {
                if (!attached) return;
                usage.Children.Clear();
                usage.Children.Add(Label("Disk usage is unavailable.", muted: true));
                savings.Text = "Artwork savings are unavailable.";
                delete.IsEnabled = false;
            }
            finally
            {
                measurement = null;
                if (attached && requested)
                    _ = Refresh();
            }
        }

        page.AttachedToVisualTree += (_, _) =>
        {
            attached = true;
            StorageChanged += RequestMeasurement;
            RequestMeasurement();
        };
        page.DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            StorageChanged -= RequestMeasurement;
            measurement?.Cancel();
        };
        return page;
    }

    private void AddVolumeUsage(StackPanel usage, ProfileStorage volume)
    {
        AddVolumeUsage(usage, "StorageVolumeBar", volume.Free,
        [
            ("Installed games", volume.Installed, "LG.Accent"),
            ("Game archives", volume.Archives, "LG.Warning"),
            ("Game assets", volume.Assets, "LG.Success"),
            ("Other launcher data", volume.Launcher, "LG.Muted"),
            ("Other", volume.Other, "LG.Neutral"),
            ("Free space", volume.Free, "LG.Line")
        ], volume.IsPartial);
    }

    private Control BuildArchiveVolumeUsage(ProfileStorage.ArchiveVolume volume)
    {
        var heading = Label($"Archive volume · {volume.Root}");
        heading.FontWeight = FontWeight.SemiBold;
        var usage = new StackPanel { Spacing = 10, Children = { heading } };
        AddVolumeUsage(usage, "StorageArchiveVolumeBar", volume.Free,
        [
            ("Game archives", volume.Archives, "LG.Warning"),
            ("Other", volume.Other, "LG.Neutral"),
            ("Free space", volume.Free, "LG.Line")
        ], volumeName: volume.Root);
        return usage;
    }

    private void AddVolumeUsage(StackPanel usage, string barName, long free, (string Name, long Bytes, string Brush)[] categories,
        bool isPartial = false, string? volumeName = null)
    {
        var bar = new Grid { Name = barName, Height = 14, ClipToBounds = true };
        var total = categories.Sum(category => category.Bytes);
        usage.Children.Add(Label($"{FormatWebTransferSize(total - free)} of {FormatWebTransferSize(total)} used"));
        if (isPartial)
            usage.Children.Add(Label("Scan limit reached. Some data may appear under Other.", muted: true));
        usage.Children.Add(new Border { CornerRadius = new CornerRadius(7), ClipToBounds = true, Child = bar });
        var labels = new List<string>();
        foreach (var (name, bytes, brush) in categories)
        {
            var value = FormatWebTransferSize(bytes);
            labels.Add($"{name} {value}");
            var segment = new Border();
            segment.Bind(Border.BackgroundProperty, this.GetResourceObservable(brush));
            Grid.SetColumn(segment, bar.ColumnDefinitions.Count);
            var weight = total == 0 ? 0 : (double)bytes / total;
            bar.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(weight, GridUnitType.Star)) { MinWidth = bytes > 0 ? 2 : 0 });
            bar.Children.Add(segment);

            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center };
            dot.Bind(Border.BackgroundProperty, this.GetResourceObservable(brush));
            var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"), ColumnSpacing = 8 };
            var label = Label(name);
            var amount = Label(value, muted: true);
            Grid.SetColumn(label, 1);
            Grid.SetColumn(amount, 2);
            row.Children.Add(dot);
            row.Children.Add(label);
            row.Children.Add(amount);
            ToolTip.SetTip(row, $"{bytes:N0} bytes");
            usage.Children.Add(row);
        }
        var description = string.Join(", ", labels);
        AutomationProperties.SetName(bar, volumeName == null ? description : $"{volumeName}, {description}");
    }
}
