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
        if (!_library.Preferences.OptimizeFetchedArtwork || _closed || _playing.Count != 0) return;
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

    private Control BuildStorage()
    {
        var profile = Path.GetDirectoryName(_store.ArtworkDirectory)!;
        var usage = new StackPanel { Spacing = 10, Children = { Label("Measuring disk usage…", muted: true) } };
        var savings = Label("Measuring artwork savings…", muted: true);
        var prefs = _library.Preferences;
        var page = new StackPanel
        {
            Spacing = 14,
            Children =
            {
                Section("Profile volume", usage),
                BuildArchiveSettings(),
                Section("Artwork", new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        PreferenceToggle("Optimize fetched artwork", "Reduce the size of existing and newly downloaded Steam artwork. Custom imports keep their original files.",
                            prefs.OptimizeFetchedArtwork, value => prefs.OptimizeFetchedArtwork = value, UpdateArtworkOptimization),
                        savings
                    }
                })
            }
        };

        bool attached = false, busy = false, requested = false;
        void RequestMeasurement()
        {
            requested = true;
            if (!busy && attached) _ = Refresh();
        }

        async Task Refresh()
        {
            busy = true;
            try
            {
                while (attached && requested)
                {
                    requested = false;
                    var result = await Task.Run(() => (Volume: ProfileStorage.Measure(profile), Savings: _artworkOptimizer.Savings()));
                    if (!attached) return;
                    usage.Children.Clear();
                    AddVolumeUsage(usage, result.Volume);
                    var reduction = result.Savings;
                    savings.Text = $"{FormatWebTransferSize(reduction.Reclaimed)} reclaimed · {reduction.Percent:0.#}% reduction";
                    ToolTip.SetTip(savings, $"{reduction.Reclaimed:N0} bytes saved across processed artwork currently in the cache.");
                }
            }
            catch (Exception error) when (ArtworkOptimizer.IsFileError(error))
            {
                if (!attached) return;
                usage.Children.Clear();
                usage.Children.Add(Label("Disk usage is unavailable.", muted: true));
                savings.Text = "Artwork savings are unavailable.";
            }
            finally { busy = false; }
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
        };
        return page;
    }

    private void AddVolumeUsage(StackPanel usage, ProfileStorage volume)
    {
        var bar = new Grid { Name = "StorageVolumeBar", Height = 14, ClipToBounds = true };
        var categories = new[]
        {
            ("Launcher data", volume.Launcher, "LG.Accent"),
            ("Stored game assets", volume.Assets, "LG.Success"),
            ("Other", volume.Other, "LG.Neutral"),
            ("Free space", volume.Free, "LG.Line")
        };
        var total = volume.Launcher + volume.Assets + volume.Other + volume.Free;
        usage.Children.Add(Label($"{FormatWebTransferSize(total - volume.Free)} of {FormatWebTransferSize(total)} used"));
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
        AutomationProperties.SetName(bar, string.Join(", ", labels));
    }
}
