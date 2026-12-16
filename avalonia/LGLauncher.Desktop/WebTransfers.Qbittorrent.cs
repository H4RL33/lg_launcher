using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using MonoTorrent;

namespace LGLauncher;

internal sealed partial class WebTransfers
{
    private readonly Dictionary<WebTransfer, QbittorrentJob> _qbittorrentJobs = [];
    private readonly ConcurrentDictionary<WebTransfer, string> _incompleteQbittorrentPaths = new();
    private readonly HashSet<WebTransfer> _qbittorrentLocalProbes = [];
    private readonly Dictionary<WebTransfer, int> _missingQbittorrentPolls = [];
    private readonly SemaphoreSlim _qbittorrentCommands = new(1, 1);
    private readonly CancellationTokenSource _qbittorrentLifetime = new();
    private long _nextQbittorrentPoll;
    private bool _pollingQbittorrent;

    internal bool HasQbittorrentJobs => _qbittorrentJobs.Count != 0;

    private QbittorrentServer? QbittorrentDefaultServer => qbittorrent is { Enabled: true } ? qbittorrent.DefaultServer : null;

    internal void RestoreQbittorrentJobs()
    {
        if (qbittorrent == null) return;
        foreach (var job in qbittorrent.Jobs)
            TrackQbittorrent(job);
    }

    internal bool IsTorrentPayloadActive(string folder)
    {
        var path = Path.GetFullPath(folder);
        foreach (var item in _items.Where(item => item.IsTorrentPayloadActive || item.IsQbittorrent && !item.RemoteCommandsAvailable))
        {
            var payload = item.IsQbittorrent
                ? item.RemotePayloadPath ?? (item.HasDedicatedQbittorrentTarget ? item.TargetDirectory : null)
                : item.Snapshot.OutputPath ?? item.Stage;
            if (payload != null && (PathComparer.Equals(Path.TrimEndingDirectorySeparator(payload), Path.TrimEndingDirectorySeparator(path)) ||
                QbittorrentPaths.IsChild(path, payload) || QbittorrentPaths.IsChild(payload, path))) return true;
        }
        return false;
    }

    internal bool IsQbittorrentDownloadIncomplete(string path) =>
        _incompleteQbittorrentPaths.Values.Any(payload => QbittorrentPaths.Equal(payload, path) ||
            QbittorrentPaths.IsChild(payload, path) || QbittorrentPaths.Equal(payload + ".!qB", path));

