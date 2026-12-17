using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LGLauncher.Components;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyArtworkOptimization(string preview)
    {
        var root = Path.GetDirectoryName(preview)!;
        VerifyArtworkDepth(root);
        (Width, Height) = (730, 520);
        Navigate(Page.Storage);
        UpdateLayout();
        var configure = PageBody.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == "Configure artwork optimization");
        configure.BringIntoView();
        await Task.Delay(100);
        UpdateLayout();
        CaptureControl(PageBody.GetVisualDescendants().OfType<HeaderedContentControl>().Single(section =>
            Equals(section.Header, "Artwork")), Path.Combine(root, "artwork-toggle.png"));
        configure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        var dialog = ActiveModDialog!;
        Button Picker(string name) => dialog.GetVisualDescendants().OfType<Button>().Single(button =>
            AutomationProperties.GetName(button) == name);
        await ChoosePreference(Picker("Backdrop artwork format"), "AVIF");
        await ChoosePreference(Picker("Portrait artwork format"), "WebP");
        await ChoosePreference(Picker("Backdrop artwork resolution"), "Smallest · 1280 × 720 px");
        dialog.GetVisualDescendants().OfType<NumericUpDown>().First().Value = 72;
        UpdateLayout();
        Capture(preview);
        dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Save changes"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !DialogHost.HasModal, "Could not save artwork optimization settings.");
        var prefs = _store.Load().Preferences;
        Require(!prefs.OptimizeFetchedArtwork && prefs.ArtworkEncodings.Count == ArtworkOptimizer.Types.Length &&
            prefs.ArtworkEncodings[0] == new ArtworkEncoding("backdrops", "AVIF", 72, "Smallest") &&
            prefs.ArtworkEncodings[1].Format == "WebP", "Per-image choices did not persist independently of the opt-in.");
        _library.Preferences.InterfaceScalePercent = 150;
        ApplyInterfaceScale();
        await Task.Delay(100);
        configure.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        var reopened = ActiveModDialog!;
        reopened.Body.Children.Last(control => control.IsVisible).BringIntoView();
        await Task.Delay(80);
        Capture(Path.Combine(root, "artwork-settings-150.png"));
        reopened.Close();
        await Task.Run(() => VerifyEncodingFormats(root));
        await Task.Run(() => VerifyAssetCleanup(Path.Combine(root, "media-lifetime")));
    }

    private static async Task VerifyAssetCleanup(string root)
    {
        var store = new LibraryStore(root);
        var optimizer = new ArtworkOptimizer(store.ArtworkDirectory, new object());
        var library = new Library();
        var game = new Game { CustomArtworkId = Guid.NewGuid().ToString("N"), ThemeMusicFile = Guid.NewGuid().ToString("N") + ".opus" };
        var shared = new Game { CustomArtworkId = Guid.NewGuid().ToString("N"), CustomLogoId = game.CustomArtworkId };
        library.Games.AddRange([game, shared]);
        var first = store.CustomArtworkPath(game.CustomArtworkId);
        var second = store.CustomArtworkPath(shared.CustomArtworkId);
        var music = store.ThemeMusicPath(game.ThemeMusicFile);
        Directory.CreateDirectory(Path.GetDirectoryName(first)!);
        Directory.CreateDirectory(Path.GetDirectoryName(music)!);
        using var picture = new SKBitmap(64, 64);
        picture.Erase(SKColors.Teal);
        using var encoded = picture.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = encoded.ToArray();
        File.WriteAllBytes(first, bytes);
        File.WriteAllBytes(second, bytes);
        File.WriteAllBytes(music, [1]);
        var unknown = Path.Combine(Path.GetDirectoryName(first)!, "personal.img");
        File.WriteAllBytes(unknown, [2]);
        var old = Path.Combine(store.ArtworkDirectory, "876.jpg");
        File.WriteAllBytes(old, bytes);
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddMinutes(-5));
        var depth = Path.Combine(store.ArtworkDirectory, "depth");
        var maps = Directory.CreateDirectory(Path.Combine(depth, "maps-v1")).FullName;
        var map = Path.Combine(maps, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) + ".depth");
        var size = ArtworkDepth.InputDimensions(64, 64);
        File.WriteAllBytes(map, new byte[size.Width * size.Height]);
        store.Save(library);
        var cleanup = new GameAssetCleanup(store, optimizer);
        await cleanup.Saved(store.Load());
        Require(File.Exists(map) && !File.Exists(old), "Restart discarded a live map or kept an unused Steam download.");
        using (var cached = await new ArtworkDepth(depth).LoadAsync(first, false, CancellationToken.None))
            Require(!Directory.EnumerateFiles(depth, "*.onnx").Any(), "A saved map required a model download.");
        var layers = Path.ChangeExtension(map, ArtworkDepthCache.Extension);
        Require(!File.Exists(layers), "Reconstruction ran without opt-in.");
        using (await new ArtworkDepth(depth).LoadAsync(first, false, CancellationToken.None, reconstruct: true))
            Require(File.Exists(layers), "Reconstructed artwork was not cached.");
        var saved = File.ReadAllBytes(layers);
        var stamp = DateTime.UtcNow.Date.AddDays(-1);
        File.SetLastWriteTimeUtc(layers, stamp);
        using (await new ArtworkDepth(depth).LoadAsync(second, true, CancellationToken.None, reconstruct: true))
            Require(File.GetLastWriteTimeUtc(layers) == stamp, "Archived artwork did not reuse the colour cache.");
        File.WriteAllBytes(layers, saved[..^1]);
        using (await new ArtworkDepth(depth).LoadAsync(first, false, CancellationToken.None, reconstruct: true))
            Require(File.ReadAllBytes(layers).SequenceEqual(saved), "A truncated layer cache was not rebuilt.");
        var changed = File.ReadAllBytes(map);
        changed[0] = 1;
        File.WriteAllBytes(map, changed);
        using (await new ArtworkDepth(depth).LoadAsync(first, false, CancellationToken.None, reconstruct: true))
            Require(!File.ReadAllBytes(layers).SequenceEqual(saved), "Reconstruction ignored a changed depth map.");
        game.CustomArtworkId = null;
        game.ThemeMusicFile = null;
        store.Save(library);
        await cleanup.Saved(library);
        Require(File.Exists(music) && File.Exists(first) && File.Exists(map) && File.Exists(layers),
            "Cleanup broke shared or recovery media.");
        shared.CustomLogoId = null;
        shared.CustomArtworkId = null;
        store.Save(library);
        await cleanup.Saved(library);
        Require(!File.Exists(music) && !File.Exists(map) && !File.Exists(layers) && File.Exists(first),
            "Cleanup missed retired audio or depth.");
        store.Save(library);
        await cleanup.Saved(library);
        Require(!File.Exists(first) && !File.Exists(second) && File.Exists(unknown), "Cleanup crossed managed filename boundaries.");
    }

    private static async Task VerifyEncodingFormats(string root)
    {
        var artwork = Path.Combine(root, "codec-fixture", "artwork");
        var optimizer = new ArtworkOptimizer(artwork, new object());
        var folder = Directory.CreateDirectory(Path.Combine(artwork, "icons")).FullName;
        using var bitmap = new SKBitmap(320, 240, SKColorType.Rgba8888, SKAlphaType.Opaque);
        bitmap.Erase(SKColors.CornflowerBlue);
        using var source = bitmap.Encode(SKEncodedImageFormat.Jpeg, 96);
        var id = 0;
        foreach (var format in ArtworkOptimizer.Formats)
        {
            var path = Path.Combine(folder, $"{++id}.jpg");
            File.WriteAllBytes(path, [.. source.ToArray(), .. new byte[16384]]);
            ArtworkEncoding[] settings = [new("icons", format, 73, "Smallest")];
            optimizer.Process(path, CancellationToken.None, settings);
            var bytes = File.ReadAllBytes(path);
            using var rendered = ReadBitmap(path, 256);
            Require(rendered.PixelSize == new PixelSize(128, 96) && CanDecodeSteamArtwork(path),
                $"{format} optimization failed to resize and display.");
            if (format == "AVIF")
            {
                Require(bytes.AsSpan(4, 8).SequenceEqual("ftypavif"u8), "The AVIF encoder did not produce an AVIF file.");
                var depth = Path.Combine(artwork, "depth");
                var maps = Directory.CreateDirectory(Path.Combine(depth, "maps-v1")).FullName;
                var size = ArtworkDepth.InputDimensions(128, 96);
                var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                File.WriteAllBytes(Path.Combine(maps, hash + ".depth"), new byte[size.Width * size.Height]);
                using var frame = await new ArtworkDepth(depth).LoadAsync(path, false, CancellationToken.None);
            }
            else
            {
                using var codec = SKCodec.Create(path);
                Require(string.Equals(codec.EncodedFormat.ToString(), format, StringComparison.OrdinalIgnoreCase),
                    $"The requested {format} encoder was not used.");
            }
            optimizer.Process(path, CancellationToken.None, settings);
            Require(bytes.SequenceEqual(File.ReadAllBytes(path)), "Unchanged settings recompressed the image.");
        }
    }

    internal async Task VerifyLibraries(string preview)
    {
        var root = Path.GetDirectoryName(preview)!;
        var games = Directory.CreateDirectory(Path.Combine(root, "Games")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(root, "Second library")).FullName;
        var archives = Directory.CreateDirectory(Path.Combine(root, "Game Archives")).FullName;
        var executable = Path.Combine(games, "Adventure.exe");
        var archive = Path.Combine(archives, "Adventure.looseyarchive");
        File.WriteAllBytes(executable, new byte[1536]);
        File.WriteAllBytes(archive, new byte[3072]);
        Require(_library.GameFolders.Single() == Program.DataDirectory, "Legacy folder migration failed.");
        _library.Games.Add(new Game { Title = "Installed fixture", Path = executable });
        _library.Games.Add(new Game
        {
            Title = "Archived fixture",
            Path = Path.Combine(games, "Archived.exe"),
            Archive = new GameArchiveRecord { File = archive, InstallRoot = Path.Combine(games, "Archived"), OriginalSize = 8192 }
        });
        (Width, Height) = (730, 645);
        await ChooseDirectory(games);
        await AddDirectory("archive", archives, "Cold storage");
        await WaitFor(() => Bars("StorageArchiveVolumeBar") == 1, "Missing archive breakdown.");
        VerifyStorageBars(1536, 3072);
        Navigate(Page.Settings);
        Navigate(Page.Storage);
        UpdateLayout();
        Require(Bars("StorageVolumeBar") == 1 && Bars("StorageArchiveVolumeBar") == 1,
            "Reopening Storage waited for a new disk measurement.");
        VerifyStorageBars(1536, 3072);
        File.WriteAllBytes(archive, new byte[4096]);
        await WaitFor(() => _storageBars?.Volumes.Last()?.Archives == 4096,
            "A resized archive did not invalidate its cached breakdown.");
        UpdateLayout();
        VerifyStorageBars(1536, 4096);
        ContentScroll.Offset = default;
        UpdateLayout();
        Capture(preview);
        var restore = ButtonNamed(PageBody, "Restore Archived fixture");
        var move = ButtonNamed(PageBody, "Move archive for Archived fixture");
        Require(restore.Content is SymbolIcon icon && Equals(icon.Data, this.FindResource("LG.Icon.Archive")) &&
            restore.Classes.Contains("primary") && Equals(ToolTip.GetTip(restore), "Restore Archived fixture") &&
            restore.Bounds.Size == move.Bounds.Size, "Restore did not match the size of Move or lost its accessible icon.");
        CaptureControl(PageBody.GetVisualDescendants().OfType<HeaderedContentControl>()
            .Single(section => Equals(section.Header, "Archived games")), Path.Combine(root, "archived-actions.png"));
        await AddDirectory("game", second, "Portable");
        await WaitFor(() => Bars("StorageVolumeBar") == 2, "The second game library did not get its own bar.");
        Require(_store.Load().GameFolders.SequenceEqual(new[] { games, second }) &&
            TrySaveLibrary(null, new LibraryDirectory(second), false) != null, "Duplicate game library accepted.");
        var firstDiscovery = Path.Combine(games, "New game.exe");
        var secondDiscovery = Path.Combine(second, "Another game.exe");
        File.WriteAllBytes(firstDiscovery, []);
        File.WriteAllBytes(secondDiscovery, []);
        await WaitFor(() => _discoveries.Any(item => item.Path == firstDiscovery) &&
            _discoveries.Any(item => item.Path == secondDiscovery), "Watchers did not scan both libraries.");

        _library.Preferences.InterfaceScalePercent = 150;
        ApplyInterfaceScale();
        await Task.Delay(120);
        var manage = ButtonNamed(PageBody, "Manage Portable");
        manage.BringIntoView();
        UpdateLayout();
        ClickFixture(manage);
        UpdateLayout();
        var edit = ActiveModDialog!;
        edit.GetVisualDescendants().OfType<TextBox>().Single().Text = "Travel";
        Capture(Path.Combine(root, "libraries-manage-150.png"));
        ClickFixture(edit.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Save changes")));
        await WaitFor(() => PageBody.GetVisualDescendants().OfType<Button>().Any(button =>
            AutomationProperties.GetName(button) == "Manage Travel"), "The nickname was not updated.");
        Require(_store.Load().Libraries.Any(item => item.Nickname == "Travel"), "The nickname was not saved.");
        ClickFixture(ButtonNamed(PageBody, "Manage Travel"));
        UpdateLayout();
        ClickFixture(ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Remove")));
        UpdateLayout();
        ClickFixture(ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Remove")));
        await WaitFor(() => _library.GameFolders.Count() == 1 && !_discoveries.Any(item => item.Path == secondDiscovery),
            "Removing a library left stale discoveries.");
        Require(File.Exists(secondDiscovery) && File.Exists(archive) && _store.Load().GameFolders.Single() == games,
            "Removing a library changed files or failed to save.");

        int Bars(string name) => PageBody.GetVisualDescendants().OfType<Grid>().Count(control => control.Name == name);
        static Button ButtonNamed(Control parent, string name) => parent.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == name);
        static void ClickFixture(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        async Task AddDirectory(string kind, string path, string nickname)
        {
            ClickFixture(PageBody.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, $"Add {kind} library")));
            UpdateLayout();
            var dialog = ActiveModDialog!;
            dialog.GetVisualDescendants().OfType<TextBox>().Single().Text = nickname;
            ClickFixture(ButtonNamed(dialog, kind == "game" ? "Game library directory" : "Archive library directory"));
            await PickFixtureDirectory(path);
            ClickFixture(dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Add library")));
            await WaitFor(() => !DialogHost.HasModal && _library.Libraries.Any(item => item.Path == path),
                $"The {kind} library was not added.");
        }
    }

    private static void VerifyInterruptedOptimization(string reports, byte[] original)
    {
        var artwork = Path.Combine(reports, "optimizer-interruption", "artwork");
        var logos = Directory.CreateDirectory(Path.Combine(artwork, "logos"));
        var path = Path.Combine(logos.FullName, "42.png");
        File.WriteAllBytes(path, original);
        var worker = new ArtworkOptimizer(artwork, new object());
        if (OperatingSystem.IsWindows())
        {
            // Allow decoding while preventing the final rename. The prepared receipt must not count.
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            try { worker.Process(path, CancellationToken.None); }
            catch (Exception error) when (ArtworkOptimizer.IsFileError(error)) { }
            Require(File.ReadAllBytes(path).SequenceEqual(original) && worker.Savings().Reclaimed == 0,
                "An interrupted replacement damaged the original or recorded unearned savings.");
        }

        var resumed = new ArtworkOptimizer(artwork, new object());
        resumed.Process(path, CancellationToken.None);
        var stored = File.ReadAllBytes(path);
        var compact = Path.Combine(logos.FullName, "43.png");
        File.WriteAllBytes(compact, stored);
        resumed.Process(compact, CancellationToken.None);
        var result = resumed.Savings();
        Require(stored.Length < original.Length && File.ReadAllBytes(compact).SequenceEqual(stored) &&
            result.Original == original.Length + stored.Length && result.Reclaimed == original.Length - stored.Length &&
            Math.Abs(result.Percent - 100d * (original.Length - stored.Length) / (original.Length + stored.Length)) < .001,
            "Restart did not recover the measured byte delta, percentage or an already-small image.");
        File.Delete(path);
        Require(resumed.Savings().Reclaimed == 0, "Removed cache files still contributed to savings.");
        File.WriteAllBytes(path, original);
        var deletion = resumed.DeleteOptimized();
        Require(!deletion.IsPartial && deletion.Paths.Count == 0 && File.ReadAllBytes(path).SequenceEqual(original) &&
            File.ReadAllBytes(compact).SequenceEqual(stored),
            "Deletion removed a newer Steam download with a stale receipt or an entry that was already small.");

        var shelf = Directory.CreateDirectory(Path.Combine(artwork, "shelf-backdrops"));
        var landscape = Path.Combine(shelf.FullName, "42.jpg");
        using var wide = new SKBitmap(1280, 720);
        wide.Erase(SKColors.CornflowerBlue);
        using var jpeg = wide.Encode(SKEncodedImageFormat.Jpeg, 100);
        File.WriteAllBytes(landscape, jpeg.ToArray());
        Require(resumed.FetchedFiles().Contains(landscape), "The fetched-artwork backlog omitted the shelf backdrop.");
        resumed.Process(landscape, CancellationToken.None);
        using var bounded = SKBitmap.Decode(landscape);
        Require(bounded.Width == 640 && bounded.Height == 360 && new FileInfo(landscape).Length < jpeg.Size,
            "Optimized shelf art did not use the shelf renderer's bounded landscape dimensions.");
    }

    private async Task VerifyStorage(string preview)
    {
        var reports = Path.GetDirectoryName(preview)!;
        var seedArtwork = _artworkOptimizer.FetchedFiles().ToDictionary(path => path, File.ReadAllBytes);
        var logos = Directory.CreateDirectory(Path.Combine(_store.ArtworkDirectory, "logos"));
        var path = Path.Combine(logos.FullName, "91000001.png");
        using var bitmap = new SKBitmap(16, 16);
        bitmap.Erase(SKColors.Transparent);
        bitmap.SetPixel(1, 1, new SKColor(32, 64, 96, 128));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var original = png.ToArray().Concat(new byte[4096]).ToArray();
        File.WriteAllBytes(path, original);
        VerifyInterruptedOptimization(reports, original);
        var custom = Path.Combine(Directory.CreateDirectory(Path.Combine(_store.ArtworkDirectory, "custom")).FullName, "91000001.img");
        File.WriteAllBytes(custom, original);
        var invalid = Path.Combine(logos.FullName, "91000002.png");
        File.WriteAllBytes(invalid, [1, 2, 3]);

        var previousSize = (Width, Height);
        var install = Directory.CreateDirectory(Path.Combine(reports, "storage-installed")).FullName;
        var executable = Path.Combine(install, "installed.exe");
        var archives = Directory.CreateDirectory(Path.Combine(reports, "Game Archives")).FullName;
        var archive = Path.Combine(archives, "storage-fixture.tar.zst");
        var previousLibraries = _library.Libraries;
        _library.SetLibraries([new(install), new(archives, IsArchive: true)]);
        const int installedBytes = 1536;
        const int archiveBytes = 3072;
        File.WriteAllBytes(executable, new byte[installedBytes]);
        File.WriteAllBytes(archive, new byte[archiveBytes]);
        var installedGame = new Game { Title = "Storage fixture install", Path = executable };
        var archivedGame = new Game
        {
            Title = "Storage fixture archive",
            Path = Path.Combine(reports, "storage-restored", "archived.exe"),
            Archive = new GameArchiveRecord { File = archive, InstallRoot = Path.Combine(reports, "storage-restored") }
        };
        _library.Games.AddRange([installedGame, archivedGame]);
        Navigate(Page.Storage);
        await WaitFor(() => PageBody.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "Free space"),
            "Storage did not finish measuring the libraries.");
        var toggle = PageBody.GetVisualDescendants().OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "Optimize fetched artwork");
        Require(toggle.IsChecked == false && File.ReadAllBytes(path).SequenceEqual(original),
            "An older profile started artwork optimization without consent.");
        var delete = PageBody.GetVisualDescendants().OfType<Button>().Single(control =>
            AutomationProperties.GetName(control) == "Delete optimized artwork");
        Require(!delete.IsEnabled && delete.Classes.Contains("lg") && delete.Classes.Contains("destructive") &&
            delete.Content is SymbolIcon icon && Equals(icon.Data, this.FindResource("LG.Icon.Delete")),
            "Storage did not offer a bordered symbolic delete button disabled without optimized artwork.");
        toggle.IsChecked = true;
        await WaitFor(() => new FileInfo(path).Length < original.Length, "Opt-in did not process the existing logo.");
        using var restored = SKBitmap.Decode(path);
        Require(restored.Width == 16 && restored.GetPixel(0, 0).Alpha == 0 && restored.GetPixel(1, 1).Alpha == 128 &&
            File.ReadAllBytes(custom).SequenceEqual(original) && File.ReadAllBytes(invalid).SequenceEqual(new byte[] { 1, 2, 3 }),
            "Optimizing changed logo transparency, a custom import, or an unreadable original.");
        var optimized = File.ReadAllBytes(path);
        toggle.IsChecked = false;
        toggle.IsChecked = true;
        var next = Path.Combine(logos.FullName, "91000003.png");
        File.WriteAllBytes(next, original);
        OnFetchedArtwork(next);
        await WaitFor(() => new FileInfo(next).Length < original.Length, "Newly fetched artwork was not processed.");
        if (OperatingSystem.IsWindows()) await VerifyLockedArtworkRetry(logos, original);
        var savings = _artworkOptimizer.Savings();
        Require(File.ReadAllBytes(path).SequenceEqual(optimized) && savings.Reclaimed >= 2 * (original.Length - optimized.Length)
            && savings.Percent is > 0 and <= 100 && _store.Load().Preferences.OptimizeFetchedArtwork,
            "Resuming optimization changed an existing result or lost measured savings.");
        await WaitFor(() => delete.IsEnabled, "Storage did not enable deletion once Steam artwork was optimized.");
        await CaptureStorageLayouts(reports, installedBytes, archiveBytes);
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(ActiveModDialog is { } cancel && AutomationProperties.GetName(cancel) == "Delete optimized artwork?",
            "Deleting optimized artwork did not open a confirmation.");
        Capture(Path.Combine(reports, "storage-artwork-delete-confirm.png"));
        ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Cancel"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => ActiveModDialog == null, "Cancelling optimized artwork deletion did not close the prompt.");
        Require(File.ReadAllBytes(path).SequenceEqual(optimized), "Cancelling removed optimized artwork.");
        delete.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Delete artwork"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !File.Exists(path) && !File.Exists(next) && !delete.IsEnabled &&
            _artworkOptimizer.Savings().Reclaimed == 0, "Deleting optimized artwork did not remove the cached files and savings.");
        Require(File.ReadAllBytes(custom).SequenceEqual(original) && File.ReadAllBytes(invalid).SequenceEqual(new byte[] { 1, 2, 3 }) &&
            _store.Load().Preferences.OptimizeFetchedArtwork, "Deleting optimized artwork changed an import, unprocessed artwork, or the opt-in.");
        Capture(Path.Combine(reports, "storage-artwork-deleted.png"));
        File.WriteAllBytes(path, original);
        OnFetchedArtwork(path);
        await WaitFor(() => new FileInfo(path).Length < original.Length, "The optimizer did not accept artwork fetched after deletion.");
        _library.Games.Remove(installedGame);
        _library.Games.Remove(archivedGame);
        _library.SetLibraries(previousLibraries);
        toggle.IsChecked = false;
        await _optimizationWorker.WaitAsync();
        try
        {
            // Restore the supplied Steam samples that later migration checks use offline.
            foreach (var entry in seedArtwork)
                File.WriteAllBytes(entry.Key, entry.Value);
        }
        finally
        {
            _optimizationWorker.Release();
        }
        (Width, Height) = previousSize;
        Navigate(Page.Home);
    }

    private void VerifyStorageBars(int installedBytes, int archiveBytes)
    {
        var bars = PageBody.GetVisualDescendants().OfType<Grid>().ToArray();
        var games = bars.Single(bar => bar.Name == "StorageVolumeBar");
        var archives = bars.Single(bar => bar.Name == "StorageArchiveVolumeBar");
        Require(games.ColumnDefinitions.Count == 6 && AutomationProperties.GetName(games).StartsWith(
            $"{_library.Folder}, Installed games {FormatWebTransferSize(installedBytes)}, Game archives 0 B,", StringComparison.Ordinal),
            "The game library breakdown included archives from a different directory.");
        Require(archives.ColumnDefinitions.Count == 3 && AutomationProperties.GetName(archives).StartsWith(
            $"{_library.Preferences.ArchiveDirectory}, Game archives {FormatWebTransferSize(archiveBytes)}, Other ", StringComparison.Ordinal),
            "The archive library did not identify its full directory and tracked bytes.");
    }

    private async Task CaptureStorageLayouts(string reports, int installedBytes, int archiveBytes)
    {
        (Width, Height) = (730, 645);
        await Task.Delay(100);
        ContentScroll.Offset = new Vector(0, 0);
        UpdateLayout();
        VerifyStorageBars(installedBytes, archiveBytes);
        Capture(Path.Combine(reports, "storage-730.png"));
        ContentScroll.Offset = new Vector(0, Math.Max(0, ContentScroll.Extent.Height - ContentScroll.Viewport.Height));
        UpdateLayout();
        Capture(Path.Combine(reports, "storage-artwork-730.png"));
    }

    private async Task VerifyLockedArtworkRetry(DirectoryInfo logos, byte[] original)
    {
        var path = Path.Combine(logos.FullName, "91000004.png");
        var profile = Path.GetDirectoryName(_store.ArtworkDirectory)!;
        var receipt = Path.Combine(profile, "artwork-optimization", "logos-91000004.png.json");
        File.WriteAllBytes(path, original);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            OnFetchedArtwork(path);
            // The receipt and missing staged file indicate the worker has attempted the blocked rename.
            await WaitFor(() => File.Exists(receipt) && !File.Exists(path + ".optimizing"),
                "The running optimizer did not attempt to replace the locked artwork.");
            Require(File.ReadAllBytes(path).SequenceEqual(original), "A locked artwork replacement changed the original.");
        }
        await WaitFor(() => new FileInfo(path).Length < original.Length,
            "The running optimizer did not retry the artwork after its lock was released.");
    }
}
