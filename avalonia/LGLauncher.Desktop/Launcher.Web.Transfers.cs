using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private WebTransfers? _webTransfers;
    private DispatcherTimer? _webTransferTimer;
    private Action? _refreshWebTransferPage;
    private readonly HashSet<WebTransfer> _webTransferActions = [];
    private readonly Dictionary<Game, (string Outcome, string Folder)> _pendingTransferOutcomes = [];
    private long _nextTransferSaveAttempt;
    private event Action? LinkedTransferChanged;
    private bool _localQbittorrentStartupPending;
    private bool _checkingLocalQbittorrentStartup;

    private WebTransfers WebTransferQueue
    {
        get
        {
            if (_webTransfers != null) return _webTransfers;

            var transfers = new WebTransfers(DefaultWebDownloadDirectory, WebDataDirectory, () =>
            {
                var preferences = _library.Preferences;
                return (!preferences.DisableWebDht, preferences.WebTorrentBindAddress, preferences.WebTorrentProtocol);
            }, LoadQbittorrentProfile());
            transfers.SetStopRatio(_library.Preferences.WebTorrentStopRatio ?? WebTransfers.DefaultStopRatio);
            _ = transfers.SetBandwidthAsync(_library.Preferences.WebTorrentDownloadKiB, _library.Preferences.WebTorrentUploadKiB);
            string? lastFilesDirectory = null;
            var lastFilesPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool RefreshTransferFiles()
            {
                if (_page != Page.Web || _webView != WebView.Files || _webFilesDirectory is not { } directory)
                {
                    lastFilesDirectory = null;
                    lastFilesPaths.Clear();
                    return true;
                }
                if (_webFilesLoading != null) return false;

                var paths = transfers.Items.Where(transfer => StringComparer.OrdinalIgnoreCase.Equals(transfer.TargetDirectory, directory))
                    .Select(transfer => transfer.Snapshot.OutputPath ?? transfer.Stage).OfType<string>()
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (!StringComparer.OrdinalIgnoreCase.Equals(lastFilesDirectory, directory)) lastFilesPaths.Clear();
                if (!lastFilesPaths.SetEquals(paths)) RefreshWebFiles();
                lastFilesDirectory = directory;
                lastFilesPaths = paths;
                return true;
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            var notifiedTransfers = new HashSet<WebTransfer>();
            timer.Tick += async (_, _) =>
            {
                transfers.PollBrowserDownloads();
                if (transfers.HasQbittorrentJobs) await transfers.PollQbittorrentAsync();
                if (_closed) return;
                RefreshLinkedTransferGames();
                RecordCompletedTransfers(transfers.Items, notifiedTransfers);
                _refreshWebTransferPage?.Invoke();
                if (RefreshTransferFiles() && _pendingTransferOutcomes.Count == 0 && !transfers.HasQbittorrentJobs &&
                    !transfers.Items.Any(item => item.Snapshot.Progress.State == WebDownloadState.Active))
                    timer.Stop();
            };
            transfers.Added += () =>
            {
                _refreshWebTransferPage?.Invoke();
                timer.Start();
            };
            _webTransfers = transfers;
            _webTransferTimer = timer;
            transfers.RestoreQbittorrentJobs();
            ApplyGameplayTransferPreference();
            return transfers;
        }
    }

    private void RestoreQbittorrentTransfers()
    {
        if (LoadQbittorrentProfile() is { Jobs.Count: > 0 }) _ = WebTransferQueue;
    }

    private bool CanOfferLocalQbittorrentStart() =>
        !_closed && IsVisible && WindowState != WindowState.Minimized && !DialogHost.HasModal;

    private async Task TryOfferLocalQbittorrentStart()
    {
        if (!_localQbittorrentStartupPending || _checkingLocalQbittorrentStartup || !CanOfferLocalQbittorrentStart()) return;
        if (!OperatingSystem.IsWindows() || LoadQbittorrentProfile() is not { Enabled: true, DefaultServer: { } server } profile ||
            QbittorrentConnection.ParseAddress(server.Address) is not { IsLoopback: true } endpoint)
        {
            _localQbittorrentStartupPending = false;
            return;
        }

        _checkingLocalQbittorrentStartup = true;
        try
        {
            if (WindowsDesktop.FindQbittorrentExecutable() is not { } executable || WindowsDesktop.IsQbittorrentRunning() ||
                !await IsLocalQbittorrentPortClosed(endpoint, _background.Token))
            {
                _localQbittorrentStartupPending = false;
                return;
            }
            if (!CanOfferLocalQbittorrentStart()) return;
            _localQbittorrentStartupPending = false;
            if (!profile.Enabled || profile.DefaultServer != server || WindowsDesktop.IsQbittorrentRunning()) return;

            if (!await ConfirmLocalQbittorrentStart() || _closed ||
                !profile.Enabled || profile.DefaultServer != server || WindowsDesktop.IsQbittorrentRunning()) return;
            if (!await IsLocalQbittorrentPortClosed(endpoint, _background.Token) || _closed ||
                !profile.Enabled || profile.DefaultServer != server || WindowsDesktop.IsQbittorrentRunning()) return;

            using var process = Process.Start(new ProcessStartInfo(executable)
            {
                WorkingDirectory = Path.GetDirectoryName(executable),
                UseShellExecute = true
            });
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException)
        {
            _localQbittorrentStartupPending = false;
            if (!_closed) Status("Could not start qBittorrent: " + error.Message);
        }
        finally
        {
            _checkingLocalQbittorrentStartup = false;
        }
    }

    private Task<bool> ConfirmLocalQbittorrentStart() =>
        Confirm("Start qBittorrent?", "qBittorrent is closed. Start it to connect to your local downloads.", "Start qBittorrent");

    private static async Task<bool> IsLocalQbittorrentPortClosed(Uri endpoint, CancellationToken cancellationToken)
    {
        if (!endpoint.IsLoopback) return false;
        using var client = new TcpClient();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // Windows can take just over two seconds per address to report a refused connection.
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        try
        {
            await client.ConnectAsync(endpoint.DnsSafeHost, endpoint.Port, timeout.Token);
            return false;
        }
        catch (SocketException error) { return error.SocketErrorCode == SocketError.ConnectionRefused; }
        catch (OperationCanceledException) { return false; }
    }

    private async void ApplyGameplayTransferPreference()
    {
        if (_webTransfers == null || _closed) return;
        try
        {
            await _webTransfers.SetGameplayAsync(_playing.Count > 0 && _library.Preferences.PauseTransfersDuringGameplay);
            _refreshWebTransferPage?.Invoke();
            _webTransferTimer?.Start();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception error) when (error is IOException or InvalidOperationException or COMException or MonoTorrent.TorrentException)
        {
            if (!_closed) Status("Could not change the gameplay transfer pause: " + error.Message);
        }
    }

    private async void ApplyTorrentBandwidth()
    {
        if (_webTransfers == null) return;
        try
        {
            await _webTransfers.SetBandwidthAsync(_library.Preferences.WebTorrentDownloadKiB, _library.Preferences.WebTorrentUploadKiB);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or MonoTorrent.TorrentException)
        {
            if (!_closed) Status("Could not apply the torrent bandwidth limit: " + error.Message);
        }
    }

    private Control BuildWebTransfers()
    {
        var transfers = WebTransferQueue;
        var link = new TextBox
        {
            Name = "WebMagnetInput",
            Classes = { "lg" },
            PlaceholderText = "Paste a magnet link or .torrent URL",
            MaxLength = 8192
        };
        AutomationProperties.SetName(link, "Magnet link or .torrent URL");
        var warningText = Label("");
        warningText.Name = "WebMagnetNotice";
        warningText.TextWrapping = TextWrapping.Wrap;
        warningText.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Warning"));
        AutomationProperties.SetLiveSetting(warningText, AutomationLiveSetting.Polite);

        var warningIcon = Symbol("LG.Icon.Warning");
        warningIcon.VerticalAlignment = VerticalAlignment.Top;
        warningIcon.Bind(SymbolIcon.ForegroundProperty, this.GetResourceObservable("LG.Warning"));
        var warningContents = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            ColumnSpacing = 8,
            Children = { warningIcon, warningText },
        };
        Grid.SetColumn(warningText, 1);
        var warningPanel = new Border
        {
            Child = warningContents,
            BorderThickness = new Thickness(1),
            Margin = new Thickness(10, 6),
            Padding = new Thickness(10, 7),
        };
        warningPanel.Bind(Border.BackgroundProperty, this.GetResourceObservable("LG.WarningFill"));
        warningPanel.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Warning"));
        warningPanel.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.PanelRadius"));
        var notice = new Border
        {
            Name = "WebTransferWarning",
            ClipToBounds = true,
            Child = warningPanel,
            IsVisible = false,
        };
        var warningTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        warningTimer.Tick += (_, _) => HideWarning();

        void HideWarning()
        {
            warningTimer.Stop();
            if (!notice.IsVisible) return;

            var height = notice.Bounds.Height;
            if (!CanAnimate(notice) || height <= 0)
            {
                CancelMotion(notice);
                notice.IsVisible = false;
                return;
            }
            AnimateMotion(notice, async token =>
            {
                await ViewMotion.RevealFromTop(notice, MaxHeightProperty, height, 0, token);
                if (!token.IsCancellationRequested) notice.IsVisible = false;
            });
        }

        void ShowWarning(string message)
        {
            warningTimer.Stop();
            CancelMotion(notice);
            var previousHeight = notice.IsVisible ? notice.Bounds.Height : 0;
            warningText.Text = message;
            notice.ClearValue(MaxHeightProperty);
            notice.IsVisible = true;
            if (CanAnimate(notice))
            {
                var width = (notice.Parent as Control)?.Bounds.Width ?? Bounds.Width;
                notice.Measure(new Size(width, double.PositiveInfinity));
                var targetHeight = notice.DesiredSize.Height;
                notice.MaxHeight = previousHeight;
                AnimateMotion(notice, async token =>
                {
                    await ViewMotion.RevealFromTop(notice, MaxHeightProperty, previousHeight, targetHeight, token);
                    if (!token.IsCancellationRequested) notice.ClearValue(MaxHeightProperty);
                });
            }
            warningTimer.Start();
        }

        var adding = false;
        async void AddTransfer()
        {
            if (adding) return;
            adding = true;
            try
            {
                var address = (link.Text ?? string.Empty).Trim();
                WebTransfers.ValidateLink(address);
                var target = await PickWebDownloadFolder(torrent: true);
                if (target == null || _closed) return;

                await transfers.AddLinkAsync(address, target);
                if (_closed) return;

                link.Clear();
                HideWarning();
            }
            catch (OperationCanceledException) when (_closed) { }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or
                UnauthorizedAccessException or TimeoutException or FormatException or MonoTorrent.TorrentException)
            {
                if (!_closed) ShowWarning(error.Message);
            }
            finally
            {
                adding = false;
            }
        }

        var add = WebIconButton("Add transfer", "LG.Icon.Plus", AddTransfer);
        add.Name = "WebAddMagnet";
        link.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            AddTransfer();
            args.Handled = true;
        };
        var input = WebTableAddressBar("WebTransfersAddressBar", link, [], [add]);
        var empty = Label("No downloads this session.", muted: true);
        empty.Margin = new Thickness(10, 8);
        var list = new StackPanel { Name = "WebTransferList", Children = { empty } };
        var rows = new Dictionary<WebTransfer, WebTransferRow>();
        var columns = new WebTableColumns(125, 73, 102, 76, 79, 87, 78, 70, 56, 76, 76);
        var headers = WebTableHeaders("WebTransferHeaders", columns,
            ["Name", "Source", "Status", "Progress", "Size", "Down Speed", "Up Speed", "ETA", "Ratio", "Seeds", "Peers"],
            column => rows.Values.Select(row => row.ColumnText(column)));

        void Refresh()
        {
            empty.IsVisible = transfers.Items.Count == 0;
            foreach (var removed in rows.Keys.Except(transfers.Items).ToArray())
            {
                list.Children.Remove(rows[removed].Panel);
                rows.Remove(removed);
            }
            foreach (var transfer in transfers.Items)
            {
                if (!rows.TryGetValue(transfer, out var row))
                {
                    row = BuildWebTransferRow(transfer, columns);
                    rows.Add(transfer, row);
                    list.Children.Insert(0, row.Panel);
                }
                var snapshot = transfer.Snapshot;
                var progress = snapshot.Progress;
                var percent = progress.State == WebDownloadState.Completed ? 100d : progress.Total is > 0
                    ? Math.Clamp(100d * progress.Received / progress.Total.Value, 0d, 100d)
                    : (double?)null;
                row.Name.Text = snapshot.Name;
                ToolTip.SetTip(row.Name, snapshot.Name);
                row.Status.Text = DescribeWebTransferState(transfer, snapshot);
                var detail = transfer.RemoteLocalIssue ?? progress.Detail;
                ToolTip.SetTip(row.Status, detail ?? row.Status.Text);
                AutomationProperties.SetHelpText(row.Status, detail ?? "");
                row.Percent.Text = percent is { } knownPercent ? $"{knownPercent:0}%" : "—";
                var displayedSize = progress.Total ?? (progress.State == WebDownloadState.Completed ? progress.Received : null);
                row.Size.Text = displayedSize is { } total ? FormatWebTransferSize(total) : "—";
                ToolTip.SetTip(row.Size, progress.Total is { } size
                    ? $"{FormatWebTransferSize(progress.Received)} of {FormatWebTransferSize(size)} received"
                    : $"{FormatWebTransferSize(progress.Received)} received");
                var active = progress.State == WebDownloadState.Active;
                row.Down.Text = active ? FormatWebTransferRate(progress.DownloadRate) : "—";
                row.Up.Text = active ? FormatWebTransferRate(progress.UploadRate) : "—";
                row.Eta.Text = FormatWebTransferEta(progress);
                row.Ratio.Text = progress.Ratio?.ToString("0.00") ?? "—";
                var peers = progress.Peers;
                row.Seeds.Text = FormatPeerCount(active, peers?.ConnectedSeeds, peers?.TotalSeeds);
                row.Peers.Text = FormatPeerCount(active, peers?.ConnectedPeers, peers?.TotalPeers);
            }
        }

        var table = new StackPanel { Children = { headers, list } };
        var scroll = new ScrollViewer
        {
            Name = "WebTransferScroll",
            Content = table,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        scroll.ScrollChanged += (_, _) => columns.SetViewportWidth(scroll.Viewport.Width);
        var panel = new Grid
        {
            Name = "WebDownloadsPage",
            RowDefinitions = new RowDefinitions("Auto,Auto,*"),
            Children = { input, notice, scroll },
        };
        Grid.SetRow(notice, 1);
        Grid.SetRow(scroll, 2);
        panel.AttachedToVisualTree += (_, _) =>
        {
            _refreshWebTransferPage = Refresh;
            Refresh();
        };
        panel.DetachedFromVisualTree += (_, _) =>
        {
            if (_refreshWebTransferPage == Refresh) _refreshWebTransferPage = null;
            warningTimer.Stop();
            CancelMotion(notice);
            notice.IsVisible = false;
        };
        Refresh();
        return panel;
    }

    private WebTransferRow BuildWebTransferRow(WebTransfer transfer, WebTableColumns columns)
    {
        var name = WebTableCell("", muted: false);
        var torrent = transfer.TorrentHash != null || transfer.IsQbittorrent;
        var icon = Symbol("LG.Icon.Download", 16);
        if (torrent) icon.Data = LucideIconCatalog.Find("magnet")?.Geometry ?? icon.Data;
        var source = WebTableCell(transfer.IsQbittorrent ? "qBittorrent" : torrent ? "BitTorrent" : "Browser");
        var status = WebTableCell("");
        var percent = WebTableCell("");
        var size = WebTableCell("");
        var down = WebTableCell("");
        var up = WebTableCell("");
        var eta = WebTableCell("");
        var ratio = WebTableCell("");
        var seeds = WebTableCell("");
        var peers = WebTableCell("");
        ToolTip.SetTip(seeds, "Connected seeds / tracker-reported seeds");
        ToolTip.SetTip(peers, "Connected downloading peers / tracker-reported downloading peers");
        var panel = WebTableRow(columns, WebTableName(icon, name), source, status, percent, size, down, up, eta, ratio, seeds, peers);
        var menu = BuildWebTransferMenu(transfer);
        menu.Opened += (_, _) => panel.Classes.Add("web-menu-open");
        menu.Closed += (_, _) => panel.Classes.Remove("web-menu-open");
        panel.ContextMenu = menu;
        return new(panel, name, status, percent, size, down, up, eta, ratio, seeds, peers);
    }

    private ContextMenu BuildWebTransferMenu(WebTransfer transfer)
    {
        var menu = LauncherMenus.Create();
        var start = menu.AddAction("Start", () => _ = ChangeWebTransfer(transfer, transfer.RequestStartAsync), "LG.Icon.Play");
        var stop = menu.AddAction("Stop", () => _ = ChangeWebTransfer(transfer, transfer.RequestStopAsync));
        if (LucideIconCatalog.Find("square") is { } square)
            stop.Icon = new SymbolIcon { Data = square.Geometry, Width = 16, Height = 16 };
        var remove = menu.AddAction("Remove", () => _ = ChangeWebTransfer(transfer, () => ConfirmWebTransferRemoval(transfer)),
            "LG.Icon.Delete");
        menu.AddSeparator();
        var addGame = menu.AddAction("Add game", () => EditGame(new Game
        {
            Title = TransferSuggestedTitle(transfer),
            Path = "",
            SetupTransferId = transfer.Id,
            SetupTransferFolder = transfer.TargetDirectory,
        }, true), "LG.Icon.Plus");
        var target = menu.AddAction("Open target folder", () =>
        {
            if (!transfer.LocalTargetAvailable) return;
            var folder = transfer.HasDedicatedQbittorrentTarget && !transfer.RemotePayloadComplete
                ? Path.GetDirectoryName(transfer.TargetDirectory) ?? transfer.TargetDirectory : transfer.TargetDirectory;
            ShowWebFiles(folder, fromTransfer: true);
        }, "LG.Icon.FolderOpen");
        var open = menu.AddAction("Open in Files", () =>
        {
            if (transfer.Snapshot.OutputPath is { } path) ShowWebFiles(path, fromTransfer: true);
        }, "LG.Icon.FolderOpen");
        menu.Opening += (_, _) =>
        {
            var busy = _webTransferActions.Contains(transfer);
            addGame.IsEnabled = !busy && transfer.LocalTargetAvailable && !_library.Games.Any(game => game.SetupTransferId == transfer.Id);
            start.IsEnabled = !busy && transfer.CanStart;
            stop.IsEnabled = !busy && transfer.CanStop;
            remove.IsEnabled = !busy;
            target.IsEnabled = !busy && transfer.LocalTargetAvailable;
            open.IsVisible = transfer.Snapshot.OutputPath != null;
        };
        return menu;
    }

    private async Task ConfirmWebTransferRemoval(WebTransfer transfer)
    {
        var deleteFiles = false;
        var dialog = new ModalDialog("Remove transfer?", 510);
        var snapshot = transfer.Snapshot;
        dialog.Body.Children.Add(Label($"Remove “{snapshot.Name}” from Downloads?", muted: true));
        if (transfer.IsQbittorrent)
        {
            dialog.Body.Children.Add(Label("Remove keeps torrent files in their current location on the qBittorrent server.", muted: true));
        }
        else if (snapshot.OutputPath == null)
        {
            var retained = Path.Combine(transfer.TargetDirectory, WebTransfers.StagingDirectoryName, "retained");
            dialog.Body.Children.Add(Label($"Remove keeps partial data in {retained}.", muted: true));
        }
        _ = DialogActions(dialog, "Remove", () => dialog.Close(true), defaultAction: false);
        if (transfer.CanDeleteFiles)
        {
            dialog.Footer.Children.Add(ActionButton("Remove and delete files", () =>
            {
                deleteFiles = true;
                dialog.Close(true);
            }, "destructive"));
        }
        if (!await ShowModal(dialog) || _closed) return;
        if (deleteFiles && ArchiveProtectsPath(transfer.Snapshot.OutputPath ?? transfer.TargetDirectory))
        {
            await Notice("Could not delete torrent files", "Wait for the archive operation before changing these files.");
            return;
        }
        await WebTransferQueue.RemoveAsync(transfer, deleteFiles);
        if (_library.Games.FirstOrDefault(game => game.SetupTransferId == transfer.Id) is { } linked)
        {
            var outcome = !deleteFiles && transfer.Snapshot.OutputPath != null ? "Awaiting setup" : "Transfer removed";
            _pendingTransferOutcomes[linked] = (outcome, linked.SetupTransferFolder);
            RefreshLinkedTransferGames();
            if (_pendingTransferOutcomes.Count > 0) _webTransferTimer?.Start();
        }
    }

    private WebTransfer? GameTransfer(Game game) => _webTransfers?.Items.FirstOrDefault(item => item.Id == game.SetupTransferId);

    private static string TransferSuggestedTitle(WebTransfer transfer) => Path.GetFileNameWithoutExtension(transfer.Snapshot.Name).Trim();

    private bool UsesTransferTitle(Game game) => game.SetupTransferId != null &&
        (game.SetupTransferAutoTitle ?? (GameTransfer(game) is { } transfer &&
            String.Equals(game.Title, TransferSuggestedTitle(transfer), StringComparison.Ordinal)));

    private static string PublishedGameFolder(string? output, string fallback) =>
        output == null ? fallback : Directory.Exists(output) ? output : Path.GetDirectoryName(output) ?? fallback;

    private void PrepareTransferGameRow(object? sender, ContainerPreparedEventArgs args)
    {
        if (args.Container is not ListBoxItem row) return;
        if (row.Content is LibraryEntry { HasTransfer: true }) row.Height = double.NaN;
        else row.ClearValue(HeightProperty);
    }

    private bool CanSetUpTransferGame(Game game) => GameTransfer(game) is not { Snapshot.OutputPath: null } transfer ||
        !transfer.IsQbittorrent && transfer.Snapshot.Progress.State is not (WebDownloadState.Active or WebDownloadState.Stopped);

    private string LinkedTransferStatus(Game game)
    {
        var transfer = GameTransfer(game);
        return transfer == null ? game.SetupTransferOutcome ?? "Transfer interrupted" : LinkedTransferStatus(transfer, transfer.Snapshot);
    }

    private static string LinkedTransferStatus(WebTransfer transfer, WebTransferSnapshot snapshot)
    {
        if (snapshot.OutputPath != null) return "Awaiting setup";
        if (transfer.RemotePollingFailed) return DescribeWebTransferState(transfer, snapshot);
        var progress = snapshot.Progress;
        if (progress.State == WebDownloadState.Cancelled && transfer.ShutdownCancellationRequested) return "Transfer interrupted";
        if (progress.State == WebDownloadState.Active && progress.Total > 0)
            return $"Downloading {Math.Clamp(100d * progress.Received / progress.Total.Value, 0, 100):0}%";
        return DescribeWebTransferState(transfer, snapshot);
    }

    private static double? LinkedDownloadProgress(WebTransferSnapshot? snapshot)
    {
        if (snapshot is not { OutputPath: null, Progress: { } progress } ||
            progress.State is not (WebDownloadState.Active or WebDownloadState.Stopped)) return null;
        return progress.Total is > 0 ? Math.Clamp(100d * progress.Received / progress.Total.Value, 0, 100) : 0;
    }

    private void RefreshLinkedTransferGames(bool forceSave = false)
    {
        foreach (var game in _pendingTransferOutcomes.Keys.Where(game => game.SetupTransferId == null || !_library.Games.Contains(game)).ToArray())
            _pendingTransferOutcomes.Remove(game);
        foreach (var game in _library.Games.Where(game => game.SetupTransferId != null))
        {
            var status = game.SetupTransferOutcome ?? "Transfer interrupted";
            var transfer = GameTransfer(game);
            var snapshot = transfer?.Snapshot;
            if (transfer != null && snapshot != null)
            {
                status = LinkedTransferStatus(transfer, snapshot);
                var terminal = snapshot.OutputPath != null || !transfer.IsQbittorrent && snapshot.Progress.State == WebDownloadState.Failed ||
                    (snapshot.Progress.State == WebDownloadState.Cancelled && !transfer.ShutdownCancellationRequested);
                if (terminal && game.SetupTransferOutcome != status)
                {
                    var folder = PublishedGameFolder(snapshot.OutputPath, game.SetupTransferFolder);
                    _pendingTransferOutcomes[game] = (status, folder);
                }
            }
            if (transfer?.RemotePollingFailed != true && _pendingTransferOutcomes.TryGetValue(game, out var pending))
                status = pending.Outcome;
            GetEntry(game).SetTransferStatus(status, LinkedDownloadProgress(snapshot));
            if (_page == Page.Game && _game == game) UpdateGamePlayAction(game, false);
        }
        LinkedTransferChanged?.Invoke();
        if (_pendingTransferOutcomes.Count == 0 || !forceSave && Environment.TickCount64 < _nextTransferSaveAttempt) return;
        var previous = _pendingTransferOutcomes.Keys.ToDictionary(game => game, game => (game.SetupTransferOutcome, game.SetupTransferFolder));
        foreach (var (game, outcome) in _pendingTransferOutcomes)
            (game.SetupTransferOutcome, game.SetupTransferFolder) = outcome;
        if (Save())
        {
            _pendingTransferOutcomes.Clear();
            _nextTransferSaveAttempt = 0;
        }
        else
        {
            _nextTransferSaveAttempt = Environment.TickCount64 + 5000;
            _webTransferTimer?.Start();
            foreach (var (game, outcome) in previous)
                (game.SetupTransferOutcome, game.SetupTransferFolder) = outcome;
        }
    }

    private static string DescribeWebTransferState(WebTransfer transfer, WebTransferSnapshot snapshot)
    {
        var progress = snapshot.Progress;
        if (transfer.RemotePollingFailed) return "qBittorrent unavailable";
        if (transfer.IsQbittorrent && !transfer.RemoteCommandsAvailable && progress.State != WebDownloadState.Failed) return "Connecting";
        if (transfer.HeldForGameplay && progress.State == WebDownloadState.Stopped) return "Paused for gameplay";
        if (transfer.IsQbittorrent && progress.State == WebDownloadState.Stopped && snapshot.OutputPath != null) return "Completed";
        if (transfer.IsQbittorrent && progress.State == WebDownloadState.Active && progress.Total == null)
            return progress.Detail ?? "Finding metadata";
        return DescribeWebTransferState(progress);
    }

    private async Task ChangeWebTransfer(WebTransfer transfer, Func<Task> action)
    {
        if (!_webTransferActions.Add(transfer)) return;
        _refreshWebTransferPage?.Invoke();
        try
        {
            await action();
        }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or
            COMException or TimeoutException or MonoTorrent.TorrentException)
        {
            if (!_closed) await Notice("Could not change transfer", error.Message);
        }
        finally
        {
            _webTransferActions.Remove(transfer);
            if (!_closed)
            {
                WebTransferQueue.PollBrowserDownloads();
                _refreshWebTransferPage?.Invoke();
                if (WebTransferQueue.Items.Any(item => item.Snapshot.Progress.State == WebDownloadState.Active))
                    _webTransferTimer?.Start();
            }
        }
    }

    private static string DescribeWebTransferState(WebDownloadProgress progress) => progress.State switch
    {
        WebDownloadState.Completed => "Completed",
        WebDownloadState.Cancelled => "Cancelled",
        WebDownloadState.Failed => "Failed",
        WebDownloadState.Stopped => "Stopped",
        _ when progress is { Total: null, Detail: not null } => "Finding metadata",
        _ => progress.Detail ?? "Downloading",
    };

    private static string FormatWebTransferRate(long? rate) => rate is { } bytes ? $"{FormatWebTransferSize(bytes)}/s" : "—";

    private static string FormatPeerCount(bool active, int? connected, int? total) =>
        connected.HasValue ? $"{(active ? connected.Value : 0)} / {total?.ToString() ?? "—"}" : "—";

    private static string FormatWebTransferEta(WebDownloadProgress progress)
    {
        if (progress.State != WebDownloadState.Active || progress.DownloadRate is not > 0 ||
            progress.Total is not { } total || total <= progress.Received) return "—";

        var seconds = Math.Ceiling((total - progress.Received) / (double)progress.DownloadRate.Value);
        return seconds switch
        {
            >= 86400 => $"{Math.Floor(seconds / 86400):0} d",
            >= 3600 => $"{Math.Floor(seconds / 3600):0} h {Math.Floor(seconds % 3600 / 60):0} m",
            >= 60 => $"{Math.Floor(seconds / 60):0} m {seconds % 60:0} s",
            _ => $"{seconds:0} s",
        };
    }

    private static string FormatWebTransferSize(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):0.#} TiB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.#} GiB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MiB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.#} KiB",
        _ => $"{bytes} B"
    };

    private async Task StopWebTransfersForCloseAsync()
    {
        _webTransferTimer?.Stop();
        _refreshWebTransferPage = null;
        try
        {
            if (_webTransfers is { } transfers)
            {
                RefreshLinkedTransferGames(forceSave: true);
                await transfers.StopAsync();
                RefreshLinkedTransferGames(forceSave: true);
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Could not stop web transfers: {0}", error.Message);
        }
    }

    private void DisposeWebTransfers() => _ = StopWebTransfersForCloseAsync();

    private sealed record WebTransferRow(Border Panel, TextBlock Name, TextBlock Status, TextBlock Percent, TextBlock Size,
        TextBlock Down, TextBlock Up, TextBlock Eta, TextBlock Ratio, TextBlock Seeds, TextBlock Peers)
    {
        public string? ColumnText(int column) => column == 0 ? Name.Text :
            (Panel.Child as Grid)?.Children.OfType<TextBlock>().FirstOrDefault(cell => Grid.GetColumn(cell) == column)?.Text;
    }
}
