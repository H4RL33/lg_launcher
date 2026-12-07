using System.Diagnostics;
using System.IO;
using MonoTorrent;

namespace LGLauncher;

internal static class TorrentPauseVerification
{
    internal static async Task<int> RunAsync(string descriptor, string output)
    {
        Directory.CreateDirectory(output);
        var queue = new WebTransfers(output, Path.Combine(output, "private"), () => (false, "127.0.0.1", "IPv4"));
        using var report = new StreamWriter(Path.Combine(output, "verification.log")) { AutoFlush = true };
        try
        {
            queue.SetStopRatio(1);
            await queue.SetBandwidthAsync(180, 0);
            await queue.AddTorrentAsync(await Torrent.LoadAsync(descriptor), await File.ReadAllBytesAsync(descriptor), output);
            var transfer = queue.Items.Single();
            var deadline = Stopwatch.StartNew();
            var paused = false;
            var sawSeeder = false;
            var resumedSeeding = false;
            string? previous = null;
            while (deadline.Elapsed < TimeSpan.FromSeconds(150))
            {
                var progress = transfer.Snapshot.Progress;
                var status = $"{progress.State} {progress.Received} {progress.Detail}";
                if (status != previous)
                {
                    report.WriteLine($"{deadline.Elapsed.TotalSeconds:F1}s {status}");
                    previous = status;
                }
                sawSeeder |= progress.Peers is { ConnectedSeeds: 1, TotalSeeds: 1 };
                if (progress.State == WebDownloadState.Completed)
                    return paused && sawSeeder && resumedSeeding ? 0 : 1;
                if (progress.State != WebDownloadState.Active) return 1;
                if (transfer.Snapshot.OutputPath != null && progress.Detail == "Seeding")
                {
                    if (resumedSeeding)
                    {
                        report.WriteLine("Requesting manual seed stop");
                        await transfer.RequestStopAsync();
                    }
                    else
                    {
                        await PauseAndResume();
                        resumedSeeding = true;
                    }
                    continue;
                }
                if (!paused && progress.Received >= 1024 * 1024)
                {
                    await PauseAndResume();
                    paused = true;
                }
                await Task.Delay(150);
            }
            return 1;

            async Task PauseAndResume()
            {
                report.WriteLine("Requesting gameplay pause");
                await queue.SetGameplayAsync(true);
                if (!transfer.HeldForGameplay)
                    throw new IOException($"Could not hold transfer in state {transfer.Snapshot.Progress}.");
                while (transfer.Snapshot.Progress.State == WebDownloadState.Active && deadline.Elapsed.TotalSeconds < 100)
                    await Task.Delay(50);
                if (transfer.Snapshot.Progress.State != WebDownloadState.Stopped)
                    throw new IOException("The torrent did not enter its gameplay pause.");
                var received = transfer.Snapshot.Progress.Received;
                await Task.Delay(1500);
                if (transfer.Snapshot.Progress.Received != received)
                    throw new IOException("The paused torrent kept downloading.");
                await queue.SetGameplayAsync(false);
                report.WriteLine("Requested gameplay resume");
                while (transfer.Snapshot.Progress.State == WebDownloadState.Stopped && deadline.Elapsed.TotalSeconds < 100)
                    await Task.Delay(50);
            }
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(Path.Combine(output, "verification-error.txt"), error.ToString());
            return 1;
        }
        finally
        {
            await queue.StopAsync();
        }
    }
}
