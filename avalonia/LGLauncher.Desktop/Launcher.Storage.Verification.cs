using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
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
        var archive = Path.Combine(reports, "storage-fixture.tar.zst");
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
            "Storage did not finish measuring the profile volume.");
        var toggle = PageBody.GetVisualDescendants().OfType<ToggleSwitch>().Single(control => AutomationProperties.GetName(control) == "Optimize fetched artwork");
        Require(toggle.IsChecked == false && File.ReadAllBytes(path).SequenceEqual(original),
            "An older profile started artwork optimization without consent.");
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
        foreach (var size in new[] { (730, 645), (1230, 800), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(100);
            UpdateLayout();
            var bar = PageBody.GetVisualDescendants().OfType<Grid>().Single(control => control.Name == "StorageVolumeBar");
            var legend = AutomationProperties.GetName(bar).Split(", ");
            string[] names = ["Installed games", "Game archives", "Game assets", "Other launcher data", "Other", "Free space"];
            Require(bar.ColumnDefinitions.Count == names.Length && legend.Length == names.Length &&
                names.Zip(legend).All(pair => pair.Second.StartsWith(pair.First + " ", StringComparison.Ordinal)) &&
                legend[0] == $"Installed games {FormatWebTransferSize(installedBytes)}" &&
                legend[1] == $"Game archives {FormatWebTransferSize(archiveBytes)}",
                "The storage bar lost a segment or its accessible description.");
            Capture(Path.Combine(reports, $"storage-{size.Item1}.png"));
        }
        _library.Games.Remove(installedGame);
        _library.Games.Remove(archivedGame);
        toggle.IsChecked = false;
        (Width, Height) = previousSize;
        Navigate(Page.Home);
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