    private static string[] QbittorrentHashes(InfoHashes hashes)
    {
        var values = new List<string>(3);
        if (hashes.V1 is { } first) values.Add(first.ToHex().ToLowerInvariant());
        if (hashes.V2 is { } second)
        {
            var hex = second.ToHex().ToLowerInvariant();
            values.Add(hex[..40]);
            values.Add(hex);
        }
        return [.. values.Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private bool HasTorrent(InfoHashes hashes) =>
        _items.Any(item => item.Snapshot.Progress.State is WebDownloadState.Active or WebDownloadState.Stopped &&
            item.TorrentHash is { } hash && SharesHash(hash, hashes)) ||
        _qbittorrentJobs.Values.Any(job => job.Hashes.Intersect(QbittorrentHashes(hashes), StringComparer.OrdinalIgnoreCase).Any());

    private async Task AddQbittorrentAsync(QbittorrentServer server, InfoHashes hashes, string? suggestedName, string? magnet,
        byte[]? descriptor, string? destination)
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        var profile = qbittorrent ?? throw new InvalidOperationException("No qBittorrent profile is available.");
        var id = Guid.NewGuid().ToString("N");
        var target = ResolveTargetDirectory(destination);
        var serverPath = server.ToServerPath(target);
        var job = new QbittorrentJob(id, server.Id, QbittorrentHashes(hashes), "loosey-" + id,
            SafeName(suggestedName, "Torrent download"), target, serverPath, null, false);
        WebTransfer? transfer = null;
        await RunQbittorrentCommand(async token =>
        {
            if (HasTorrent(hashes)) throw new InvalidOperationException("This torrent is already in Downloads.");
            await using var client = await ConnectQbittorrentAsync(server, token);
            if ((await client.GetAsync(job.Hashes, token)).Any(torrent => MatchesHash(job, torrent)))
                throw new IOException("This torrent is already on the qBittorrent server.");
            await client.EnsureCategoryAsync(server.Category, token);
            await Task.Run(() => EnsureRegularDirectory(target), token);
            job = job with { HeldForGameplay = _gameplayActive };
            // Record the ownership marker before submitting. An interrupted request can be reconciled on the next poll.
            profile.Put(job);
            try
            {
                await client.AddAsync(magnet, descriptor, serverPath, server.Category, job.OwnershipTag,
                    job.HeldForGameplay, token, legacy: server.MajorVersion < 5);
            }
            catch (QbittorrentRequestRejectedException)
            {
                profile.Remove(job);
                throw;
            }
            catch (Exception error) when (IsQbittorrentFailure(error) || error is OperationCanceledException)
            {
                if (!_stopping) TrackQbittorrent(job);
                throw;
            }
            job = job with { Submitted = true };
            transfer = TrackQbittorrent(job);
            profile.Put(job);
        });

        if (transfer == null || _stopping) return;
        await PollQbittorrentAsync(force: true);
    }

    private WebTransfer TrackQbittorrent(QbittorrentJob job)
    {
        var transfer = new WebTransfer(new(job.Name, new(0, null, WebDownloadState.Stopped, "Connecting to qBittorrent…")),
            null, job.LocalTarget, persistedId: job.Id)
        {
            IsQbittorrent = true,
            HasDedicatedQbittorrentTarget = job.HasDedicatedTarget,
            LocalTargetAvailable = false,
            RemotePayloadComplete = job.PayloadComplete,
            RemotePayloadPath = qbittorrent?.Server(job.ServerId) is { } server
                ? MapQbittorrentPayload(job, server, job.ContentPath) : null,
        };
        UpdateIncompleteQbittorrentPath(transfer);
        if (job.HeldForGameplay) transfer.RestoreGameplayHold();
        transfer.Start = () => ControlQbittorrentAsync(transfer, start: true, hold: false);
        transfer.Stop = () => ControlQbittorrentAsync(transfer, start: false, hold: false);
        transfer.HoldTorrent = active => ControlQbittorrentAsync(transfer, start: !active, hold: active);
        transfer.CanSuspendForGameplay = () => transfer.RemoteCommandsAvailable;
        _items.Add(transfer);
        _qbittorrentJobs.Add(transfer, job);
        Added?.Invoke();
        return transfer;
    }

    internal async Task PollQbittorrentAsync(bool force = false)
    {
        if (_stopping || !HasQbittorrentJobs || _pollingQbittorrent ||
            !force && Environment.TickCount64 < _nextQbittorrentPoll) return;
        _pollingQbittorrent = true;
        try
        {
            await RunQbittorrentCommand(async token =>
            {
                foreach (var group in _qbittorrentJobs.GroupBy(item => item.Value.ServerId))
                {
                    var transfers = group.ToArray();
                    try
                    {
                        var server = GetQbittorrentServer(group.Key);
                        await using var client = await ConnectQbittorrentAsync(server, token);
                        foreach (var batch in transfers.Chunk(24))
                        {
                            var hashes = batch.SelectMany(item => item.Value.Hashes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                            var torrents = await client.GetAsync(hashes, token);
                            if (torrents.Any(item => item == null || !QbittorrentTransferSession.IsHash(item.Hash)))
                                throw new IOException("qBittorrent returned an invalid torrent list.");
                            foreach (var (transfer, job) in batch)
                            {
                                if (!torrents.Any(item => MatchesHash(job, item)))
                                {
                                    // Allow extra time for newly submitted magnets to appear on the server.
                                    var misses = _missingQbittorrentPolls.GetValueOrDefault(transfer) + 1;
                                    _missingQbittorrentPolls[transfer] = misses;
                                    if (misses >= (job.ContentPath == null ? 8 : 2))
                                    {
                                        ForgetQbittorrent(transfer, job);
                                        continue;
                                    }
                                    SuspendQbittorrent(transfer, "Waiting for qBittorrent to confirm this transfer.", offline: false);
                                    continue;
                                }
                                _missingQbittorrentPolls.Remove(transfer);
                                UpdateQbittorrent(transfer, job, server, FindOwned(job, torrents));
                            }
                        }
                    }
                    catch (Exception error) when (IsQbittorrentFailure(error))
                    {
                        foreach (var (transfer, _) in transfers)
                            QbittorrentUnavailable(transfer, error.Message);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        foreach (var (transfer, _) in transfers)
                            QbittorrentUnavailable(transfer, "The qBittorrent server took too long to respond.");
                    }
                }
            });
            if (_stopping) return;
            foreach (var transfer in _qbittorrentJobs.Keys.ToArray())
            {
                if (!transfer.RemoteCommandsAvailable || !_qbittorrentJobs.TryGetValue(transfer, out var job)) continue;
                if (!_gameplayActive && job.HeldForGameplay) transfer.RestoreGameplayHold();
                try
                {
                    await transfer.ApplyGameplayAsync(_gameplayActive);
                }
                catch (Exception error) when (IsQbittorrentFailure(error))
                {
                    QbittorrentUnavailable(transfer, error.Message);
                }
            }
        }
        catch (OperationCanceledException) when (_stopping) { }
        finally
        {
            _nextQbittorrentPoll = Environment.TickCount64 + 4000;
            _pollingQbittorrent = false;
        }
    }

    private void UpdateQbittorrent(WebTransfer transfer, QbittorrentJob job, QbittorrentServer server, QbittorrentTorrent? torrent)
    {
        if (torrent == null)
        {
            transfer.RemoteCommandsAvailable = false;
            transfer.RemotePollingFailed = false;
            transfer.LocalTargetAvailable = false;
            transfer.RemotePayloadComplete = false;
            transfer.RemoteLocalIssue = null;
            transfer.Snapshot = new(job.Name, transfer.Snapshot.Progress with
            {
                State = WebDownloadState.Failed,
                Detail = "The torrent no longer has this launcher's ownership tag.",
            });
            return;
        }

        var matchesTarget = QbittorrentPaths.Equal(torrent.SavePath, job.ServerTarget);
        var payload = matchesTarget ? MapQbittorrentPayload(job, server, torrent.ContentPath) : null;
        var complete = payload != null && torrent.Progress >= 1 && torrent.State is
            "uploading" or "stalledUP" or "queuedUP" or "forcedUP" or "stoppedUP" or "pausedUP";
        var contentPath = payload != null ? torrent.ContentPath : null;
        // Older dedicated folders retain the first observed path for the deletion guard.
        if (job.HasDedicatedTarget && job.ContentPath != null) contentPath = job.ContentPath;
        if (!job.Submitted || job.ContentPath != contentPath || job.PayloadComplete != complete)
        {
            job = job with
            {
                ContentPath = contentPath,
                Submitted = true,
                PayloadComplete = complete,
            };
            SaveQbittorrentJob(transfer, job);
        }
        var state = torrent.State switch
        {
            "error" or "missingFiles" or "unknown" or null => WebDownloadState.Failed,
            "stoppedUP" or "pausedUP" or "stoppedDL" or "pausedDL" => WebDownloadState.Stopped,
            _ => WebDownloadState.Active,
        };
        var detail = state switch
        {
            WebDownloadState.Failed => "WebUI status: " + (torrent.State ?? "unknown"),
            _ when !matchesTarget => "The qBittorrent save path changed.",
            WebDownloadState.Stopped => null,
            _ when torrent.State is "metaDL" or "forcedMetaDL" => "Finding metadata",
            _ when torrent.State is "queuedDL" or "queuedUP" => "Queued",
            _ when torrent.State is "checkingDL" or "checkingUP" or "checkingResumeData" => "Checking files",
            _ when torrent.State == "moving" => "Moving files",
            _ when complete => "Seeding",
            _ when torrent.State == "stalledDL" => "Waiting for peers",
            _ => "Downloading",
        };
        var total = torrent.TotalSize > 0 ? (long?)torrent.TotalSize : null;
        var received = total is { } size && Double.IsFinite(torrent.Progress)
            ? (long)Math.Clamp(torrent.Progress * size, 0, size) : 0;
        var counts = new TorrentPeerCounts(torrent.ConnectedSeeds, torrent.ConnectedPeers,
            torrent.TotalSeeds >= 0 ? torrent.TotalSeeds : null, torrent.TotalPeers >= 0 ? torrent.TotalPeers : null);
        var previousOutput = transfer.Snapshot.OutputPath;
        var output = complete && PathComparer.Equals(previousOutput, payload) ? previousOutput : null;
        transfer.RemoteCommandsAvailable = true;
        transfer.RemotePollingFailed = false;
        transfer.RemotePayloadPath = payload;
        transfer.RemotePayloadComplete = complete;
        UpdateIncompleteQbittorrentPath(transfer);
        transfer.Snapshot = new(SafeName(torrent.Name, job.Name),
            new(received, total, state, detail, torrent.DownloadRate, torrent.UploadRate, torrent.Ratio, counts), output);
        if (_qbittorrentLocalProbes.Add(transfer)) _ = ProbeQbittorrentLocalFiles(transfer, payload, complete, matchesTarget);
    }

    private static string? MapQbittorrentPayload(QbittorrentJob job, QbittorrentServer server, string? contentPath) =>
        contentPath != null && QbittorrentPaths.IsChild(job.ServerTarget, contentPath) && server.ToLocalPath(contentPath) is { } localPath &&
        QbittorrentPaths.IsChild(job.LocalTarget, localPath) ? localPath : null;

    private void UpdateIncompleteQbittorrentPath(WebTransfer transfer)
    {
        var path = transfer.HasDedicatedQbittorrentTarget ? transfer.TargetDirectory : transfer.RemotePayloadPath;
        if (!transfer.RemotePayloadComplete && path != null) _incompleteQbittorrentPaths[transfer] = path;
        else _incompleteQbittorrentPaths.TryRemove(transfer, out _);
    }

    private async Task ProbeQbittorrentLocalFiles(WebTransfer transfer, string? payload, bool complete, bool matchesTarget)
    {
        // A disconnected Windows share can block a file probe. Polling and server controls run independently.
        try
        {
            var (localTarget, localPayload) = await Task.Run(() =>
            {
                var targetAvailable = Directory.Exists(transfer.TargetDirectory);
                var payloadAvailable = complete && targetAvailable && payload != null && (File.Exists(payload) || Directory.Exists(payload));
                return (targetAvailable, payloadAvailable);
            });
            if (_stopping || !_qbittorrentJobs.ContainsKey(transfer) || !transfer.RemoteCommandsAvailable ||
                !PathComparer.Equals(payload, transfer.RemotePayloadPath) || complete != transfer.RemotePayloadComplete) return;
            transfer.LocalTargetAvailable = localTarget;
            transfer.RemoteLocalIssue = !localTarget ? "Windows download folder is unavailable." :
                matchesTarget && complete && !localPayload ? "The completed payload is unavailable in the Windows download folder." : null;
            transfer.Snapshot = transfer.Snapshot with { OutputPath = localPayload ? payload : null };
        }
        finally
        {
            _qbittorrentLocalProbes.Remove(transfer);
        }
    }

    private void QbittorrentUnavailable(WebTransfer transfer, string detail)
    {
        _missingQbittorrentPolls.Remove(transfer);
        SuspendQbittorrent(transfer, detail, offline: true);
    }

    private static void SuspendQbittorrent(WebTransfer transfer, string detail, bool offline)
    {
        transfer.RemoteCommandsAvailable = false;
        transfer.RemotePollingFailed = offline;
        transfer.LocalTargetAvailable = false;
        transfer.RemoteLocalIssue = null;
        transfer.Snapshot = transfer.Snapshot with
        {
            OutputPath = null,
            Progress = transfer.Snapshot.Progress with { Detail = detail, DownloadRate = null, UploadRate = null },
        };
    }

    private Task ControlQbittorrentAsync(WebTransfer transfer, bool start, bool hold) => RunQbittorrentCommand(async token =>
    {
        if (!_qbittorrentJobs.TryGetValue(transfer, out var job)) return;
        var server = GetQbittorrentServer(job.ServerId);
        await using var client = await ConnectQbittorrentAsync(server, token);
        var torrent = FindOwned(job, await client.GetAsync(job.Hashes, token))
            ?? throw new IOException("The launcher-owned torrent is missing from qBittorrent.");
        if (hold && !job.HeldForGameplay) SaveQbittorrentJob(transfer, job with { HeldForGameplay = true });
        var command = server.MajorVersion < 5 ? start ? "resume" : "pause" : start ? "start" : "stop";
        await client.CommandAsync(command, torrent.Hash, null, token);
        if (!hold && job.HeldForGameplay) SaveQbittorrentJob(transfer, job with { HeldForGameplay = false });
        transfer.Snapshot = transfer.Snapshot with
        {
            Progress = transfer.Snapshot.Progress with
            {
                State = start ? WebDownloadState.Active : WebDownloadState.Stopped,
                Detail = null,
            },
        };
        _nextQbittorrentPoll = 0;
    });

    private Task RemoveQbittorrentAsync(WebTransfer transfer, bool deleteFiles) => RunQbittorrentCommand(async token =>
    {
        if (!_qbittorrentJobs.TryGetValue(transfer, out var job)) return;
        if (deleteFiles && !job.HasDedicatedTarget)
            throw new IOException("qBittorrent transfers in shared download folders can only be removed while keeping their files.");
        var server = GetQbittorrentServer(job.ServerId);
        await using var client = await ConnectQbittorrentAsync(server, token);
        var torrent = FindOwned(job, await client.GetAsync(job.Hashes, token));
        if (deleteFiles)
        {
            var reliable = CanDeleteQbittorrentFiles(job, torrent, server) &&
                await Task.Run(() => job.TargetIdentity == QbittorrentTargetIdentity(job.LocalTarget), token);
            if (!reliable)
                throw new IOException("The qBittorrent server or payload path could not be verified. Remove can keep the files.");
        }
        if (torrent != null) await client.CommandAsync("delete", torrent.Hash, deleteFiles, token);
        ForgetQbittorrent(transfer, job);
    });

    private void ForgetQbittorrent(WebTransfer transfer, QbittorrentJob job)
    {
        qbittorrent?.Remove(job);
        _missingQbittorrentPolls.Remove(transfer);
        _qbittorrentJobs.Remove(transfer);
        _incompleteQbittorrentPaths.TryRemove(transfer, out _);
        transfer.ReleaseCommands();
        _items.Remove(transfer);
        if (!_stopping) Added?.Invoke();
    }

    private static bool CanDeleteQbittorrentFiles(QbittorrentJob job, QbittorrentTorrent? torrent, QbittorrentServer server) =>
        torrent != null && job.ContentPath is { } contentPath &&
        job.TargetIdentity != null && job.HasDedicatedTarget &&
        QbittorrentPaths.Equal(torrent.SavePath, job.ServerTarget) &&
        QbittorrentPaths.Equal(torrent.ContentPath, contentPath) &&
        QbittorrentPaths.IsChild(job.ServerTarget, contentPath) && server.ToLocalPath(contentPath) is { } localPath &&
        QbittorrentPaths.IsChild(job.LocalTarget, localPath);

    private static string? QbittorrentTargetIdentity(string path) => CaptureFile(path)?.Identity is { } stamp
        ? $"{stamp.Volume:x8}-{stamp.IndexHigh:x8}-{stamp.IndexLow:x8}-{stamp.Created:x16}" : null;

    private void SaveQbittorrentJob(WebTransfer transfer, QbittorrentJob job)
    {
        qbittorrent?.Put(job);
        _qbittorrentJobs[transfer] = job;
    }

    private QbittorrentServer GetQbittorrentServer(string id) => qbittorrent?.Server(id)
        ?? throw new IOException("The original qBittorrent connection is unavailable.");

    private static bool MatchesHash(QbittorrentJob job, QbittorrentTorrent torrent) =>
        torrent != null && QbittorrentTransferSession.IsHash(torrent.Hash) && job.Hashes.Contains(torrent.Hash, StringComparer.OrdinalIgnoreCase);

    private static QbittorrentTorrent? FindOwned(QbittorrentJob job, IEnumerable<QbittorrentTorrent> torrents) =>
        torrents.FirstOrDefault(torrent => MatchesHash(job, torrent) && torrent.HasTag(job.OwnershipTag));

    private static Task<QbittorrentTransferSession> ConnectQbittorrentAsync(QbittorrentServer server, CancellationToken token) =>
        QbittorrentTransferSession.ConnectAsync(server.Endpoint, server.Username, WindowsProtectedSecret.Unprotect(server.PasswordBlob), token);

    private async Task RunQbittorrentCommand(Func<CancellationToken, Task> command)
    {
        var token = _qbittorrentLifetime.Token;
        await _qbittorrentCommands.WaitAsync(token);
        try
        {
            await command(token);
        }
        catch (HttpRequestException error)
        {
            throw new IOException("Could not reach the saved qBittorrent server.", error);
        }
        catch (OperationCanceledException error) when (!token.IsCancellationRequested)
        {
            throw new IOException("The qBittorrent server took too long to respond.", error);
        }
        catch (JsonException error)
        {
            throw new IOException("The saved qBittorrent server returned an invalid response.", error);
        }
        finally
        {
            _qbittorrentCommands.Release();
        }
    }

    private static bool IsQbittorrentFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or HttpRequestException or JsonException or FormatException or ArgumentException;
}
