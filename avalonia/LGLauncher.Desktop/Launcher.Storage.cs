using System.Diagnostics;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private readonly ArtworkOptimizer _artworkOptimizer;
    private readonly GameAssetCleanup _assetCleanup;
    private readonly SemaphoreSlim _optimizationWorker = new(1);
    private CancellationTokenSource? _optimizationLifetime;
    private volatile Channel<string>? _fetchedArtwork;
    private bool _deletingOptimizedArtwork;
    private event Action? StorageChanged;

    private readonly Dictionary<string, StorageWatch> _storageWatches = new(StringComparer.OrdinalIgnoreCase);
    private StorageBars? _storageBars;
    private int _storageRefreshPending;

    private sealed record StorageBars(LibraryDirectory[] Libraries, ProfileStorage.GamePaths[] Games,
        ProfileStorage?[] Volumes, long[] Versions, long ProfileVersion);

    private sealed class StorageWatch : IDisposable
    {
        private readonly FileSystemWatcher _watcher;
        private long _version;
        public long Version => Interlocked.Read(ref _version);
        public bool Failed { get; private set; }

        public StorageWatch(string path, Action changed)
        {
            _watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.Attributes
            };
            _watcher.Created += Invalidate;
            _watcher.Deleted += Invalidate;
            _watcher.Changed += Invalidate;
            _watcher.Renamed += Invalidate;
            _watcher.Error += (_, _) =>
            {
                Failed = true;
                Interlocked.Increment(ref _version);
                changed();
            };
            try { _watcher.EnableRaisingEvents = true; }
            catch
            {
                _watcher.Dispose();
                throw;
            }

            void Invalidate(object sender, FileSystemEventArgs args)
            {
                Interlocked.Increment(ref _version);
                changed();
            }
        }

        public void Dispose() => _watcher.Dispose();
    }

    private void StorageFilesChanged()
    {
        if (Interlocked.Exchange(ref _storageRefreshPending, 1) != 0) return;
        Dispatcher.UIThread.Post(() => DispatcherTimer.RunOnce(() =>
        {
            Interlocked.Exchange(ref _storageRefreshPending, 0);
            if (!_closed && _page == Page.Storage) StorageChanged?.Invoke();
        }, TimeSpan.FromMilliseconds(750)));
    }

    private void StopStorageWatches()
    {
        foreach (var watch in _storageWatches.Values) watch.Dispose();
        _storageWatches.Clear();
        _storageBars = null;
    }

    private async Task WatchStorage(string profile, LibraryDirectory[] libraries, CancellationToken token)
    {
        var paths = libraries.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (libraries.Any(entry => !entry.IsArchive)) paths.Add(profile);
        foreach (var (path, watch) in _storageWatches.ToArray())
        {
            if (paths.Contains(path) && !watch.Failed) continue;
            watch.Dispose();
            _storageWatches.Remove(path);
            _storageBars = null;
        }
        foreach (var path in paths)
        {
            if (_storageWatches.ContainsKey(path)) continue;
            try
            {
                var watch = await Task.Run(() => new StorageWatch(path, StorageFilesChanged), token);
                if (token.IsCancellationRequested || _closed)
                {
                    watch.Dispose();
                    token.ThrowIfCancellationRequested();
                    return;
                }
                _storageWatches.Add(path, watch);
                _storageBars = null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
                NotSupportedException or System.ComponentModel.Win32Exception)
            {
                // Offline or unwatched directories always use a fresh measurement.
            }
        }
    }

    private long StorageVersion(string path) =>
        _storageWatches.TryGetValue(path, out var watch) && !watch.Failed ? watch.Version : -1;

    private void OnFetchedArtwork(string path)
    {
        OnDepthSourceChanged(path);
        if (_fetchedArtwork?.Writer.TryWrite(path) != true)
            Dispatcher.UIThread.Post(() => StorageChanged?.Invoke());
    }

    private void OnDepthSourceChanged(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (folder == _store.ArtworkDirectory || folder == Path.Combine(_store.ArtworkDirectory, "backdrops"))
            Dispatcher.UIThread.Post(() => { if (!_closed) _ = _assetCleanup.Schedule(); });
    }

    private void UpdateArtworkOptimization()
    {
        _assetCleanup.SetPaused(_closed || _playing.Count != 0);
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
        var settings = _library.Preferences.ArtworkEncodings?.ToArray();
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
                                _artworkOptimizer.Process(path, token, settings);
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
            _ = _assetCleanup.Schedule();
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

    private Control BuildLibraryDirectorySettings(LibraryDirectory entry, ProfileStorage? usage)
    {
        var archive = entry.IsArchive;
        var type = archive ? "Archive library" : "Game library";
        var panel = new StackPanel { Spacing = 9 };
        var heading = Label(type + "  ·");
        heading.FontWeight = FontWeight.SemiBold;
        heading.VerticalAlignment = VerticalAlignment.Center;
        var path = ActionButton("", () => _ = ChangeLibraryPath(entry));
        path.HorizontalAlignment = HorizontalAlignment.Stretch;
        SetArchiveFolderLabel(path, entry.Path, archive ? "Choose archive library directory" : "Choose game library directory");
        var manage = ActionButton("Manage", () => _ = EditLibrary(archive, entry));
        AutomationProperties.SetName(manage, $"Manage {entry.Nickname ?? entry.Path}");
        var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(path, 1);
        Grid.SetColumn(manage, 2);
        row.Children.Add(heading);
        row.Children.Add(path);
        row.Children.Add(manage);
        var isDefault = _library.Libraries.First(item => item.IsArchive == archive) == entry;
        var showDefault = isDefault && _library.Libraries.Count(item => item.IsArchive == archive) > 1;
        if (entry.Nickname != null || showDefault)
        {
            var title = entry.Nickname ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(entry.Path));
            if (string.IsNullOrEmpty(title)) title = entry.Path;
            panel.Children.Add(Label(showDefault ? $"{title} · Default" : title, muted: true));
        }
        panel.Children.Add(row);
        if (usage == null)
            panel.Children.Add(Label("Directory unavailable. Check the drive or choose another folder.", muted: true));
        else if (archive)
            AddVolumeUsage(panel, "StorageArchiveVolumeBar", usage.Free,
            [
                ("Game archives", usage.Archives, "LG.Warning"),
                ("Other", usage.Other, "LG.Neutral"),
                ("Free space", usage.Free, "LG.Line")
            ], usage.IsPartial, entry.Path);
        else
            AddVolumeUsage(panel, usage, entry.Path);
        return panel;
    }

    private async Task ChangeLibraryPath(LibraryDirectory entry)
    {
        var title = entry.IsArchive ? "Choose archive library directory" : "Choose game library directory";
        if (await PickLocalPath(title, entry.Path) is not { } path) return;
        if (TrySaveLibrary(entry, entry with { Path = path }, false) is { } error)
            await Notice("Cannot change directory", error);
    }

    private string? TrySaveLibrary(LibraryDirectory? previous, LibraryDirectory next, bool makeDefault)
    {
        var entries = _library.Libraries.ToList();
        var index = previous == null ? entries.Count : entries.IndexOf(previous);
        if (index < 0) return "This library has changed. Open it again.";
        if (previous == null || previous.Path != next.Path)
        {
            try
            {
                if (!Directory.Exists(next.Path)) return "Choose an available folder.";
                if (entries.Any(item => item != previous && item.IsArchive == next.IsArchive &&
                    GameArchiveFiles.Contains(item.Path, next.Path) && GameArchiveFiles.Contains(next.Path, item.Path)))
                    return "This folder is already registered as that type of library.";
                if (next.IsArchive)
                {
                    GameArchiveFiles.CheckAncestors(next.Path);
                    if (GameArchiveFiles.Contains(ArchiveProfile, next.Path))
                        return "Choose an archive directory outside the launcher profile.";
                }
            }
            catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { return error.Message; }
        }
        if (previous != null) entries.RemoveAt(index);
        entries.Insert(makeDefault ? 0 : index, next);
        return SaveLibraries(entries) ? null : "The library could not be saved.";
    }

    private async Task EditLibrary(bool archive, LibraryDirectory? entry = null, string? initialPath = null)
    {
        var type = archive ? "archive library" : "game library";
        var dialog = new ModalDialog((entry == null ? "Add " : "Manage ") + type, 480);
        var nickname = ModalTextField(entry?.Nickname, "Library nickname");
        nickname.MaxLength = 64;
        var selected = entry?.Path ?? initialPath;
        var choose = ActionButton("", null);
        choose.HorizontalAlignment = HorizontalAlignment.Stretch;
        var field = archive ? "Archive library directory" : "Game library directory";
        SetArchiveFolderLabel(choose, selected, field);
        Field(dialog.Body, field, choose);
        Field(dialog.Body, "Nickname (optional)", nickname);
        var primary = DialogToggle("Use as default", out var primaryRow);
        if (_library.Libraries.FirstOrDefault(item => item.IsArchive == archive) is { } first && first != entry)
            dialog.Body.Children.Add(primaryRow);
        dialog.Body.Children.Add(Label(archive
            ? "Choose this folder when archiving or moving games. Existing archives stay in their current locations."
            : "New games appear in Discoveries automatically. Changing the folder leaves existing games in place.", muted: true));
        var warning = Label("");
        warning.IsVisible = false;
        warning.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Error"));
        dialog.Body.Children.Add(warning);
        if (entry != null)
            dialog.Footer.Children.Add(ActionButton("Remove", () => _ = Remove(), "destructive"));
        var save = DialogActions(dialog, entry == null ? "Add library" : "Save changes", Accept);
        Click(choose, () => _ = Choose());
        save.IsEnabled = selected != null;
        dialog.InitialFocus = selected == null ? choose : nickname;
        await ShowModal(dialog);

        async Task Choose()
        {
            if (await PickLocalPath("Choose " + type + " directory", selected) is not { } path) return;
            selected = path;
            SetArchiveFolderLabel(choose, path, field);
            warning.IsVisible = false;
            save.IsEnabled = true;
        }

        void Accept()
        {
            if (selected == null) return;
            var name = nickname.Text?.Trim();
            var next = new LibraryDirectory(selected, string.IsNullOrWhiteSpace(name) ? null : name, archive);
            var error = TrySaveLibrary(entry, next, primary.IsChecked == true);
            if (error == null) dialog.Close(true);
            else
            {
                warning.Text = error;
                warning.IsVisible = true;
            }
        }

        async Task Remove()
        {
            if (entry == null || !await Confirm("Remove library?",
                $"Stop tracking {entry.Path}? All files, saved games and archive records will be kept.", "Remove", destructive: true)) return;
            if (SaveLibraries(_library.Libraries.Where(item => item != entry).ToList())) dialog.Close(true);
            else
            {
                warning.Text = "The library could not be removed.";
                warning.IsVisible = true;
            }
        }
    }

    private async Task ConfigureArtworkOptimization()
    {
        var prefs = _library.Preferences;
        var dialog = new ModalDialog("Optimize fetched artwork", 670);
        var rows = new List<Func<ArtworkEncoding?>>();
        dialog.Body.Children.Add(Label("Choose a maximum size for each image type. Smaller images keep their dimensions. Only files that save space replace the cached copy.", muted: true));
        dialog.Body.Children.Add(Row(Label("Artwork"), Label("Format"), Label("Quality"), Label("Resolution")));
        foreach (var type in ArtworkOptimizer.Types)
        {
            var current = type.Settings(prefs.ArtworkEncodings);
            var quality = new NumericUpDown
            {
                Value = current.Quality, Minimum = 1, Maximum = 100, Increment = 1, FormatString = "0",
                Classes = { "lg-number" }, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(quality, type.Title + " quality");
            var lossless = Label("Lossless", muted: true);
            lossless.VerticalAlignment = VerticalAlignment.Center;
            var qualityCell = new Grid { Children = { quality, lossless } };
            var dimensions = Label("", muted: true);
            var format = BuildChoicePicker(type.Title + " format", ArtworkOptimizer.Formats, current.Format, value => value,
                value => { current = current with { Format = value }; Refresh(); return true; });
            var size = BuildChoicePicker(type.Title + " resolution", ArtworkOptimizer.Presets, current.Resolution,
                value => $"{value} · {SizeLabel(value)}",
                value => { current = current with { Resolution = value }; Refresh(); return true; }, currentLabel: value => value);
            var title = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { Label(type.Title), dimensions } };
            dialog.Body.Children.Add(Row(title, format, qualityCell, size));
            Refresh();
            rows.Add(() =>
            {
                if (current.Format == "PNG") return current;
                if (quality.Value is not { } value || value < 1 || value > 100 || value != decimal.Truncate(value)) return null;
                return current with { Quality = (int)value };
            });

            string SizeLabel(string preset)
            {
                var bounds = type.Bounds(preset);
                return $"{bounds.Width} × {bounds.Height} px";
            }

            void Refresh()
            {
                quality.IsVisible = current.Format != "PNG";
                lossless.IsVisible = !quality.IsVisible;
                dimensions.Text = SizeLabel(current.Resolution);
            }
        }
        dialog.Body.Children.Add(Label("PNG is lossless. JPEG skips transparent images. To recover detail from a previously reduced image, delete optimized artwork and let the launcher fetch it again.", muted: true));
        var warning = Label("");
        warning.IsVisible = false;
        warning.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Error"));
        dialog.Body.Children.Add(warning);
        DialogActions(dialog, "Save changes", () =>
        {
            var encodings = rows.Select(read => read()).OfType<ArtworkEncoding>().ToList();
            if (encodings.Count != rows.Count) warning.Text = "Use a whole number from 1 to 100 for quality.";
            else if (SavePreference(prefs.ArtworkEncodings, encodings, value => prefs.ArtworkEncodings = value, UpdateArtworkOptimization))
            {
                dialog.Close(true);
                return;
            }
            else warning.Text = "The artwork settings could not be saved.";
            warning.IsVisible = true;
        });
        await ShowModal(dialog);

        static Grid Row(params Control[] cells)
        {
            var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,120,112,140"), ColumnSpacing = 10 };
            for (var index = 0; index < cells.Length; index++)
            {
                Grid.SetColumn(cells[index], index);
                grid.Children.Add(cells[index]);
            }
            return grid;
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
                Section("Libraries", new StackPanel
                {
                    Spacing = 14,
                    Children =
                    {
                        usage,
                        Actions(ActionButton("Add game library", () => _ = EditLibrary(false)),
                            ActionButton("Add archive library", () => _ = EditLibrary(true)))
                    }
                }),
                BuildArchiveSettings(),
                BuildArchivedGamesSection(),
                Section("Artwork", new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        PreferenceToggle("Optimize fetched artwork", "Reduce the size of existing and newly downloaded Steam artwork. Custom imports keep their original files.",
                            prefs.OptimizeFetchedArtwork, value => prefs.OptimizeFetchedArtwork = value, UpdateArtworkOptimization,
                            settings: ModSymbolButton("Configure artwork optimization", "LG.Icon.Settings", () => _ = ConfigureArtworkOptimization())),
                        SettingsActionRow(savings, delete),
                        BuildSteamGridDbSetting()
                    }
                }),
                BuildRawgSettings()
            }
        };

        void ShowBars(LibraryDirectory[] libraries, ProfileStorage?[] volumes)
        {
            usage.Children.Clear();
            if (libraries.Length == 0)
                usage.Children.Add(Label("Add a game library to discover games or an archive library to store them.", muted: true));
            for (var i = 0; i < libraries.Length; i++)
            {
                if (i > 0)
                {
                    var divider = new Border { Height = 1 };
                    divider.Bind(Border.BackgroundProperty, this.GetResourceObservable("LG.Line"));
                    usage.Children.Add(divider);
                }
                usage.Children.Add(BuildLibraryDirectorySettings(libraries[i], volumes[i]));
            }
        }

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
                    var libraries = _library.Libraries.OrderBy(item => item.IsArchive).ToArray();
                    var previous = _storageBars;
                    if (previous != null && (!libraries.SequenceEqual(previous.Libraries) || !gamePaths.SequenceEqual(previous.Games)))
                        previous = null;
                    if (previous != null && usage.Children.Count == 1 && usage.Children[0] is TextBlock)
                        ShowBars(libraries, previous.Volumes);

                    await WatchStorage(profile, libraries, token);
                    if (!attached || token.IsCancellationRequested || requested) continue;
                    if (_storageBars != previous) previous = null;
                    var versions = libraries.Select(entry => StorageVersion(entry.Path)).ToArray();
                    var profileVersion = StorageVersion(profile);
                    var volumes = await Task.Run(() => libraries.Select((entry, index) =>
                    {
                        var unchanged = previous != null && versions[index] >= 0 && previous.Versions[index] == versions[index] &&
                            (entry.IsArchive || profileVersion >= 0 && previous.ProfileVersion == profileVersion);
                        return ProfileStorage.Measure(profile, entry, gamePaths, token, libraries: libraries,
                            cached: unchanged ? previous!.Volumes[index] : null);
                    }).ToArray(), token);
                    if (!attached || token.IsCancellationRequested || requested) continue;
                    _storageBars = new StorageBars(libraries, gamePaths, volumes, versions, profileVersion);
                    ShowBars(libraries, volumes);
                    var reduction = await Task.Run(() => _artworkOptimizer.Savings(), token);
                    if (!attached || token.IsCancellationRequested || requested) continue;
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

    private void AddVolumeUsage(StackPanel usage, ProfileStorage volume, string path)
    {
        AddVolumeUsage(usage, "StorageVolumeBar", volume.Free,
        [
            ("Installed games", volume.Installed, "LG.Accent"),
            ("Game archives", volume.Archives, "LG.Warning"),
            ("Game assets", volume.Assets, "LG.Success"),
            ("Other launcher data", volume.Launcher, "LG.Muted"),
            ("Other", volume.Other, "LG.Neutral"),
            ("Free space", volume.Free, "LG.Line")
        ], volume.IsPartial, path);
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
