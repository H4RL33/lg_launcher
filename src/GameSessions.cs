using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace LGLauncher
{
    internal sealed class GameSessions : IDisposable
    {
        internal static readonly IReadOnlyList<string> LaunchFilePatterns = Array.AsReadOnly(new[] { "*.exe", "*.cmd", "*.ps1", "*.bat" });

        internal static bool IsLaunchFile(string path)
        {
            var extension = Path.GetExtension(path.AsSpan());
            foreach (var pattern in LaunchFilePatterns)
            {
                if (extension.Equals(pattern.AsSpan(1), StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private sealed class Session
        {
            public Process Process;
            public Stopwatch Clock;
        }

        private readonly Dictionary<string, Session> active = new Dictionary<string, Session>();
        private readonly Dictionary<string, long> completed = new Dictionary<string, long>();
        private readonly object gate = new object();
        public event Action<string, long> Ended;

        public int Count { get { lock (gate) return active.Count; } }
        public bool IsRunning(string id) { lock (gate) return active.ContainsKey(id); }

        public string RunningGameId(int processId)
        {
            lock (gate)
            {
                foreach (var pair in active)
                {
                    var process = pair.Value.Process;
                    if (process.Id != processId) continue;
                    try { return process.HasExited ? null : pair.Key; }
                    catch (Win32Exception) { return null; }
                }
                return null;
            }
        }

        public void Launch(string id, string path, string arguments, bool setProcessPriority = false, bool trackPlaytime = true)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("The executable could not be found. Edit the game to update its location.", path);
            Launch(id, () => Process.Start(LaunchStartInfo(path, arguments ?? "")), setProcessPriority, trackPlaytime);
        }

        internal void Launch(string id, Func<Process> activate, bool setProcessPriority, bool trackPlaytime)
        {
            lock (gate)
            {
                if (active.ContainsKey(id)) throw new InvalidOperationException("This game is already running.");
                var process = activate() ?? throw new InvalidOperationException("Windows did not return a game process.");
                try
                {
                    process.Exited += (sender, args) => Finish(id, process);
                    active.Add(id, new Session { Process = process, Clock = trackPlaytime ? Stopwatch.StartNew() : null });
                    if (setProcessPriority && Environment.OSVersion.Platform == PlatformID.Win32NT)
                        TrySetHighPriority(process);
                    process.EnableRaisingEvents = true;
                }
                catch
                {
                    active.Remove(id);
                    process.Dispose();
                    throw;
                }
            }
        }

        private static ProcessStartInfo LaunchStartInfo(string path, string arguments)
        {
            if (OperatingSystem.IsWindows())
            {
                var extension = Path.GetExtension(path);
                if (extension.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
                {
                    return BatchStartInfo(Path.GetFullPath(path), arguments);
                }
                if (extension.Equals(".ps1", StringComparison.OrdinalIgnoreCase))
                {
                    var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
                    var script = Path.GetFullPath(path);
                    return new ProcessStartInfo(shell, $"-NoLogo -NoProfile -File \"{script}\" {arguments}")
                    {
                        WorkingDirectory = Path.GetDirectoryName(script),
                        UseShellExecute = false
                    };
                }
            }
            return new ProcessStartInfo(path, arguments)
            {
                WorkingDirectory = Path.GetDirectoryName(path),
                UseShellExecute = true
            };
        }

        internal static ProcessStartInfo BatchStartInfo(string path, string arguments = "")
        {
            if (path.Contains('"') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 ||
                path.Split(Path.DirectorySeparatorChar).Any(segment => segment.EndsWith(' ') || segment.EndsWith('.')))
            {
                throw new ArgumentException("Choose a standard Windows file path.", nameof(path));
            }

            // Cmd expands the variables once, preserving literal percent signs in the path and arguments.
            var suffix = arguments.Length == 0 ? "" : " %LG_LAUNCHER_BATCH_ARGS%";
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                Arguments = $"/d /v:off /s /c \"\"%LG_LAUNCHER_BATCH_PATH%\"{suffix}\"",
                WorkingDirectory = Path.GetDirectoryName(path),
                UseShellExecute = false
            };
            start.Environment["LG_LAUNCHER_BATCH_PATH"] = path;
            if (arguments.Length > 0) start.Environment["LG_LAUNCHER_BATCH_ARGS"] = arguments;
            return start;
        }

        private static void TrySetHighPriority(Process process)
        {
            // A short-lived or protected executable may reject the change. Keep tracking it.
            try { process.PriorityClass = ProcessPriorityClass.High; }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
        }

        private void Finish(string id, Process process)
        {
            long seconds;
            lock (gate)
            {
                Session session;
                if (!active.TryGetValue(id, out session) || session.Process != process) return;
                seconds = session.Clock == null ? 0 : (long)session.Clock.Elapsed.TotalSeconds;
                active.Remove(id);
                if (session.Clock != null) completed[id] = seconds;
                process.Dispose();
            }
            var handler = Ended;
            if (handler != null) handler(id, seconds);
        }

        public Dictionary<string, long> CurrentTime()
        {
            lock (gate)
            {
                var result = new Dictionary<string, long>(completed);
                foreach (var pair in active)
                    if (pair.Value.Clock != null) result[pair.Key] = (long)pair.Value.Clock.Elapsed.TotalSeconds;
                return result;
            }
        }

        public long Acknowledge(string id)
        {
            lock (gate) return completed.Remove(id, out var seconds) ? seconds : 0;
        }

        public void StopTrackingPlaytime()
        {
            lock (gate)
            {
                foreach (var session in active.Values) session.Clock = null;
                completed.Clear();
            }
        }

        public void ResetPlaytime()
        {
            lock (gate)
            {
                foreach (var session in active.Values) session.Clock?.Restart();
                completed.Clear();
            }
        }

        public void Dispose()
        {
            lock (gate)
            {
                foreach (var session in active.Values) session.Process.Dispose();
                active.Clear();
                completed.Clear();
            }
        }
    }
}
