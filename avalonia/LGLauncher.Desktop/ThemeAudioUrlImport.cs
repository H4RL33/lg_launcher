using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace LGLauncher;

internal static class ThemeAudioUrlImport
{
    private const long MaximumDownloadSize = 64L * 1024 * 1024;
    private const long MaximumWorkingSize = 96L * 1024 * 1024;
    private static readonly TimeSpan ImportTimeout = TimeSpan.FromMinutes(5);

    internal static bool TryParseAddress(string? value, [NotNullWhen(true)] out Uri? address)
    {
        address = null;
        if (String.IsNullOrWhiteSpace(value) || value.Length > 4096 ||
            !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var parsed) ||
            parsed.Scheme is not ("https" or "http") || parsed.Host.Length == 0 || parsed.UserInfo.Length != 0)
            return false;
        address = parsed;
        return true;
    }

    internal static async Task ImportAsync(Uri address, string destination, CancellationToken token)
    {
        var downloader = FindTool("yt-dlp");
        var encoder = FindTool("ffmpeg");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(ImportTimeout);
        var work = Directory.CreateTempSubdirectory("LooseyLauncher-audio-").FullName;
        try
        {
            var output = Path.Combine(work, "theme.opus");
            await Run(downloader, work, [
                "--ignore-config", "--no-plugin-dirs", "--no-cache-dir", "--no-progress", "--no-warnings",
                "--no-playlist", "--playlist-items", "1", "--format", "bestaudio/best", "--downloader", "native",
                "--fixup", "never", "--max-filesize", "64M", "--match-filters", "!is_live & duration <=? 1800",
                "--output", "source.%(ext)s", "--", address.AbsoluteUri
            ], "yt-dlp could not download an audio item from this URL.", timeout.Token).ConfigureAwait(false);
            var source = Directory.EnumerateFiles(work, "source.*").Select(path => new FileInfo(path)).ToArray();
            if (source is not [{ Length: > 0 and <= MaximumDownloadSize } input])
                throw new InvalidDataException("Choose a single downloadable item of up to 30 minutes and 64 MiB.");

            // A separate encode guarantees 128 kbps even when yt-dlp downloads an existing Opus stream.
            await Run(encoder, work, [
                "-nostdin", "-hide_banner", "-loglevel", "error", "-n",
                "-protocol_whitelist", "file,pipe",
                "-format_whitelist", "aac,asf,flac,matroska,webm,mov,mp4,m4a,3gp,3g2,mj2,mp3,mpeg,mpegts,ogg,wav",
                "-i", input.FullName, "-map", "0:a:0", "-t", "1801",
                "-map_metadata", "-1", "-map_chapters", "-1", "-ac", "2", "-ar", "48000",
                "-c:a", "libopus", "-b:a", "128k", "-vbr", "off", "-f", "opus", output
            ], "FFmpeg could not encode this audio. Try another URL or verify your FFmpeg build includes libopus.", timeout.Token).ConfigureAwait(false);
            using (var track = new ThemeOpusTrack(output))
            {
                if (track.Duration > TimeSpan.FromMinutes(30))
                    throw new InvalidDataException("Choose an audio item of up to 30 minutes.");
                var frame = new float[track.WaveFormat.Channels];
                if (track.Read(frame) == 0) throw new InvalidDataException("The converted item contains no playable audio.");
            }
            token.ThrowIfCancellationRequested();
            File.Move(output, destination);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new InvalidDataException("Importing the audio URL took too long. Try a shorter track.", error);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string FindTool(string name)
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var directory = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(directory)) continue;
            var path = Path.Combine(directory, OperatingSystem.IsWindows() ? name + ".exe" : name);
            if (File.Exists(path)) return path;
        }
        throw new InvalidDataException($"To import an audio URL, install {name} and add it to PATH, then restart Loosey Launcher.");
    }

    private static async Task Run(string executable, string work, string[] arguments, string failure, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = work,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["TMP"] = work;
        start.Environment["TEMP"] = work;
        start.Environment["TMPDIR"] = work;
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = start };
        try
        {
            if (!process.Start()) throw new InvalidDataException(failure);
        }
        catch (Win32Exception error)
        {
            throw new InvalidDataException($"Could not start {Path.GetFileName(executable)}. Check that it runs from PATH.", error);
        }
        process.StandardInput.Close();
        var stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
        var stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        var exited = process.WaitForExitAsync();
        try
        {
            while (!exited.IsCompleted)
            {
                await Task.WhenAny(exited, Task.Delay(200, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                long bytes = 0;
                foreach (var file in new DirectoryInfo(work).EnumerateFiles()) bytes += file.Length;
                if (bytes > MaximumWorkingSize)
                    throw new InvalidDataException("The download exceeded the temporary space limit. Try a shorter track.");
            }
            await exited.ConfigureAwait(false);
            await Task.WhenAll(stdout, stderr).WaitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException(failure);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
                try { await exited.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
        }
    }
}
