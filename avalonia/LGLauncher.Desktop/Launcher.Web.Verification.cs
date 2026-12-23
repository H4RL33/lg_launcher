using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LGLauncher.Components;
using Microsoft.Web.WebView2.Core;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyWeb(string preview)
    {
        VerifyWebDownloadInterruptions();
        var captures = Path.GetDirectoryName(preview)!;
        VerifyModalCorners(captures);
        await VerifyWebSettings(captures);
        var web = LibrarySurface.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => AutomationProperties.GetName(button) == "Web");
        Require(web != null, "The Web destination was missing from the sidebar.");
        web!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(WebWorkspaceHost.IsVisible && !ContentScroll.IsVisible && _activeWebTab?.Browser == null,
            "The Web workspace did not open with a lazy browser tab.");
        HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(ContentScroll.IsVisible && PageBody.Children.OfType<Grid>().Any(header =>
            header.Children.OfType<TextBlock>().Any(heading => heading.Text == "Library")),
            "Returning to Home did not show the Library section.");
        web.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        await VerifyWebTransferStaging();

        using var lifetime = new CancellationTokenSource();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var serve = ServeWebFixture(listener, lifetime.Token);
        var root = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        try
        {
            var first = _activeWebTab!;
            FocusWebAddress();
            await VerifyWebStartupRecovery(root, first);
            Require(_webAddress!.Text == root + "/one", "The address bar did not retain the opened URL.");

            _webShowBookmarks!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            _webSaveBookmark!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            _webShowBookmarks.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(WebBookmarks.Read(WebDataDirectory).Single() == new WebBookmark("Web fixture one", root + "/one"),
                "Adding a bookmark did not persist its URL and title.");
            GoTo(root + "/two");
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture two" && _webBack?.IsEnabled == true,
                "Navigating in the same tab did not enable Back.");
            ReleaseHistoryButton(forward: false);
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture one" && _webForward?.IsEnabled == true && _page == Page.Web,
                "The mouse Back button did not stay in the browser and return to the previous page.");
            ReleaseHistoryButton(forward: true);
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture two", "The mouse Forward button did not restore the next browser page.");
            _webBack!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture one", "The browser toolbar did not use the same tab history.");
            await VerifyWebAdBlocking(first.Core!);
            SendWebRendererHistoryButton(forward: true);
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture two" && _page == Page.Web,
                "The mouse Forward button did not work over the native WebView2 renderer.");
            SendWebRendererHistoryButton(forward: false);
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture one", "The mouse Back button did not work over the native WebView2 renderer.");
            await VerifyWebBrowserOptions(root, first);
            await VerifyWebProcessRecovery(first);

            AddWebTab();
            var second = _activeWebTab!;
            Require(_webTabs.Count == 2 && second != first && second.Browser == null,
                "Adding a new tab did not preserve the first tab.");
            GoTo(root + "/two");
            await WaitFor(() => second.Core?.DocumentTitle == "Web fixture two", "The second browser tab did not load independently.");
            first.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(first.Core?.DocumentTitle == "Web fixture one" && _webAddress.Text == root + "/one",
                "Selecting the first tab lost its page or address.");

            HomeNav.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            web.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(_activeWebTab == first && first.Core?.DocumentTitle == "Web fixture one",
                "The browser lost its page after navigating through the launcher.");
            var directory = Path.GetDirectoryName(preview)!;
            ToggleWebBookmarks();
            Require(_webBookmarkPanel?.IsVisible == true && _webNativeHost?.IsVisible == false,
                "The bookmark list did not replace the native page surface.");
            var bookmarkPanel = _webBookmarkPanel!;
            if (CanAnimate(bookmarkPanel))
                Require(_viewMotion.ContainsKey(bookmarkPanel), "Bookmarks opened without the view transition.");
            await WaitFor(() => !_viewMotion.ContainsKey(bookmarkPanel), "The bookmark transition did not finish.");
            Capture(Path.Combine(directory, "web-bookmarks.png"));
            CloseWebTab(second);

            _webAddress.Text = "magnet:?xt=urn:btih:0123456789012345678901234567890123456789";
            SubmitWebAddress();
            Require(DialogHost.HasModal && _webNativeHost?.IsVisible == false, "The Magnet link did not open a native launcher confirmation.");
            var magnetDialog = DialogHost.Children.OfType<ModalDialog>().Single();
            UpdateLayout();
            var alwaysOpen = magnetDialog.GetVisualDescendants().OfType<ToggleSwitch>()
                .SingleOrDefault(check => AutomationProperties.GetName(check) == "Always open");
            Require(alwaysOpen?.IsChecked == false, "The Magnet confirmation did not offer an unchecked Always open option.");
            Capture(Path.Combine(directory, "web-magnet-confirmation.png"));
            alwaysOpen!.IsChecked = true;
            DialogHost.DismissTop();
            await WaitFor(() => !_confirmingWebMagnet, "The Magnet confirmation did not dismiss.");
            Require(_webTransfers == null && !_store.Load().Preferences.AlwaysOpenMagnetLinks,
                "Cancelling the Magnet confirmation queued a transfer or remembered Always open.");

            ToggleWebBookmarks();
            await ClickMagnetLink(first.Core!);
            await WaitFor(() => DialogHost.HasModal, "Clicking a Magnet link in a web page did not open the launcher confirmation.");
            DialogHost.DismissTop();
            await WaitFor(() => !_confirmingWebMagnet, "The browser Magnet confirmation did not dismiss.");
            await VerifyAlwaysOpenMagnet(first.Core!, directory);
            GoTo(root + "/file");
            await WaitFor(() => _webTransfers?.Items.Any(item => item.Snapshot.OutputPath != null) == true,
                "The WebView2 download was not published by the Downloads manager.");
            var downloaded = WebTransferQueue.Items.Single().Snapshot.OutputPath!;
            Require(await File.ReadAllTextAsync(downloaded) == WebFixtureDownloadContent,
                "The completed download contents did not match the server response.");
            var expectedSize = $"{Encoding.UTF8.GetByteCount(WebFixtureDownloadContent)} B";
            GoTo(root + "/notes");
            await WaitFor(() => WebTransferQueue.Items.Count(item => item.Snapshot.OutputPath != null) == 2,
                "The second download did not reach the transfer table.");
            var patches = Directory.CreateDirectory(Path.Combine(WebDownloadDirectory, "Patches")).FullName;
            for (var index = 1; index <= 36; index++)
            {
                await File.WriteAllTextAsync(Path.Combine(patches, $"patch-{index:00}.txt"), "File table scroll fixture");
            }
            ShowWebFiles(WebDownloadDirectory);
            await WaitFor(() => _webFilesDirectory == WebDownloadDirectory && _webFilesLoading == null, "Files did not open Downloads.");
            SetWebFileLocation(patches);
            await WaitFor(() => _webFilesDirectory == patches && _webFilesLoading == null, "Files did not open a subfolder.");
            ReleaseHistoryButton(forward: false);
            await WaitFor(() => _webFilesDirectory == WebDownloadDirectory && _webFilesLoading == null && _page == Page.Web,
                "The mouse Back button did not return to the previous Files folder.");
            ReleaseHistoryButton(forward: true);
            await WaitFor(() => _webFilesDirectory == patches && _webFilesLoading == null, "The mouse Forward button did not restore the Files folder.");
            ReleaseHistoryButton(forward: false);
            await WaitFor(() => _webFilesDirectory == WebDownloadDirectory && _webFilesLoading == null, "Files did not reopen Downloads.");
            ShowWebFiles(WebDataDirectory);
            await WaitFor(() => _webFilesDirectory == WebDataDirectory && _webFilesLoading == null, "Files did not navigate after using history.");
            ReleaseHistoryButton(forward: true);
            Require(_webFilesLoading == null && _webFilesDirectory == WebDataDirectory,
                "Opening a different Files folder did not discard the old forward history.");
            ShowWebFiles(WebDownloadDirectory);
            await WaitFor(() => _webFilesDirectory == WebDownloadDirectory && _webFilesLoading == null, "Files did not reopen Downloads.");
            SelectWebView(WebView.Browser);
            GoTo(root + "/one");
            await WaitFor(() => first.Core?.DocumentTitle == "Web fixture one", "The browser could not return after a download.");

            foreach (var (width, height) in new[] { (730, 510), (1230, 805), (1600, 900) })
            {
                Width = width;
                Height = height;
                SelectWebView(WebView.Browser);
                await Task.Delay(160);
                UpdateLayout();
                Require(_webAddress.Bounds.Width > 110 && _webNativeHost!.Bounds.Width > 400,
                    $"The {width}-dip browser toolbar or page viewport did not fit.");
                var rail = WebWorkspaceHost.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "WebToolsRail");
                var tools = ((StackPanel)rail.Child!).Children.OfType<Button>().ToArray();
                Require(tools.Select(AutomationProperties.GetName).SequenceEqual(["Browser", "Downloads", "Files"]) &&
                    tools.All(button => button.Content is SymbolIcon) && tools[0].Bounds.Y < tools[2].Bounds.Y &&
                    rail.Bounds.X > _webNativeHost!.Bounds.Width - 1, "The Web tools did not form an icon rail on the right.");
                Require(_webAddress.TranslatePoint(default, WebWorkspaceHost)!.Value.Y <
                    _webTabScroll!.TranslatePoint(default, WebWorkspaceHost)!.Value.Y &&
                    Math.Abs(_webTabStrip!.Bounds.Width - _webTabScroll.Viewport.Width) < 1,
                    "The address field did not sit above a full-width tab strip.");
                var addressBar = _webBrowser!.GetVisualDescendants().OfType<Grid>().Single(control => control.Name == "WebAddressBar");
                var bookmarkBounds = _webShowBookmarks!.Bounds;
                var gapBelowBookmark = addressBar.Bounds.Height - bookmarkBounds.Bottom;
                Require(bookmarkBounds.Top >= 2 && Math.Abs(bookmarkBounds.Top - gapBelowBookmark) < 1,
                    "The Bookmarks button did not have matching gaps above and below.");
                var newTab = addressBar.Children.OfType<Button>().Single(button => button.Name == "WebNewTab");
                var closeTab = first.Header.Children.OfType<Button>().Single(button => button != first.Select);
                Require(_webAddress.CornerRadius == default && first.Select.CornerRadius == default &&
                    Math.Abs(_webAddress.Bounds.Height - addressBar.Bounds.Height) < 1 &&
                    Math.Abs(first.Select.Bounds.Height - first.Header.Bounds.Height) < 1,
                    "The browser address field and tabs did not fill their bars with square edges.");
                Require(newTab.Content is SymbolIcon && closeTab.Bounds.X > first.Select.Bounds.X &&
                    Math.Abs(closeTab.Bounds.Right - first.Select.Bounds.Right) < 1 &&
                    Math.Abs(closeTab.Bounds.Height - first.Select.Bounds.Height) < 1,
                    "The tab actions were not inside the active tab and address bar.");
                await VerifyWebLinkHover(first.Core!);
                Capture(Path.Combine(directory, $"web-browser-{width}.png"));
                using (var page = File.Create(Path.Combine(directory, $"web-page-{width}.png")))
                {
                    await first.Core!.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, page);
                }

                SelectWebView(WebView.Downloads);
                UpdateLayout();
                var transferRow = VerifyWebTable(_webDownloads!, "WebTransfersAddressBar", "WebTransferHeaders",
                    ["Name", "Source", "Status", "Progress", "Size", "Down Speed", "Up Speed", "ETA", "Ratio", "Seeds", "Peers"], Path.GetFileName(downloaded));
                var transferValues = transferRow.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text).ToArray();
                Require(transferValues.Contains("Browser") && transferValues.Contains("Completed") &&
                    transferValues.Contains("100%") && transferValues.Contains(expectedSize), "The transfer row did not show completed download details.");
                var transferScroll = _webDownloads!.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(control => control.Name == "WebTransferScroll");
                Require(width != 730 || transferScroll.Extent.Width > transferScroll.Viewport.Width + 1,
                    "The transfer table did not scroll horizontally at the narrow window size.");
                Capture(Path.Combine(directory, $"web-downloads-{width}.png"));
                if (width == 730)
                {
                    transferScroll.Offset = new Vector(transferScroll.Extent.Width, 0);
                    UpdateLayout();
                    Capture(Path.Combine(directory, "web-downloads-730-scrolled.png"));
                    transferScroll.Offset = default;
                }
                Require(transferRow.ColumnDefinitions.Count == 11 && !transferRow.GetVisualDescendants().OfType<Button>().Any(),
                    "The transfer table retained a trailing action column.");
                var completedRow = FindWebTableRow(_webDownloads, Path.GetFileName(downloaded));
                InvokeWebFixtureMenu(await OpenWebFixtureMenu(completedRow), "Open in Files");
                ListBox? files = null;
                await WaitFor(() =>
                {
                    files = _webFiles?.GetVisualDescendants().OfType<ListBox>()
                        .SingleOrDefault(control => control.Name == "WebFilesEntries");
                    return files?.SelectedItem != null;
                }, "Open in Files did not select the completed download.");
                var shortcuts = _webFiles!.GetVisualDescendants().OfType<Border>().Single(control => control.Name == "WebFilesQuickAccess");
                Require(_webView == WebView.Files && files!.Bounds.Width > 320 && shortcuts.Bounds.Width >= 100,
                    "Files did not fit the Quick Access sidebar and table in the workspace.");
                UpdateLayout();
                var fileRow = VerifyWebTable(_webFiles!, "WebFilesAddressBar", "WebFilesHeaders",
                    ["Name", "Type", "Size", "Modified"], Path.GetFileName(downloaded));
                var newDirectory = _webFilesView!.NewDirectory;
                var filesAddressBar = _webFiles!.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "WebFilesAddressBar");
                Require(newDirectory.IsEffectivelyVisible && newDirectory.IsEnabled &&
                    newDirectory.TranslatePoint(default, filesAddressBar) is { X: >= 0 } buttonPosition &&
                    buttonPosition.X + newDirectory.Bounds.Width <= filesAddressBar.Bounds.Width,
                    $"New Directory did not fit the Files toolbar at {width} DIPs.");
                var fileValues = fileRow.Children.OfType<TextBlock>().Select(label => label.Text).ToArray();
                Require(fileValues.Length == 3 && fileValues[0] == "TXT file" && fileValues[1] == expectedSize &&
                    !string.IsNullOrWhiteSpace(fileValues[2]) && fileValues[2] != "—",
                    "The file row did not show file type, byte count, and modification time.");
                Capture(Path.Combine(directory, $"web-files-{width}.png"));
            }

            await VerifyWebQuickAccess(patches, directory);
            await VerifyWebFileActions(directory);

            Width = 730;
            Height = 510;
            ShowWebFiles(Path.Combine(patches, "patch-24.txt"));
            await WaitFor(() => _webFilesView?.Entries.SelectedItem is WebFileEntry { Name: "patch-24.txt" } &&
                _webFiles!.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "patch-24.txt"),
                "Files did not scroll to the selected entry in a longer folder.");
            UpdateLayout();
            var fileScroll = _webFilesView!.Entries.GetVisualDescendants().OfType<ScrollViewer>().Single();
            Require(fileScroll.Extent.Height > fileScroll.Viewport.Height && fileScroll.Offset.Y > 0,
                "The file table did not scroll to reveal the selected entry.");
            VerifyWebTable(_webFiles!, "WebFilesAddressBar", "WebFilesHeaders", ["Name", "Type", "Size", "Modified"], "patch-24.txt");
            Capture(Path.Combine(directory, "web-files-scrolling.png"));
            await VerifyWebTransferActions(downloaded, directory);
            await VerifyWebNativePause(root);
            SelectWebView(WebView.Browser);
            var overflowTabs = Enumerable.Range(0, 6).Select(_ => AddWebTab(focusAddress: false)!).ToArray();
            await Task.Delay(100);
            UpdateLayout();
            var tabScroll = _webBrowser!.GetVisualDescendants().OfType<ScrollViewer>().Single(viewer => viewer.Name == "WebTabScroll");
            Require(tabScroll.Extent.Width > tabScroll.Viewport.Width, "Extra tabs did not overflow into the scrollable strip.");
            Capture(Path.Combine(directory, "web-tab-overflow.png"));
            foreach (var tab in overflowTabs) CloseWebTab(tab);
            ToggleWebBookmarks();
            var removeBookmark = _webBookmarkRows!.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Remove bookmark");
            removeBookmark.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(WebBookmarks.Read(WebDataDirectory).Count == 0, "Removing a bookmark did not persist the change.");
            Capture(preview);

            Width = 1230;
            Height = 805;
            await WaitFor(() => ClientSize.Width >= 1200, "The window did not resize for the column controls fixture.");
            SelectWebView(WebView.Downloads);
            VerifyWebColumnSizing(_webDownloads!, "WebTransferHeaders", WebFixtureSlowName, column: 4);
            var longName = $"zz-{new string('W', 38)}.txt";
            await File.WriteAllTextAsync(Path.Combine(patches, longName), "Auto-fit must include virtualized rows.");
            ShowWebFiles(patches);
            await WaitFor(() => _webFilesDirectory == patches && _webFilesLoading == null, "Files could not reopen the fixture for column resizing.");
            Require(!_webFiles!.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == longName),
                "The long filename was visible in the Files auto-fit fixture.");
            VerifyWebColumnSizing(_webFiles, "WebFilesHeaders", "patch-01.txt", column: 2);
            VerifyWebColumnSizing(_webFiles, "WebFilesHeaders", "patch-01.txt", column: 0, minimumFit: 350);
            var resizedTableWindow = (Width, Height);
            var resizedTableSizes = new[] { (730, 510), (1230, 805), (1600, 900) }
                .Select(size => FitVerificationWindow(size.Item1, size.Item2)).Distinct();
            foreach (var size in resizedTableSizes)
            {
                (Width, Height) = size;
                await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 2, "The resized Files table window did not fit.");
                UpdateLayout();
                VerifyWebTable(_webFiles, "WebFilesAddressBar", "WebFilesHeaders", ["Name", "Type", "Size", "Modified"], "patch-01.txt");
                Capture(Path.Combine(directory, $"web-files-resized-{size.Width}.png"));
            }
            (Width, Height) = resizedTableWindow;
            await VerifyWebTransferWarning(directory);
            await VerifyWebDownloadDirectory(root, directory);
        }
        finally
        {
            await StopWebTransfersForCloseAsync();
            await lifetime.CancelAsync();
            await serve;
        }

        void GoTo(string address)
        {
            _webAddress!.Text = address;
            SubmitWebAddress();
        }
    }

    private async Task VerifyWebDownloadDirectory(string root, string captures)
    {
        var original = WebDownloadDirectory;
        var folder = Directory.CreateDirectory(Path.Combine(WebDataDirectory, "Custom downloads fixture")).FullName;
        await ChooseFolder(folder);
        Require(_store.Load().Preferences.WebDownloadsDirectory == folder, "The new download directory was not saved.");

        Navigate(Page.Web);
        SelectWebView(WebView.Files);
        UpdateLayout();
        var downloads = _webFiles!.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Name == "WebFilesQuickAccessDownloads");
        downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => _webFilesDirectory == folder && _webFilesLoading == null, "The Downloads shortcut did not use the new location.");
        Capture(Path.Combine(captures, "web-files-custom-downloads.png"));

        SelectWebView(WebView.Browser);
        NavigateWebAddress(_activeWebTab!, new Uri(root + "/file"));
        await WaitFor(() => WebTransferQueue.Items.Any(item => item.TargetDirectory == folder &&
            item.Snapshot.OutputPath == Path.Combine(folder, "web-fixture.txt")), "A browser download did not use the new directory.");
        Require(await File.ReadAllTextAsync(Path.Combine(folder, "web-fixture.txt")) == WebFixtureDownloadContent,
            "The browser did not publish the downloaded file into the configured directory.");
        await ChooseFolder(original);
        Require(WebDownloadDirectory == original && _store.Load().Preferences.WebDownloadsDirectory == null,
            "Choosing the original download folder did not restore the default.");

        async Task ChooseFolder(string path)
        {
            Navigate(Page.FileViewerSettings);
            UpdateLayout();
            var trigger = PageBody.GetVisualDescendants().OfType<Button>()
                .Single(button => AutomationProperties.GetName(button) == "Launcher downloads directory");
            trigger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => DialogHost.HasModal, "The download directory setting did not open the folder picker.");
            var picker = DialogHost.Children.OfType<ModalDialog>().Single();
            UpdateLayout();
            var address = picker.GetVisualDescendants().OfType<TextBox>().Single(field => field.Name == "WebFilesPath");
            var selectedPath = picker.GetVisualDescendants().OfType<TextBox>().Single(field => field.Name == "WebDownloadFolderPath");
            address.Text = path;
            address.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
            var choose = picker.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Use this folder"));
            await WaitFor(() => selectedPath.Text == path && choose.IsEnabled, "The settings folder picker did not reach the requested directory.");
            choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => WebDownloadDirectory == path, "The download directory setting did not take effect.");
        }
    }

    private async Task VerifyWebTransferWarning(string captures)
    {
        SelectWebView(WebView.Downloads);
        UpdateLayout();
        var input = _webDownloads!.GetVisualDescendants().OfType<TextBox>().Single(field => field.Name == "WebMagnetInput");
        input.Text = "invalid download address";
        input.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
        var warning = _webDownloads.GetVisualDescendants().OfType<Border>().Single(panel => panel.Name == "WebTransferWarning");
        await WaitFor(() => warning.IsVisible && warning.Bounds.Height > 0, "An invalid link did not show a transfer warning.");
        var panel = (Border)warning.Child!;
        Require(Equals(panel.Background, this.FindResource("LG.WarningFill")) &&
            Equals(panel.BorderBrush, this.FindResource("LG.Warning")) &&
            panel.GetVisualDescendants().OfType<SymbolIcon>().Any() &&
            panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text?.Contains("magnet", StringComparison.OrdinalIgnoreCase) == true),
            "The transfer warning did not use the common warning colours, icon, and message.");
        await Task.Delay(200);
        Capture(Path.Combine(captures, "web-transfer-warning.png"));
        await WaitFor(() => !warning.IsVisible, "The transfer warning did not dismiss automatically.");
        input.Clear();
    }

    private const int WebFixtureSlowBytes = 512 * 1024;
    private const string WebFixtureDownloadContent = "Loosey Launcher web download fixture";
    private const string WebFixtureSlowName = "slow-fixture.bin";

    private async Task VerifyWebSettings(string captures)
    {
        var sizes = new[] { (Width: 730, Height: 510), (Width: 1600, Height: 900), (Width: 1230, Height: 805) }
            .Select(size => FitVerificationWindow(size.Width, size.Height)).Distinct();
        await VerifySection("Browser", "Privacy & Security", "Search & Home",
            "Enable uBO Lite", "Enable pop-up blocking", "Show single tab");
        await VerifySection("Transfer Manager", "Built-in torrent engine", "qBittorrent", "Enable DHT");
        await VerifyQbittorrentConnectionDialog(captures);
        await VerifySection("File Viewer", "View", null, "Show hidden files", "Show file extensions");
        Navigate(Page.Home);

        async Task VerifySection(string name, string firstHeading, string? secondHeading, params string[] toggles)
        {
            Navigate(Page.Settings);
            UpdateLayout();
            var entry = PageBody.Children.OfType<Button>().SingleOrDefault(button => AutomationProperties.GetName(button) == name);
            Require(entry != null, $"Settings did not contain {name}.");
            if (name == "Browser")
            {
                var globe = (SymbolIcon)WebNavIcon.Content!;
                var sectionIcon = entry!.GetVisualDescendants().OfType<SymbolIcon>().First();
                Require(sectionIcon.Data == globe.Data, "Browser settings did not use the launcher globe.");
            }
            entry!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            Require(PageTitle.Text == name, $"Settings did not open {name}.");
            var sections = PageBody.GetVisualDescendants().OfType<HeaderedContentControl>().Select(panel => panel.Header).ToArray();
            Require(sections.Contains(firstHeading) && (secondHeading == null || sections.Contains(secondHeading)),
                $"The {name} settings panels were missing.");
            foreach (var label in toggles)
            {
                var toggle = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                    .SingleOrDefault(control => AutomationProperties.GetName(control) == label);
                Require(toggle?.IsChecked == true, $"{label} was not on by default.");
            }
            var inputs = PageBody.GetVisualDescendants().OfType<TextBox>().ToArray();
            Require(inputs.All(field => field.VerticalContentAlignment == Avalonia.Layout.VerticalAlignment.Center),
                $"The text in {name} settings fields was not vertically centered.");
            Button? engines = null;
            if (name == "Browser")
            {
                var homepage = inputs.Single(field => AutomationProperties.GetName(field) == "Default homepage");
                var custom = inputs.Single(field => AutomationProperties.GetName(field) == "Custom search URL");
                Require(custom.IsEffectivelyVisible && !custom.IsEffectivelyEnabled,
                    "The custom URL field was hidden or enabled by default.");
                homepage.Text = "example.test";
                homepage.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                Require(_store.Load().Preferences.WebHomepage == "example.test", "The inline homepage did not save.");
                homepage.Clear();
                homepage.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                engines = PageBody.GetVisualDescendants().OfType<Button>()
                    .Single(button => AutomationProperties.GetName(button) == "Default search engine");
                var icons = engines.ContextMenu!.Items.OfType<MenuItem>().ToDictionary(item => (string)item.Header!, item => item.Icon);
                Require(icons["None"] is SymbolIcon { Data: not null } && icons["Custom"] is SymbolIcon { Data: not null },
                    "The unbranded search-engine choices did not show symbolic icons.");
                Require(new[] { "Google", "DDG", "DDG-NOAI", "Startpage" }.All(name =>
                    icons[name] is Image { Source: Avalonia.Media.Imaging.Bitmap { PixelSize: { Width: 32, Height: 32 } } }),
                    "A search-provider choice did not load its bundled favicon.");
                await ChoosePreference(engines, "Custom");
                Require(custom.IsEffectivelyEnabled, "Choosing Custom did not enable the inline search URL.");
                custom.Text = "https://example.test/?q=%s";
                custom.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                Require(_store.Load().Preferences.WebSearchTemplate == custom.Text, "The custom search URL did not save.");
                custom.Clear();
                custom.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                await ChoosePreference(engines, "None");
                Require(custom.IsEffectivelyVisible && !custom.IsEffectivelyEnabled, "Choosing None hid or enabled the custom URL.");
            }
            else if (name == "Transfer Manager")
            {
                var bind = PageBody.GetVisualDescendants().OfType<TextBox>()
                    .Single(field => AutomationProperties.GetName(field) == "Bind address");
                bind.Text = "127.0.0.1";
                bind.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                Require(_store.Load().Preferences.WebTorrentBindAddress == "127.0.0.1", "The inline bind address did not save.");
                bind.Clear();
                bind.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Enter });
                var numbers = PageBody.GetVisualDescendants().OfType<NumericUpDown>();
                var ratio = numbers.Single(field => AutomationProperties.GetName(field) == "Stop ratio");
                var cap = numbers.Single(field => AutomationProperties.GetName(field) == "Download limit");
                Require(cap.Value == 0 && !_store.Load().Preferences.PauseTransfersDuringGameplay, "Legacy transfer defaults changed.");
                cap.Value = 1024;
                Require(_store.Load().Preferences.WebTorrentDownloadKiB == 1024, "The aggregate download limit did not persist.");
                cap.Value = 0;
                Require(ratio.Value == 1, "The transfer stop ratio did not default to 1.0 in a number spinner.");
                ratio.Value = 1.5m;
                Require(_store.Load().Preferences.WebTorrentStopRatio == 1.5, "Changing the stop ratio did not autosave.");
                ratio.Value = 1;
            }
            foreach (var (width, height) in sizes)
            {
                Width = width;
                Height = height;
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Web settings window did not resize.");
                UpdateLayout();
                Capture(Path.Combine(captures, $"web-settings-{name.Replace(' ', '-').ToLowerInvariant()}-{width}.png"));
                if (engines != null)
                {
                    engines.BringIntoView();
                    UpdateLayout();
                    var menu = (FrostedContextMenu)engines.ContextMenu!;
                    menu.Open(engines);
                    await WaitFor(() => menu.RevealProgress == 1, "The search provider menu did not finish opening.");
                    CaptureControl(menu, Path.Combine(captures, $"web-search-providers-{width}.png"));
                    menu.Close();
                    await WaitFor(() => !menu.IsOpen, "The search provider menu did not finish closing.");
                }
            }
        }
    }

    internal async Task VerifyQbittorrent(string preview)
    {
        Navigate(Page.TransferSettings);
        UpdateLayout();
        await VerifyQbittorrentConnectionDialog(Path.GetDirectoryName(preview)!);
        UpdateLayout();
        Capture(preview);
    }

    private async Task VerifyQbittorrentConnectionDialog(string captures)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        using var lifetime = new CancellationTokenSource();
        listener.Start();
        var fixture = new QbittorrentFixture();
        var serve = ServeWebFixture(listener, lifetime.Token, fixture);
        var profile = Path.Combine(Program.DataDirectory, "library.json");
        var savedProfile = File.ReadAllText(profile);
        var size = (Width, Height);
        try
        {
            var open = PageBody.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Test connection"));
            var useQbittorrent = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(toggle => AutomationProperties.GetName(toggle) == "Use qBittorrent");
            Require(!useQbittorrent.IsEffectivelyEnabled && useQbittorrent.IsChecked == false,
                "A fresh launcher profile could select qBittorrent before saving a connection.");
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(ActiveModDialog is { } active && AutomationProperties.GetName(active) == "qBittorrent connection",
                "Transfer Manager did not open the qBittorrent connection dialog.");
            var dialog = ActiveModDialog!;
            UpdateLayout();
            var address = FieldNamed("WebUI address");
            var username = FieldNamed("Username");
            var password = FieldNamed("Password");
            var status = dialog.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "QbittorrentConnectionStatus");
            var test = dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Test connection"));
            var save = dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Save"));
            Require(password.PasswordChar != '\0' && !password.RevealPassword && !password.IsUndoEnabled,
                "The qBittorrent credential field was not masked or retained undo history.");

            address.Text = "http://nas.example.test:8080/";
            test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(status.IsVisible && status.Text?.Contains("HTTPS", StringComparison.Ordinal) == true,
                "The connection dialog did not explain its WebUI address requirement.");
            UpdateLayout();
            Capture(Path.Combine(captures, "qbittorrent-connection-invalid.png"));

            address.Text = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/qbt";
            username.Text = "fixture";
            password.Text = "wrong password";
            test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => test.IsEnabled && status.IsEffectivelyVisible &&
                status.Text?.StartsWith("The WebUI rejected", StringComparison.Ordinal) == true,
                "The connection dialog did not surface rejected credentials.");
            password.Text = "fixture password";
            test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => test.IsEnabled && status.IsEffectivelyVisible &&
                status.Text == "Connected to qBittorrent 5.3.0. Web API 2.16.2.",
                "The connection dialog did not show both authenticated version values.");
            var sizes = new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) }
                .Select(size => FitVerificationWindow(size.Width, size.Height)).Distinct();
            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The qBittorrent connection dialog window did not resize.");
                UpdateLayout();
                Require(test.IsEffectivelyVisible && dialog.Bounds.Width <= ClientSize.Width && dialog.Bounds.Height <= ClientSize.Height,
                    "The qBittorrent connection dialog did not fit the available window.");
                Capture(Path.Combine(captures, $"qbittorrent-connection-{width}.png"));
            }
            username.Text = "changed";
            Require(!save.IsEnabled, "A previously tested credential enabled Save after an edit.");
            username.Text = "fixture";
            test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => save.IsEnabled, "The authenticated test did not enable Save.");

            var target = Directory.CreateDirectory(Path.Combine(WebDataDirectory, "Qbittorrent fixture")).FullName;
            FieldNamed("Category").Text = "Loosey Launcher";
            FieldNamed("Server download root").Text = "/downloads";
            FieldNamed("Windows download folder").Text = target;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var transferFile = Path.Combine(WebDataDirectory, "qbittorrent.json");
            Require(!DialogHost.HasModal, "Saving the authenticated qBittorrent connection failed. " + status.Text);
            Require(String.IsNullOrEmpty(password.Text) && File.ReadAllText(profile) == savedProfile &&
                !File.ReadAllText(transferFile).Contains("fixture password", StringComparison.Ordinal),
                "Saving the qBittorrent connection did not scrub the field and protect the password.");
            Require(useQbittorrent.IsEffectivelyEnabled && useQbittorrent.IsChecked == false,
                "Saving qBittorrent enabled the backend without the user's switch.");
            useQbittorrent.IsChecked = true;
            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "Transfer Manager did not resize.");
                UpdateLayout();
                Capture(Path.Combine(captures, $"qbittorrent-settings-enabled-{width}.png"));
            }
            await VerifyQbittorrentQueue(target, fixture, captures, sizes);
            await VerifyLocalQbittorrentOffer(captures, sizes, (IPEndPoint)listener.LocalEndpoint);
            useQbittorrent.IsChecked = false;

            TextBox FieldNamed(string name) => dialog.GetVisualDescendants().OfType<TextBox>()
                .Single(field => AutomationProperties.GetName(field) == name);
        }
        finally
        {
            if (ActiveModDialog is { } active && AutomationProperties.GetName(active) == "qBittorrent connection") active.Close();
            (Width, Height) = size;
            lifetime.Cancel();
            await serve;
        }
    }

    private async Task VerifyLocalQbittorrentOffer(string captures, IEnumerable<(int Width, int Height)> sizes, IPEndPoint listening)
    {
        Require(!await IsLocalQbittorrentPortClosed(new Uri($"http://localhost:{listening.Port}/"), CancellationToken.None),
            "A listening loopback endpoint qualified for the startup offer.");
        Require(!await IsLocalQbittorrentPortClosed(new Uri("https://example.net/"), CancellationToken.None),
            "A remote endpoint qualified for the startup offer.");
        using var reserved = new TcpListener(IPAddress.Loopback, 0);
        reserved.Server.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var closed = (IPEndPoint)reserved.Server.LocalEndPoint!;
        Require(await IsLocalQbittorrentPortClosed(new Uri($"http://{closed.Address}:{closed.Port}/"), CancellationToken.None),
            "A closed loopback endpoint did not qualify for the startup offer.");
        Require(await IsLocalQbittorrentPortClosed(new Uri($"http://localhost:{closed.Port}/"), CancellationToken.None),
            "A closed localhost endpoint did not qualify for the startup offer.");
        var offer = ConfirmLocalQbittorrentStart();
        var dialog = ActiveModDialog ?? throw new InvalidOperationException("The qBittorrent startup prompt was missing.");
        foreach (var (width, height) in sizes)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The qBittorrent startup prompt did not resize.");
            UpdateLayout();
            Require(dialog.Bounds.Width <= ClientSize.Width && dialog.Bounds.Height <= ClientSize.Height,
                "The qBittorrent startup prompt did not fit the launcher.");
            Capture(Path.Combine(captures, $"qbittorrent-start-{width}.png"));
        }
        dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Cancel"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!await offer, "Cancelling the qBittorrent startup offer gave consent.");
        offer = ConfirmLocalQbittorrentStart();
        ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Start qBittorrent"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(await offer, "The qBittorrent startup action did not give consent.");
    }

    private async Task VerifyQbittorrentQueue(string target, QbittorrentFixture fixture, string captures,
        IEnumerable<(int Width, int Height)> sizes)
    {
        var profile = new QbittorrentProfile(WebDataDirectory);
        var server = profile.DefaultServer ?? throw new InvalidOperationException("The WebUI settings did not survive a reload.");
        Require(profile.Enabled && WindowsProtectedSecret.Unprotect(server.PasswordBlob) == "fixture password" &&
            server.ToServerPath(Path.Combine(target, "child")) == "/downloads/child" &&
            server.ToLocalPath("/downloads/child/game.exe") == Path.Combine(target, "child", "game.exe") &&
            server.ToLocalPath("/Downloads/child/game.exe") == null &&
            server.ToLocalPath("/downloads-false/child/game.exe") == null &&
            server.ToLocalPath("/downloads/../child/game.exe") == null,
            "qBittorrent failed to round-trip protected credentials or safely translate the mapped folders.");
        var queue = new WebTransfers(target, WebDataDirectory, qbittorrent: profile);
        var existing = Path.Combine(target, "existing.exe");
        await File.WriteAllTextAsync(existing, "Keep this game");
        fixture.ContentPath = "/downloads";
        const string magnet = "magnet:?xt=urn:btih:" + QbittorrentFixture.Hash;
        await queue.AddMagnetAsync(magnet, target);
        var transfer = queue.Items.Single();
        Require(transfer.TargetDirectory == target && Directory.GetDirectories(target).Length == 0 &&
            !transfer.CanDeleteFiles &&
            !queue.IsQbittorrentDownloadIncomplete(existing) && !queue.IsTorrentPayloadActive(existing),
            "qBittorrent used a wrapper folder or protected unrelated files before it knew the magnet payload path.");
        fixture.ContentPath = "/downloads/Torrent folder";
        await queue.PollQbittorrentAsync(force: true);
        Require(queue.IsQbittorrentDownloadIncomplete(Path.Combine(target, "Torrent folder", "game.exe")) &&
            !queue.IsQbittorrentDownloadIncomplete(existing),
            "qBittorrent did not protect the reported contents of a torrent subfolder.");
        fixture.ContentPath = null;
        await queue.PollQbittorrentAsync(force: true);
        Require(transfer.IsQbittorrent && transfer.RemoteCommandsAvailable && fixture.Adds == 1 &&
            transfer.Snapshot.Progress is { State: WebDownloadState.Active, Received: 1, Total: 2 } &&
            queue.IsQbittorrentDownloadIncomplete(Path.Combine(target, "demo.bin")) &&
            queue.IsQbittorrentDownloadIncomplete(Path.Combine(target, "demo.bin.!qB")) &&
            !queue.IsQbittorrentDownloadIncomplete(Path.Combine(target, "Torrent folder")) &&
            !queue.IsQbittorrentDownloadIncomplete(target) && !queue.IsQbittorrentDownloadIncomplete(existing) &&
            !queue.IsTorrentPayloadActive(existing),
            "The qBittorrent magnet did not report its launcher-owned state and progress.");

        var offlineGame = new Game { Title = "A qBittorrent download", SetupTransferId = transfer.Id };
        var previousQueue = _webTransfers;
        var previousSaveAttempt = _nextTransferSaveAttempt;
        _library.Games.Add(offlineGame);
        _webTransfers = queue;
        _pendingTransferOutcomes[offlineGame] = ("Awaiting setup", target);
        _nextTransferSaveAttempt = Int64.MaxValue;
        transfer.RemotePollingFailed = true;
        try
        {
            Require(DescribeWebTransferState(transfer, transfer.Snapshot) == "qBittorrent unavailable",
                "The transfer table reported the wrong outage status.");
            RefreshLinkedTransferGames();
            RenderSidebar();
            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The sidebar did not resize.");
                await WaitFor(() => LibraryGames.GetVisualDescendants().OfType<TextBlock>()
                    .Any(label => label.IsEffectivelyVisible && label.Text == "qBittorrent unavailable"),
                    "The sidebar did not show the outage in place of the cached percentage.");
                Capture(Path.Combine(captures, $"qbittorrent-unavailable-{width}.png"));
            }
        }
        finally
        {
            transfer.RemotePollingFailed = false;
            _webTransfers = previousQueue;
            _pendingTransferOutcomes.Remove(offlineGame);
            _nextTransferSaveAttempt = previousSaveAttempt;
            _library.Games.Remove(offlineGame);
            RenderSidebar();
        }

        try
        {
            await queue.AddMagnetAsync(magnet, target);
            Require(false, "qBittorrent queued a duplicate torrent hash.");
        }
        catch (InvalidOperationException)
        {
            Require(fixture.Adds == 1, "The duplicate reached qBittorrent before launcher validation.");
        }

        await queue.SetGameplayAsync(true);
        Require(transfer.HeldForGameplay && fixture.Stops == 1, "Gameplay did not stop the launcher-owned qBittorrent job.");
        await queue.SetGameplayAsync(false);
        Require(!transfer.HeldForGameplay && fixture.Starts == 1, "Gameplay did not resume the qBittorrent job.");
        await queue.StopAsync();

        profile = new QbittorrentProfile(WebDataDirectory);
        profile.SetEnabled(false);
        profile.SaveServer(new("http://127.0.0.1:1/"), "another fixture", "another password", new Version(5, 3), "", "", "");
        queue = new WebTransfers(target, WebDataDirectory, qbittorrent: profile);
        queue.RestoreQbittorrentJobs();
        Require(queue.IsQbittorrentDownloadIncomplete(Path.Combine(target, "demo.bin")) &&
            !queue.IsQbittorrentDownloadIncomplete(existing),
            "Restoring qBittorrent jobs did not keep protection scoped to the saved payload path.");
        await queue.PollQbittorrentAsync(force: true);
        var restored = queue.Items.Single();
        Require(restored.Id == transfer.Id && restored.RemoteCommandsAvailable && profile.DefaultServer?.Id != server.Id,
            "Changing the default connection or engine lost the original qBittorrent job association.");

        var disconnected = restored.TargetDirectory + "-disconnected";
        Directory.Move(restored.TargetDirectory, disconnected);
        fixture.Complete = true;
        await queue.PollQbittorrentAsync(force: true);
        await WaitFor(() => restored.RemoteLocalIssue != null, "The fixture did not detect the missing mapped payload.");
        Require(restored.Snapshot.Progress.Received == 2 && restored.RemoteCommandsAvailable && !restored.LocalTargetAvailable &&
            restored.Snapshot.OutputPath == null,
            "An unavailable mapped payload hid qBittorrent completion or exposed a missing file.");
        Directory.Move(disconnected, restored.TargetDirectory);
        var payload = Path.Combine(restored.TargetDirectory, "demo.bin");
        await File.WriteAllTextAsync(payload, "OK");
        await queue.PollQbittorrentAsync(force: true);
        await WaitFor(() => restored.Snapshot.OutputPath == payload,
            "qBittorrent could not find the local file after the share became available.");
        Require(!queue.IsQbittorrentDownloadIncomplete(payload) && queue.IsTorrentPayloadActive(payload) &&
            !queue.IsTorrentPayloadActive(existing),
            "A completed seed stayed hidden from local file actions or was not protected from archiving.");

        var confirmation = ConfirmWebTransferRemoval(restored);
        try
        {
            var dialog = DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single();
            foreach (var (width, height) in sizes)
            {
                (Width, Height) = (width, height);
                await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The removal dialog window did not resize.");
                UpdateLayout();
                var actions = dialog.Footer.Children.OfType<Button>().Where(button => button.IsEffectivelyVisible).ToArray();
                Require(actions.Any(button => Equals(button.Content, "Remove")) &&
                    actions.All(button => !Equals(button.Content, "Remove and delete files")) &&
                    dialog.Bounds.Width <= ClientSize.Width && dialog.Bounds.Height <= ClientSize.Height,
                    "The shared qBittorrent removal options did not fit or offered permanent deletion.");
                Capture(Path.Combine(captures, $"qbittorrent-remove-shared-{width}.png"));
            }
        }
        finally
        {
            ClickWebDialogAction("Cancel");
            await confirmation;
        }

        try
        {
            await queue.RemoveAsync(restored, deleteFiles: true);
            Require(false, "qBittorrent accepted file deletion from the shared destination.");
        }
        catch (IOException)
        {
            Require(fixture.Removals == 0, "A request to delete files escaped ownership validation.");
        }
        var completedJob = profile.Jobs.Single();
        await queue.RemoveAsync(restored, deleteFiles: false);
        Require(fixture.Removals == 1 && File.Exists(payload) && File.Exists(existing) && profile.Jobs.Count == 0,
            "Remove did not preserve the qBittorrent payload and retire the saved job.");

        var legacyFolder = "Loosey-" + completedJob.Id;
        var legacyTarget = Directory.CreateDirectory(Path.Combine(target, legacyFolder)).FullName;
        var legacyJob = completedJob with
        {
            LocalTarget = legacyTarget,
            ServerTarget = $"/downloads/{legacyFolder}",
            ContentPath = $"/downloads/{legacyFolder}/demo.bin",
            PayloadComplete = false,
        };
        profile.Put(legacyJob);
        fixture.Restore(legacyJob);
        queue.RestoreQbittorrentJobs();
        await queue.PollQbittorrentAsync(force: true);
        var legacyTransfer = queue.Items.Single();
        Require(legacyTransfer.TargetDirectory == legacyTarget && legacyTransfer.CanDeleteFiles && legacyTransfer.RemoteCommandsAvailable &&
            queue.IsQbittorrentDownloadIncomplete(legacyTarget) && !queue.IsQbittorrentDownloadIncomplete(existing),
            "A saved qBittorrent job with a dedicated folder lost its original path, controls or protection.");
        fixture.Missing = true;
        await queue.PollQbittorrentAsync(force: true);
        Require(queue.Items.Contains(legacyTransfer), "One empty poll discarded a saved transfer.");
        fixture.Missing = false;
        await queue.PollQbittorrentAsync(force: true);
        Require(legacyTransfer.RemoteCommandsAvailable, "The transfer did not recover after a transient empty poll.");
        fixture.Missing = true;
        await queue.PollQbittorrentAsync(force: true);
        await queue.PollQbittorrentAsync(force: true);
        Require(!queue.HasQbittorrentJobs && !queue.Items.Any() && !queue.IsQbittorrentDownloadIncomplete(legacyTarget) &&
            new QbittorrentProfile(WebDataDirectory).Jobs.Count == 0 && fixture.Removals == 1 && File.Exists(payload) &&
            Directory.Exists(legacyTarget), "A remote removal did not retire only the local transfer record.");
        await queue.StopAsync();
    }

    private void VerifyModalCorners(string captures)
    {
        var preferences = _library.Preferences;
        var originalRadius = preferences.WidgetRadius;
        var content = new Border { Background = Brushes.White };
        var footer = new Border { Background = Brushes.White };
        var dialog = new ModalDialog("", 120, content: content, footerPanel: footer) { Height = 100, BoxShadow = default };
        _ = DialogHost.Show(dialog);
        try
        {
            foreach (int? radius in new int?[] { null, ThemeWidgetRadii, 0, 4, 8, 12, 16, 20 })
            {
                preferences.WidgetRadius = radius;
                ApplyWidgetTheme();
                var setting = radius == ThemeWidgetRadii ? "theme" : radius?.ToString() ?? "default";
                var expected = radius == ThemeWidgetRadii ? 12 : radius ?? DefaultWidgetRadius;
                Require(dialog.CornerRadius == new CornerRadius(expected), $"The dialog did not use radius {setting}.");
                var path = Path.Combine(captures, $"modal-corners-{setting}.png");
                content.Opacity = footer.Opacity = 0;
                CaptureControl(dialog, path);
                using var frame = SKBitmap.Decode(path);
                content.Opacity = footer.Opacity = 1;
                CaptureControl(dialog, path);
                using var filled = SKBitmap.Decode(path);
                for (var y = 0; y < frame.Height; y++)
                {
                    for (var x = 0; x < frame.Width; x++)
                    {
                        var reference = frame.GetPixel(x, y);
                        var rendered = filled.GetPixel(x, y);
                        var frameEdge = x == 0 || y == 0 || x == frame.Width - 1 || y == frame.Height - 1;
                        var preservesStroke = !frameEdge || reference.Alpha < 224 || rendered.Red <= reference.Red + 16;
                        Require((reference.Alpha != 0 || rendered.Alpha <= 16) && preservesStroke,
                            $"Modal content crossed the frame at radius {setting} ({x}, {y}).");
                    }
                }
            }
        }
        finally
        {
            dialog.Close();
            preferences.WidgetRadius = originalRadius;
            ApplyWidgetTheme();
        }
    }

    private async Task VerifyWebNativePause(string root)
    {
        SelectWebView(WebView.Browser);
        SetWebAddressText(root + "/slow");
        SubmitWebAddress();
        var queue = WebTransferQueue;
        WebTransfer? slow = null;
        await WaitFor(() =>
        {
            slow = queue.Items.SingleOrDefault(transfer => transfer.Snapshot.Name == WebFixtureSlowName);
            return slow?.Snapshot.Progress is { State: WebDownloadState.Active, Received: > 0 };
        }, "The live WebView2 fixture did not begin downloading.");
        SelectWebView(WebView.Downloads);
        UpdateLayout();
        var row = FindWebTableRow(_webDownloads!, WebFixtureSlowName);
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row), "Stop");
        await WaitFor(() => slow!.Snapshot.Progress.State == WebDownloadState.Stopped && !_webTransferActions.Contains(slow),
            "WebView2 did not pause the running download.");
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row, new Point(row.Bounds.Width - 3, row.Bounds.Height / 2)), "Start");
        await WaitFor(() => slow!.Snapshot.Progress.State == WebDownloadState.Completed, "WebView2 did not resume and complete the download.");
        var saved = await File.ReadAllBytesAsync(slow!.Snapshot.OutputPath!);
        Require(saved.Length == WebFixtureSlowBytes && saved.All(value => value == 65),
            "The resumed WebView2 download did not contain the expected bytes.");
    }

    private async Task VerifyWebTransferStaging()
    {
        var destination = Directory.CreateDirectory(Path.Combine(WebDataDirectory, "Transfer staging fixture")).FullName;
        var queue = new WebTransfers(destination, WebDataDirectory);
        var entry = new WebFileEntry(destination, Path.GetFileName(destination), IsFolder: true);
        var downloads = WebDownloadDirectory;

        try
        {
            var path = queue.ReserveBrowserPath("fixture.txt");
            var staging = Path.GetDirectoryName(path)!;
            var state = WebDownloadState.Active;
            queue.TrackBrowserDownload(path, () => new WebDownloadProgress(12, 12, state), () => state = WebDownloadState.Cancelled,
                () => state = WebDownloadState.Stopped, () => state = WebDownloadState.Active);
            var browser = queue.Items.Single();
            await queue.SetGameplayAsync(true);
            Require(browser.HeldForGameplay && state == WebDownloadState.Stopped, "Gameplay did not pause the browser operation.");
            await queue.SetGameplayAsync(false);
            Require(state == WebDownloadState.Active, "Gameplay did not resume the paused browser operation.");
            await queue.SetGameplayAsync(true);
            await browser.RequestStopAsync();
            await queue.SetGameplayAsync(false);
            Require(state == WebDownloadState.Stopped, "Leaving gameplay restarted a manually stopped operation.");
            await browser.RequestStartAsync();
            Require(IsWebDownloadIncomplete(staging) && BlocksFileOperation(entry),
                "Files did not protect a live transfer staging directory and its destination.");
            var stagingRoot = Path.Combine(destination, WebTransfers.StagingDirectoryName);
            var claim = Path.Combine(Directory.EnumerateDirectories(stagingRoot).Single(), Path.GetFileName(staging));
            using (var heldClaim = new FileStream(claim, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Require(IsWebDownloadIncomplete(staging), "A temporarily unreadable claim exposed a live staging directory.");
            }

            var abandoned = Directory.CreateDirectory(Path.Combine(destination, "legacy.lg-transfer-0123456789abcdef.part")).FullName;
            var recovered = Path.Combine(abandoned, "file.zip.crdownload");
            await File.WriteAllTextAsync(recovered, "Recovered bytes");
            var abandonedEntry = new WebFileEntry(abandoned, Path.GetFileName(abandoned), IsFolder: true);
            Require(!BlocksFileOperation(abandonedEntry), "An unrelated live transfer blocked recovery of a legacy staging directory.");

            await File.WriteAllTextAsync(path, "Fixture data");
            state = WebDownloadState.Completed;
            queue.PollBrowserDownloads();
            Require(queue.Items.Single().Snapshot.Progress.State == WebDownloadState.Completed,
                "The staging fixture did not publish its completed download.");
            Require(!BlocksFileOperation(entry), "Transfer bookkeeping still blocked file operations on a completed destination.");
            Require(!BlocksFileOperation(abandonedEntry) && ResolveWebFilePath(recovered, downloads) == recovered,
                "Files still blocked recovery of an abandoned legacy partial directory.");
            Require(await File.ReadAllTextAsync(recovered) == "Recovered bytes", "Recovery changed the partial download bytes.");

            var renamed = destination + " renamed";
            MoveWebFile(destination, renamed, folder: true);
            Require(File.Exists(Path.Combine(renamed, "fixture.txt")), "Renaming the completed destination lost its download.");
            MoveWebFile(renamed, destination, folder: true);

            var keptPath = queue.ReserveBrowserPath("keep.zip");
            await File.WriteAllTextAsync(keptPath + ".crdownload", "Retained bytes");
            var keptState = WebDownloadState.Stopped;
            queue.TrackBrowserDownload(keptPath, () => new WebDownloadProgress(14, 48, keptState),
                () => keptState = WebDownloadState.Cancelled);
            var kept = queue.Items.Single(item => item.Snapshot.Name == "keep.zip");
            await queue.RemoveAsync(kept, deleteFiles: false);
            await queue.StopAsync();
            var retained = Directory.EnumerateFiles(Path.Combine(stagingRoot, "retained"), "*.partial", SearchOption.AllDirectories).Single();
            Require(!Directory.Exists(Path.GetDirectoryName(keptPath)) && await File.ReadAllTextAsync(retained) == "Retained bytes",
                "Removing and shutting down did not preserve the retained browser partial.");
        }
        finally
        {
            await queue.StopAsync();
        }

        var legacy = Directory.CreateDirectory(Path.Combine(WebDataDirectory, "Legacy staging fixture")).FullName;
        var legacyPartial = Directory.CreateDirectory(Path.Combine(legacy, "pending.lg-transfer-aaaaaaaaaaaaaaaa.part")).FullName;
        var legacySessionId = Guid.NewGuid().ToString("N");
        var legacySession = Directory.CreateDirectory(Path.Combine(legacy, WebTransfers.StagingDirectoryName, "session-" + legacySessionId)).FullName;
        var legacyQueue = new WebTransfers(legacy, WebDataDirectory);
        try
        {
            using (var legacyOwner = new FileStream(Path.Combine(legacySession, ".owner"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await legacyOwner.WriteAsync(Encoding.ASCII.GetBytes($"LG Launcher web transfers 1\n{legacySessionId}\n"));
                await legacyOwner.FlushAsync();
                Require(IsWebDownloadIncomplete(legacyPartial), "Files exposed a partial directory from a live previous-version launcher.");
            }

            var scratch = legacyQueue.ReserveBrowserPath("cleanup.txt");
            await WaitFor(() => !Directory.Exists(legacySession), "A later session did not clean an abandoned private staging directory.");
            legacyQueue.ReleaseBrowserPath(scratch);
            Require(Directory.Exists(legacyPartial) && !IsWebDownloadIncomplete(legacyPartial),
                "Stale cleanup did not leave the visible legacy directory available for recovery.");
        }
        finally
        {
            await legacyQueue.StopAsync();
        }

        bool BlocksFileOperation(WebFileEntry source)
        {
            try
            {
                _ = ValidateWebFileOperationSource(source, downloads);
                return false;
            }
            catch (WebFileInProgressException)
            {
                return true;
            }
        }
    }

    private async Task VerifyWebFileActions(string captures)
    {
        var folder = Directory.CreateDirectory(Path.Combine(WebDataDirectory, "File actions fixture")).FullName;
        var target = Directory.CreateDirectory(Path.Combine(folder, "Target")).FullName;
        var original = Path.Combine(folder, "sample.txt");
        var hidden = Path.Combine(folder, "hidden.txt");
        await File.WriteAllTextAsync(original, "File actions fixture");
        await File.WriteAllTextAsync(hidden, "Hidden file fixture");
        await File.WriteAllTextAsync(Path.Combine(folder, "example.exe"), "Executable confirmation fixture");
        await File.WriteAllTextAsync(Path.Combine(folder, "example.bat"), "@echo off");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);

        await OpenFolder(folder);
        Require(FileRow("hidden.txt").Classes.Contains("web-file-muted"),
            "A hidden file was missing its dim treatment.");
        Require(_webNativeHost?.IsVisible == false && _activeWebTab?.Core?.Settings.IsStatusBarEnabled == false,
            "The native browser or its status popup could still appear over Files.");

        var sample = FileRow("sample.txt");
        var files = _webFilesView!;
        var selected = files.Entries.Items.OfType<WebFileEntry>().Single(entry => entry.FullPath == original);
        files.Entries.SelectedItem = selected;
        UpdateLayout();
        Require(Equals(sample.Background, this.FindResource("LG.WebRowContextTint")),
            "Files did not use the Transfers tint for a selected row.");
        Capture(Path.Combine(captures, "web-files-selection.png"));

        var listing = _webFiles!.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "WebFilesListing");
        Require(PostWebFixtureClick(listing, new Point(32, listing.Bounds.Height - 18), rightClick: false),
            "Could not click empty space in Files.");
        await WaitFor(() => files.Entries.SelectedItem == null && !files.Open.IsEnabled,
            "Clicking empty space did not clear the file selection.");

        files.Entries.SelectedItem = selected;
        files.Entries.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
        Require(files.Entries.SelectedItem == null && !files.Open.IsEnabled, "Escape did not clear the file selection.");

        files.Entries.SelectedItem = selected;
        SelectWebView(WebView.Browser);
        SelectWebView(WebView.Files);
        Require(files.Entries.SelectedItem == null, "The selection persisted after leaving Files.");

        files.Entries.SelectedItem = selected;
        Navigate(Page.Home);
        Navigate(Page.Web);
        Require(files.Entries.SelectedItem == null, "The selection persisted after leaving Web.");

        files.Entries.SelectedItem = files.Entries.Items.OfType<WebFileEntry>().Single(entry => entry.FullPath == hidden);
        var rowMenu = await OpenFileMenu(sample, rightClick: true);
        Require(files.Entries.SelectedItem == null, "Right-clicking a row set a persistent Files selection.");
        Require(sample.Classes.Contains("web-menu-open") && Equals(sample.Background, this.FindResource("LG.WebRowContextTint")),
            "The active Files menu did not use the Transfers tint.");
        Capture(Path.Combine(captures, "web-files-item-menu.png"));
        CaptureControl(rowMenu, Path.Combine(captures, "web-files-context-menu.png"));
        InvokeWebFixtureMenu(rowMenu, "Copy");
        await WaitFor(() => !sample.Classes.Contains("web-menu-open"), "The Files row retained its menu tint after dismissal.");
        Require(files.Entries.SelectedItem == null, "A context action left its file selected.");

        await OpenFolder(target);
        InvokeWebFixtureMenu(await OpenListingMenu(rightClick: true), "Paste");
        var copied = Path.Combine(target, "sample.txt");
        await WaitFor(() => File.Exists(copied) && FileOperationSettled(), "Pasting a copy did not create a file.");
        Require(File.Exists(original) && await File.ReadAllTextAsync(copied) == "File actions fixture", "Copy changed the source or its bytes.");

        InvokeWebFixtureMenu(await OpenFileMenu(FileRow("sample.txt")), "Rename");
        await ApplyFileDialog("renamed.txt", "Rename");
        var renamed = Path.Combine(target, "renamed.txt");
        await WaitFor(() => File.Exists(renamed) && FileOperationSettled(), "Rename did not save the new name.");
        var renamedRow = FileRow("renamed.txt");
        InvokeWebFixtureMenu(await OpenFileMenu(renamedRow), "Cut");
        Require(renamedRow.Classes.Contains("web-file-muted"), "A cut file was missing its dim treatment.");

        var listingMenu = await OpenListingMenu();
        CaptureControl(listingMenu, Path.Combine(captures, "web-files-empty-menu.png"));
        InvokeWebFixtureMenu(listingMenu, "Go Back");
        await WaitFor(() => _webFilesDirectory == folder && _webFilesLoading == null, "The background menu did not navigate back.");
        InvokeWebFixtureMenu(await OpenListingMenu(), "Paste");
        var moved = Path.Combine(folder, "renamed.txt");
        await WaitFor(() => File.Exists(moved) && !File.Exists(renamed) && FileOperationSettled(), "Pasting a cut file did not move it.");

        files.Entries.SelectedItem = files.Entries.Items.OfType<WebFileEntry>().Single(item => item.FullPath == moved);
        files.NewDirectory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ApplyFileDialog("Created", "Create");
        await WaitFor(() => Directory.Exists(Path.Combine(folder, "Created")) && FileOperationSettled(),
            "The Files toolbar did not create a folder while a file was selected.");

        var exeMenu = await OpenFileMenu(FileRow("example.exe"));
        InvokeWebFixtureMenu(exeMenu, "Run");
        await WaitFor(() => DialogHost.HasModal, "Run did not request confirmation.");
        Require(DialogHost.Children.OfType<ModalDialog>().Single().Body.Children.OfType<TextBlock>()
            .Any(label => label.Text?.Contains("example.exe", StringComparison.Ordinal) == true),
            "Run did not identify the selected executable.");
        DialogHost.DismissTop();
        Require(files.Entries.SelectedItem == null, "Cancelling a context-menu Run left its file selected.");

        var executable = FileRow("example.exe");
        var pointer = new Pointer(0, PointerType.Mouse, true);
        var position = executable.TranslatePoint(new Point(12, 12), this) ?? default;
        var released = new PointerReleasedEventArgs(executable, pointer, this, position, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left);
        executable.RaiseEvent(new TappedEventArgs(DoubleTappedEvent, released));
        await WaitFor(() => DialogHost.HasModal, "Double-clicking an executable did not request confirmation.");
        DialogHost.DismissTop();

        var batch = FileRow("example.bat");
        Require(batch.GetVisualDescendants().OfType<SymbolIcon>().Any(icon => Equals(icon.Data, this.FindResource("LG.Icon.Settings"))),
            "Batch scripts did not have the cog icon.");
        InvokeWebFixtureMenu(await OpenFileMenu(batch), "Run");
        await WaitFor(() => DialogHost.HasModal, "Run did not request confirmation for a batch script.");
        DialogHost.DismissTop();

        var deletion = await OpenFileMenu(FileRow("renamed.txt"));
        var delete = deletion.Items.OfType<MenuItem>().Single(item => item.Name == "WebFileDelete");
        Require(Equals(delete.Header, "Delete") && !delete.Classes.Contains("destructive"), "Ordinary Delete was styled as destructive.");
        deletion.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.LeftShift, KeyModifiers = KeyModifiers.Shift });
        Require(Equals(delete.Header, "Destroy") && delete.Classes.Contains("destructive"), "Shift did not switch Delete to Destroy.");
        CaptureControl(deletion, Path.Combine(captures, "web-files-destroy-menu.png"));
        InvokeWebFixtureMenu(deletion, "Destroy");
        await WaitFor(() => DialogHost.HasModal, "Destroy did not request confirmation.");
        Require(File.Exists(moved), "Destroy deleted the file before confirmation.");
        ClickWebDialogAction("Destroy");
        await WaitFor(() => !File.Exists(moved) && FileOperationSettled(), "Confirmed Destroy did not delete the fixture file.");

        Navigate(Page.FileViewerSettings);
        UpdateLayout();
        var showHidden = GetPreferenceToggle("Show hidden files");
        var showExtensions = GetPreferenceToggle("Show file extensions");
        showHidden.IsChecked = showExtensions.IsChecked = false;
        var saved = _store.Load().Preferences;
        Require(saved.HideWebHiddenFiles && saved.HideWebFileExtensions, "The Files visibility settings did not persist.");
        Navigate(Page.Web);
        await OpenFolder(folder);
        Require(!_webFilesView!.Entries.Items.OfType<WebFileEntry>().Any(entry => entry.IsHidden),
            "Turning off Show hidden files left hidden entries in the table.");
        _ = FileRow("sample");
        Navigate(Page.FileViewerSettings);
        UpdateLayout();
        GetPreferenceToggle("Show hidden files").IsChecked = GetPreferenceToggle("Show file extensions").IsChecked = true;
        Navigate(Page.Web);
        await OpenFolder(WebDownloadDirectory);

        bool FileOperationSettled() => !_webFileOperationPending && _webFilesLoading == null;

        ToggleSwitch GetPreferenceToggle(string name) => PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == name);

        Border FileRow(string name)
        {
            UpdateLayout();
            return FindWebTableRow(_webFiles!, name);
        }

        async Task OpenFolder(string path)
        {
            ShowWebFiles(path);
            await WaitFor(() => _webFilesDirectory == path && _webFilesLoading == null, "Files did not navigate to " + path);
            UpdateLayout();
        }

        Task<FrostedContextMenu> OpenFileMenu(Border row, bool rightClick = false)
        {
            var owner = row.GetVisualAncestors().OfType<ListBoxItem>().First();
            return OpenWebFixtureMenu(owner, rightClick ? new Point(32, owner.Bounds.Height / 2) : null);
        }

        Task<FrostedContextMenu> OpenListingMenu(bool rightClick = false)
        {
            var listing = _webFiles!.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "WebFilesListing");
            return OpenWebFixtureMenu(listing, rightClick ? new Point(32, listing.Bounds.Height - 18) : null);
        }

        async Task ApplyFileDialog(string name, string action)
        {
            await WaitFor(() => DialogHost.HasModal, $"The {action} action did not prompt for a name.");
            var dialog = DialogHost.Children.OfType<ModalDialog>().Single();
            dialog.Body.GetVisualDescendants().OfType<TextBox>().Single().Text = name;
            ClickWebDialogAction(action);
        }
    }

    private async Task VerifyWebQuickAccess(string patches, string captures)
    {
        var row = FindWebTableRow(_webFiles!, "Patches");
        var target = row.GetVisualAncestors().Prepend(row).OfType<Control>().First(control => control.ContextMenu != null);
        var folderMenu = await OpenWebFixtureMenu(target);
        CaptureControl(folderMenu, Path.Combine(captures, "web-folder-menu.png"));
        InvokeWebFixtureMenu(folderMenu, "Add to Quick Access");

        Button? pin = null;
        await WaitFor(() =>
        {
            pin = _webFiles!.GetVisualDescendants().OfType<Button>()
                .SingleOrDefault(button => button.Name == "WebFilesQuickAccessPin");
            return pin != null;
        }, "Pinning the folder did not add it to Quick Access.");
        Require(ReadWebQuickAccessPaths().SequenceEqual([patches], StringComparer.OrdinalIgnoreCase),
            "The Quick Access folder was not saved.");
        Require(!_webFiles!.GetVisualDescendants().OfType<Button>().Any(button => button.Name == "WebFilesDownloads"),
            "Files still had a Downloads toolbar button.");
        pin!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => _webFilesDirectory == patches, "The pin did not open the folder.");
        Capture(Path.Combine(captures, "web-quick-access.png"));

        var pinMenu = await OpenWebFixtureMenu(pin);
        InvokeWebFixtureMenu(pinMenu, "Remove from Quick Access");
        Require(ReadWebQuickAccessPaths().Length == 0, "Removing a Quick Access pin did not persist.");
        var downloads = _webFiles.GetVisualDescendants().OfType<Button>()
            .Single(button => button.Name == "WebFilesQuickAccessDownloads");
        downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => _webFilesDirectory == WebDownloadDirectory, "The default Downloads pin did not open its folder.");
    }

    private async Task VerifyAlwaysOpenMagnet(CoreWebView2 browser, string captures)
    {
        await ClickMagnetLink(browser);
        await WaitFor(() => DialogHost.HasModal, "The Magnet link did not prompt before Always open was enabled.");
        var dialog = DialogHost.Children.OfType<ModalDialog>().Single();
        dialog.Body.GetVisualDescendants().OfType<ToggleSwitch>().Single().IsChecked = true;
        dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Add download"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var destination = Directory.CreateDirectory(Path.Combine(WebDataDirectory, "Magnet fixture folder")).FullName;
        var childFolder = Directory.CreateDirectory(Path.Combine(destination, "Subfolder")).FullName;
        await File.WriteAllTextAsync(Path.Combine(destination, "file.txt"), "File picker fixture");
        await VerifyWebFolderPicker(destination, childFolder, Path.Combine(captures, "web-download-folder-picker.png"));
        await WaitFor(() => _webView == WebView.Downloads && _webTransfers?.Items.Count == 1,
            "Confirming the Magnet link and its folder did not queue it.");
        Require(_store.Load().Preferences.AlwaysOpenMagnetLinks, "Confirming Always open did not save the choice to the profile.");
        var transfer = WebTransferQueue.Items.Single();
        Require(transfer.TargetDirectory == childFolder, "The transfer lost its picked destination.");
        await WaitFor(() => transfer.Stage is { } stage && Directory.Exists(stage),
            "The pending torrent did not create a visible partial directory.");
        var partial = transfer.Stage!;
        Require(Path.GetDirectoryName(partial) == childFolder && WebTransfers.IsIncompletePath(partial),
            "The pending torrent did not use a protected partial directory in the chosen destination.");
        var transferRow = FindWebTableRow(_webDownloads!, transfer.Snapshot.Name);
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(transferRow), "Open target folder");
        await WaitFor(() => _webView == WebView.Files && _webFilesDirectory == childFolder, "The transfer menu ignored the picked folder.");
        await WaitFor(() => _webFilesView!.Entries.Items.OfType<WebFileEntry>().Any(entry => entry.FullPath == partial),
            "Files did not show the pending torrent's directory.");
        _webFilesView!.Entries.SelectedItem = _webFilesView.Entries.Items.OfType<WebFileEntry>().Single(entry => entry.FullPath == partial);
        Require(!_webFilesView.Open.IsEnabled, "Files could open a pending torrent's protected directory.");
        Navigate(Page.Home);
        Navigate(Page.Web);
        SelectWebView(WebView.Browser);
        SelectWebView(WebView.Files);
        Require(WebTransferQueue.Items.Contains(transfer) && transfer.Snapshot.Progress.State == WebDownloadState.Active &&
            Directory.Exists(partial), "Moving between launcher views interrupted the pending torrent.");
        ReleaseHistoryButton(forward: false);
        Require(_webView == WebView.Downloads, "The selected torrent folder did not keep Downloads in history.");
        await WebTransferQueue.RemoveAsync(transfer, deleteFiles: false);
        await VerifyWebFolderPickerToolbar(destination, captures);

        SelectWebView(WebView.Browser);
        await ClickMagnetLink(browser);
        await WaitFor(() => DialogHost.Children.OfType<ModalDialog>().Any(dialog =>
            AutomationProperties.GetName(dialog) == "Choose download folder"), "Always open did not go straight to the folder picker.");
        DialogHost.DismissTop();
        await WaitFor(() => !_confirmingWebMagnet, "The folder picker did not dismiss.");
        Require(WebTransferQueue.Items.Count == 0, "Cancelling the folder picker still queued the torrent.");

        SelectWebView(WebView.Downloads);
        var input = _webDownloads!.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "WebMagnetInput");
        input.Text = "magnet:?xt=urn:btih:0123456789012345678901234567890123456789";
        var add = _webDownloads.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "WebAddMagnet");
        add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await VerifyWebFolderPicker(destination, childFolder);
        await WaitFor(() => WebTransferQueue.Items.Count == 1, "Adding a Magnet from Downloads did not use the folder picker.");
        Require(WebTransferQueue.Items.Single().TargetDirectory == childFolder, "Downloads ignored the selected folder.");
        await WebTransferQueue.RemoveAsync(WebTransferQueue.Items.Single(), deleteFiles: false);

        Navigate(Page.Behaviour);
        UpdateLayout();
        var preference = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == "Always open Magnet links");
        Require(preference.IsChecked == true, "App Behaviour did not reflect the saved Always open choice.");
        preference.IsChecked = false;
        Require(!_store.Load().Preferences.AlwaysOpenMagnetLinks, "The App Behaviour setting did not restore confirmation.");

        Navigate(Page.Web);
        SelectWebView(WebView.Browser);
        await ClickMagnetLink(browser);
        await WaitFor(() => DialogHost.HasModal, "Turning off Always open did not restore the Magnet confirmation.");
        DialogHost.DismissTop();
        await WaitFor(() => !_confirmingWebMagnet, "The restored Magnet confirmation did not dismiss.");
    }

    private async Task VerifyWebFolderPickerToolbar(string destination, string captures)
    {
        const string title = "Choose download folder";
        var originalSize = (Width, Height);
        var sizes = new[] { (730, 510), (1230, 805), (1600, 900) }
            .Select(size => FitVerificationWindow(size.Item1, size.Item2)).Distinct();
        try
        {
            foreach (var size in sizes)
            {
                (Width, Height) = size;
                await WaitFor(() => Math.Abs(ClientSize.Width - size.Width) < 2, "The launcher did not resize for the folder picker.");
                var selection = PickLocalPath(title, destination, fileType: null, downloadFolder: true);
                var picker = DialogHost.Children.OfType<ModalDialog>().Single(dialog => AutomationProperties.GetName(dialog) == title);
                var toolbar = picker.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "WebFilesAddressBar");
                var create = toolbar.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "WebFilesCreateDirectory");
                await WaitFor(() => create.IsEnabled, "The folder picker did not finish loading its toolbar.");
                UpdateLayout();
                Require(create.IsEffectivelyVisible && create.TranslatePoint(default, this) is { X: >= 0 } position &&
                    position.X + create.Bounds.Width <= ClientSize.Width + 1,
                    $"New Directory did not fit the folder picker toolbar at {size.Width} DIPs.");
                Capture(Path.Combine(captures, $"web-folder-picker-toolbar-{size.Width}.png"));
                DialogHost.DismissTop();
                Require(await selection == null, "Dismissing the toolbar fixture selected a folder.");
            }
        }
        finally
        {
            (Width, Height) = originalSize;
        }
        await WaitFor(() => Math.Abs(ClientSize.Width - originalSize.Width) < 2, "The folder picker did not restore its window width.");
    }

    private async Task VerifyWebFolderPicker(string destination, string childFolder, string? preview = null)
    {
        ModalDialog? picker = null;
        await WaitFor(() =>
        {
            picker = DialogHost.Children.OfType<ModalDialog>().SingleOrDefault(dialog =>
                AutomationProperties.GetName(dialog) == "Choose download folder");
            return picker != null;
        }, "The folder picker did not open.");
        UpdateLayout();
        Require(!picker!.GetVisualDescendants().OfType<TextBlock>().Any(label =>
            label.Text == "Choose download folder" && label.IsEffectivelyVisible), "The folder picker still showed its title.");
        var path = picker.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "WebFilesPath");
        var newDirectory = picker.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "WebFilesCreateDirectory");
        var footer = picker.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "WebDownloadFolderFooter");
        var selectedPath = footer.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "WebDownloadFolderPath");
        var cancel = footer.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Cancel"));
        var choose = footer.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use this folder"));
        Require(selectedPath.IsReadOnly && selectedPath.TranslatePoint(default, footer) is { } pathPosition &&
            cancel.TranslatePoint(default, footer) is { } cancelPosition && choose.TranslatePoint(default, footer) is { } choosePosition &&
            pathPosition.X < cancelPosition.X && cancelPosition.X < choosePosition.X, "The picker footer did not place the path before its actions.");
        var height = picker.Bounds.Height;
        Require(height > 0 && Math.Abs(height - picker.Height) < 1, "The folder picker did not have a fixed height.");
        var go = picker.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "WebFilesGo");
        path.Text = destination;
        go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var entries = picker.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "WebFilesEntries");
        var listing = picker.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "WebFilesListing");
        var moving = listing.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "WebFilesListingContent");
        var filePath = Path.Combine(destination, "file.txt");
        await WaitFor(() => entries.Items.OfType<WebFileEntry>().Any(item => item.FullPath == childFolder && item.IsFolder) &&
            entries.Items.OfType<WebFileEntry>().Any(item => item.FullPath == filePath && !item.IsFolder),
            "The folder picker did not list the folder and the file.");
        Require(selectedPath.Text == destination, "The footer did not show the current folder.");
        Require(newDirectory.IsEnabled && AutomationProperties.GetName(newDirectory) == "New Directory",
            "The picker toolbar did not expose New Directory for the current folder.");
        if (preview != null)
        {
            await WaitFor(() => !_viewMotion.ContainsKey(moving), "The picker navigation did not settle.");
            Capture(preview);
            var folderRow = FindWebTableRow(entries, Path.GetFileName(childFolder)).FindAncestorOfType<ListBoxItem>()!;
            var folderMenu = await OpenWebFixtureMenu(folderRow, new Point(16, folderRow.Bounds.Height / 2));
            Require(folderMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Add to Quick Access")),
                "The picker folder menu did not offer Quick Access.");
            folderMenu.Close();
            await WaitFor(() => !folderMenu.IsOpen, "The picker folder menu did not close.");
            var fileRow = FindWebTableRow(entries, "file.txt").FindAncestorOfType<ListBoxItem>()!;
            var fileMenu = await OpenWebFixtureMenu(fileRow, new Point(16, fileRow.Bounds.Height / 2));
            Require(new[] { "Rename", "Copy", "Cut", "Delete" }.All(action =>
                fileMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, action))),
                "The picker file menu did not offer the Files commands.");
            CaptureControl(fileMenu, Path.Combine(Path.GetDirectoryName(preview)!, "web-picker-file-menu.png"));
            InvokeWebFixtureMenu(fileMenu, "Copy");
            await WaitFor(() => !fileMenu.IsOpen, "The picker file menu did not close.");
            entries.SelectedItem = entries.Items.OfType<WebFileEntry>().Single(item => item.FullPath == filePath);
            entries.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Require(DialogHost.Children.Contains(picker) && selectedPath.Text == destination,
                "Activating a file in folder mode changed or confirmed the folder.");
        }

        entries.SelectedItem = entries.Items.OfType<WebFileEntry>().Single(item => item.FullPath == childFolder);
        entries.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        await WaitFor(() => path.Text == childFolder && selectedPath.Text == childFolder && choose.IsEnabled,
            "The picker footer did not update after navigating into the subfolder.");
        if (CanAnimate(moving))
            Require(moving.RenderTransform is TranslateTransform { X: > 0 }, "Entering a picker folder did not slide left.");
        UpdateLayout();
        Require(Math.Abs(picker.Bounds.Height - height) < 1, "The folder picker resized during navigation.");

        if (preview != null)
        {
            await WaitFor(() => !_viewMotion.ContainsKey(moving), "The picker navigation did not settle.");
            var backgroundMenu = await OpenWebFixtureMenu(listing, new Point(16, listing.Bounds.Height / 2));
            Require(new[] { "Paste", "New Directory", "Go Back" }.All(action =>
                backgroundMenu.Items.OfType<MenuItem>().Any(item => Equals(item.Header, action) && item.IsEnabled)),
                "The picker background menu did not offer Paste, New Directory, and Go Back.");
            CaptureControl(backgroundMenu, Path.Combine(Path.GetDirectoryName(preview)!, "web-picker-background-menu.png"));
            InvokeWebFixtureMenu(backgroundMenu, "Paste");
            var copied = Path.Combine(childFolder, "file.txt");
            await WaitFor(() => File.Exists(copied) && entries.Items.OfType<WebFileEntry>().Any(entry => entry.FullPath == copied),
                "Pasting from the picker menu did not copy and display the file.");
            newDirectory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var prompt = DialogHost.Children.OfType<ModalDialog>().Single(dialog => dialog != picker);
            prompt.Body.GetVisualDescendants().OfType<TextBox>().Single().Text = "New fixture folder";
            prompt.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Create"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var created = Path.Combine(childFolder, "New fixture folder");
            await WaitFor(() => Directory.Exists(created) && entries.Items.OfType<WebFileEntry>()
                    .Any(entry => entry.FullPath == created && entry.IsFolder),
                "The picker toolbar did not create and display the folder.");
            var message = picker.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Name == "WebFilesMessage");
            path.Text = Path.Combine(childFolder, "Unavailable fixture folder");
            go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => message.Text == "The folder or file could not be found.", "The picker did not report an unavailable folder.");
            Require(!newDirectory.IsEnabled, "The picker could create a directory under an unavailable folder.");
            path.Text = childFolder;
            go.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => newDirectory.IsEnabled, "New Directory did not return after reopening the folder.");

            var view = _webView;
            ReleaseHistoryButton(forward: false);
            await WaitFor(() => selectedPath.Text == destination, "Mouse Back did not return to the previous picker folder.");
            if (CanAnimate(moving))
                Require(moving.RenderTransform is TranslateTransform { X: < 0 }, "Going back in the picker did not slide right.");
            ReleaseHistoryButton(forward: true);
            await WaitFor(() => selectedPath.Text == childFolder && choose.IsEnabled && _webView == view,
                "Mouse Forward did not restore the picker folder independently of the launcher.");
        }

        choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private async Task VerifyWebTransferActions(string downloaded, string captures)
    {
        const string name = "pending-fixture.zip";
        var queue = WebTransferQueue;
        var path = queue.ReserveBrowserPath(name);
        var partial = path + ".crdownload";
        await File.WriteAllTextAsync(partial, "Partial transfer fixture");
        var state = WebDownloadState.Active;
        var knownSize = true;
        var received = 256;
        queue.TrackBrowserDownload(path, () => new WebDownloadProgress(received, knownSize ? 1024 : null, state, DownloadRate: 128),
            () => state = WebDownloadState.Cancelled, () => state = WebDownloadState.Stopped, () => state = WebDownloadState.Active);
        var pending = queue.Items.Single(transfer => transfer.Snapshot.Name == name);
        queue.PollBrowserDownloads();

        SelectWebView(WebView.Downloads);
        UpdateLayout();
        var row = FindWebTableRow(_webDownloads!, name);
        Require(!row.GetVisualDescendants().OfType<ProgressBar>().Any(), "The transfer row still showed a progress bar.");
        var headings = _webDownloads!.GetVisualDescendants().OfType<TextBlock>().Select(label => label.Text);
        Require(new[] { "Down Speed", "Up Speed", "ETA", "Ratio" }.All(headings.Contains),
            "The transfer table did not show all four detail columns.");
        Require(!row.GetVisualDescendants().OfType<Button>().Any(button => AutomationProperties.GetName(button) == "Stop transfer"),
            "The transfer row still rendered an inline Stop action.");
        var cells = (Grid)row.Child!;
        var progress = cells.Children.OfType<TextBlock>().Single(cell => Grid.GetColumn(cell) == 3);
        await WaitFor(() => progress.Text == "25%" && cells.Children.OfType<TextBlock>().Any(cell => cell.Text == "128 B/s") &&
            cells.Children.OfType<TextBlock>().Any(cell => cell.Text == "6 s"), "Transfer percentage, speed, and ETA were not shown.");
        Capture(Path.Combine(captures, "web-transfer-progress.png"));
        knownSize = false;
        await WaitFor(() => progress.Text == "—",
            "A transfer with unknown size did not show a dash in the Progress cell.");
        Capture(Path.Combine(captures, "web-transfer-metadata-progress.png"));
        knownSize = true;
        var menu = await OpenWebFixtureMenu(row, new Point(3, row.Bounds.Height / 2));
        Require(menu.Items.OfType<MenuItem>().Where(item => item.IsVisible).Select(item => item.Header as string)
            .SequenceEqual(["Start", "Stop", "Remove", "Add game", "Open target folder"]), "The transfer menu actions changed.");
        Require(menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Start")).IsEnabled == false,
            "Start was enabled for a running transfer.");
        Require(row.Classes.Contains("web-menu-open") &&
            !menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Remove")).Classes.Contains("destructive"),
            "The transfer row or Remove action used the wrong active styling.");
        CaptureControl(menu, Path.Combine(captures, "web-transfer-menu.png"));
        Capture(Path.Combine(captures, "web-transfer-menu-selection.png"));
        InvokeWebFixtureMenu(menu, "Stop");
        await WaitFor(() => pending.Snapshot.Progress.State == WebDownloadState.Stopped && !_webTransferActions.Contains(pending),
            "Stopping the transfer did not update the queue.");
        Require(File.Exists(partial), "Stopping the transfer discarded its partial file.");
        var scroll = _webDownloads!.GetVisualDescendants().OfType<ScrollViewer>().Single(control => control.Name == "WebTransferScroll");
        scroll.Offset = new Vector(scroll.Extent.Width, 0);
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row, new Point(row.Bounds.Width - 3, row.Bounds.Height / 2)), "Start");
        await WaitFor(() => pending.Snapshot.Progress.State == WebDownloadState.Active && !_webTransferActions.Contains(pending),
            "Starting the transfer did not resume it.");

        var metric = cells.Children.OfType<TextBlock>().Single(cell => cell.Text == "128 B/s");
        var metricPoint = metric.TranslatePoint(new Point(metric.Bounds.Width / 2, metric.Bounds.Height / 2), row);
        Require(metricPoint != null, "The download speed cell was outside the row.");
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row, metricPoint), "Open target folder");
        await WaitFor(() => _webView == WebView.Files && _webFilesDirectory == WebDownloadDirectory,
            "Open target folder did not open the transfer destination in Files.");

        ReleaseHistoryButton(forward: false);
        Require(_webView == WebView.Downloads, "Mouse Back did not return to Downloads after Open target folder.");
        ReleaseHistoryButton(forward: true);
        await WaitFor(() => _webView == WebView.Files && _webFilesDirectory == WebDownloadDirectory && _webFilesLoading == null,
            "Mouse Forward did not reopen the target folder.");
        ReleaseHistoryButton(forward: false);

        var pendingGame = await LinkTransferToGame(row, pending);
        Require(!PlayGame.IsEnabled && pendingGame.Path == "" && GetEntry(pendingGame).TransferStatus == "Downloading 25%",
            "A pending transfer exposed Play or failed to show sidebar progress.");
        Launch(pendingGame);
        Require(!_playing.Contains(pendingGame.Id) && !DialogHost.HasModal, "The launch command bypassed pending setup.");
        pendingGame.SteamId = 2147483644;
        WriteTransferArtwork("portraits", 180, 180);
        WriteTransferArtwork("icons", 32, 32);
        InvalidateEntry(pendingGame);
        Navigate(Page.LibrarySettings);
        UpdateLayout();
        var blurSwitch = PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == "Blur unfinished downloads");
        var blurStrength = PageBody.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Download blur strength");
        Require(blurSwitch.IsChecked == true && AutomationProperties.GetHelpText(blurStrength) == "Current value 50%",
            "Download blur did not default to the softer strength.");
        blurSwitch.IsChecked = false;
        Require(!blurStrength.IsEffectivelyEnabled, "Turning off download blur left its strength picker enabled.");
        blurStrength.BringIntoView();
        UpdateLayout();
        Capture(Path.Combine(captures, "download-blur-disabled.png"));
        blurSwitch.IsChecked = true;
        Require(blurStrength.IsEffectivelyEnabled, "Turning on download blur did not enable its strength picker.");
        var settingsSize = (Width, Height);
        foreach (var (width, height) in new[] { (730, 510), (1230, 805), (1600, 900) }
            .Select(size => FitVerificationWindow(size.Item1, size.Item2)).Distinct())
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The download blur settings did not resize.");
            blurStrength.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(captures, $"download-blur-settings-{width}.png"));
        }
        (Width, Height) = settingsSize;
        UpdateLayout();
        await ChoosePreference(blurStrength, "100%");
        blurSwitch.IsChecked = false;
        blurSwitch.IsChecked = true;
        Require(AutomationProperties.GetHelpText(blurStrength) == "Current value 100%",
            "Toggling download blur discarded the selected strength.");
        Navigate(Page.Home);
        var homeLibrary = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
        var initialSize = ClientSize;
        var sizes = new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) }
            .Select(size => FitVerificationWindow(size.Width, size.Height)).Distinct();
        foreach (var (width, height) in sizes)
        {
            Width = width;
            Height = height;
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The linked game fixture could not resize.");
            UpdateLayout();
            homeLibrary.BringIntoView();
            await WaitFor(() => homeLibrary.GetVisualDescendants().OfType<GameCard>()
                .Any(card => card.Title == pendingGame.Title && card.Artwork != null),
                "The downloading game's cached portrait did not load on Home.");
            var gameCard = homeLibrary.GetVisualDescendants().OfType<GameCard>().Single(card => card.Title == pendingGame.Title);
            var tileProgress = gameCard.GetVisualDescendants().OfType<ProgressBar>().SingleOrDefault(bar => bar.Name == "DownloadProgressBar");
            Require(tileProgress != null, "The linked game's tile did not expose a progress bar to automation.");
            await WaitFor(() => tileProgress is { IsEffectivelyVisible: true, Value: 25 } ||
                tileProgress is { IsEffectivelyVisible: false }, "The linked game's tile progress did not settle at 25%.");
            Require(tileProgress is { IsEffectivelyVisible: true, Value: 25 } &&
                tileProgress.Foreground is ISolidColorBrush { Color.R: > 150, Color.B: < 135 },
                $"The linked game's progress bar used value {tileProgress?.Value}, brush {tileProgress?.Foreground}, " +
                $"visibility {tileProgress?.IsEffectivelyVisible}, card progress {gameCard.DownloadProgress} and card brush {gameCard.DownloadProgressBrush}.");
            var portrait = gameCard.GetVisualDescendants().OfType<Grid>().Single(frame => frame.Name == "PortraitFrame");
            var progressPosition = tileProgress!.TranslatePoint(default, portrait)!.Value;
            var rightInset = portrait.Bounds.Width - progressPosition.X - tileProgress.Bounds.Width;
            var bottomInset = portrait.Bounds.Height - progressPosition.Y - tileProgress.Bounds.Height;
            Require(progressPosition.X >= 4 && Math.Abs(progressPosition.X - rightInset) < 1 &&
                Math.Abs(progressPosition.X - bottomInset) < 1,
                $"The tile progress bar ({tileProgress.Bounds.Width:0.##} DIPs) did not fit its {portrait.Bounds.Width:0.##}-DIP portrait. " +
                $"Insets were {progressPosition.X:0.##} left, {rightInset:0.##} right and {bottomInset:0.##} bottom.");
            VerifyTransferArtwork(gameCard, $"transfer-portrait-{width}.png");
            var item = LibraryGames.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.Content is LibraryEntry entry && entry.Game == pendingGame);
            var statusText = item.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == "Downloading 25%");
            Require(statusText.TranslatePoint(new Point(0, statusText.Bounds.Height), item) is { } bottom &&
                bottom.Y <= item.Bounds.Height, "The sidebar clipped a linked game's download progress.");
            var icon = item.GetVisualDescendants().OfType<Image>().Single();
            await WaitFor(() => icon.Source != null, "The linked game could not load its Steam icon without an executable.");
            VerifyTransferArtwork(icon, $"transfer-icon-{width}.png");
            Capture(Path.Combine(captures, $"transfer-game-{width}.png"));
        }
        var liveCard = homeLibrary.GetVisualDescendants().OfType<GameCard>().Single(card => card.Title == pendingGame.Title);
        var liveProgress = liveCard.GetVisualDescendants().OfType<ProgressBar>().Single(bar => bar.Name == "DownloadProgressBar");
        received = 768;
        await WaitFor(() => liveProgress.Value == 75 && GetEntry(pendingGame).TransferStatus == "Downloading 75%",
            "The existing portrait and sidebar row did not update together when the linked download progressed.");
        VerifyTransferArtwork(liveCard, "transfer-portrait-75-percent.png", 5, 7);
        knownSize = false;
        await WaitFor(() => liveProgress is { IsEffectivelyVisible: true, Value: 0 },
            "The portrait did not keep an empty progress bar while the transfer size was unknown.");
        knownSize = true;
        received = 256;

        Navigate(Page.LibrarySettings);
        UpdateLayout();
        PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == "Blur unfinished downloads").IsChecked = false;
        var savedBlur = _store.Load().Preferences;
        Require(savedBlur.DisableDownloadArtworkBlur && savedBlur.DownloadArtworkBlurStrength == 100,
            "The disabled blur state and selected strength did not persist together.");
        Navigate(Page.Home);
        homeLibrary = PageBody.Children.OfType<ItemsControl>().Single(view => view.Name == "HomeLibraryGrid");
        homeLibrary.BringIntoView();
        await WaitFor(() => homeLibrary.GetVisualDescendants().OfType<GameCard>().Any(card =>
            card.Title == pendingGame.Title && card.MonochromeArtwork != null && card.DownloadProgress == 25),
            "The unblurred download portrait did not load after changing the setting.");
        var unblurredCard = homeLibrary.GetVisualDescendants().OfType<GameCard>().Single(card => card.Title == pendingGame.Title);
        VerifyTransferArtwork(unblurredCard, "transfer-portrait-blur-off.png", blurEnabled: false);

        var archived = new Game { Title = "Archived artwork fixture", SteamId = pendingGame.SteamId, Archive = new GameArchiveRecord() };
        var archivedEntry = GetEntry(archived);
        try
        {
            await WaitFor(() => archivedEntry.SidebarIcon is Bitmap, "The archived game's cached icon did not load.");
            var archivedIcon = (Bitmap)archivedEntry.SidebarIcon!;
            var archiveCapture = Path.Combine(captures, "transfer-archived-icon.png");
            archivedIcon.Save(archiveCapture, PngBitmapEncoderOptions.Default);
            using var bitmap = SKBitmap.Decode(archiveCapture);
            var gray = bitmap.GetPixel(bitmap.Width / 2, bitmap.Height / 2);
            Require(gray.Red == gray.Green && gray.Green == gray.Blue, "The archived game's icon did not stay grayscale.");
        }
        finally
        {
            archivedEntry.DisposeIcon();
            InvalidateEntry(archived);
        }

        Width = initialSize.Width;
        Height = initialSize.Height;
        await WaitFor(() => Math.Abs(ClientSize.Width - initialSize.Width) < 2, "The linked game fixture could not restore the window.");
        Navigate(Page.Web);
        SelectWebView(WebView.Downloads);
        var watching = ShowGameEditor(pendingGame, false, (_, _) => Task.FromResult<List<string>?>(null));
        UpdateLayout();
        var waitingField = DialogHost.GetVisualDescendants().OfType<TextBox>().Single(field => AutomationProperties.GetName(field) == "Executable");
        Require(!waitingField.IsEffectivelyEnabled, "The editor enabled executable setup during an active download.");
        var libraryPath = Path.Combine(Program.DataDirectory, "library.json");
        using (File.Open(libraryPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            state = WebDownloadState.Failed;
            queue.PollBrowserDownloads();
            RefreshLinkedTransferGames();
            Require(pendingGame.SetupTransferOutcome == null && _pendingTransferOutcomes.ContainsKey(pendingGame),
                "An unsaved transfer outcome was committed in memory or lost its retry.");
            Require(waitingField.IsEffectivelyEnabled, "The open editor kept executable setup disabled after the transfer ended.");
        }
        _nextTransferSaveAttempt = 0;
        await WaitFor(() => !_pendingTransferOutcomes.ContainsKey(pendingGame), "The terminal transfer did not retry its failed save.");
        DialogHost.DismissTop();
        await watching;
        Require(_store.Load().Games.Single(game => game.Id == pendingGame.Id).SetupTransferOutcome == "Failed",
            "The failed transfer outcome did not survive reloading the library.");
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row), "Remove");
        Require(DialogHost.HasModal, "Removing a transfer did not show the confirmation.");
        Capture(Path.Combine(captures, "web-transfer-remove.png"));
        DialogHost.DismissTop();
        await WaitFor(() => !_webTransferActions.Contains(pending), "Cancelling removal did not dismiss.");
        Require(queue.Items.Contains(pending) && File.Exists(partial), "Cancelling removal changed the transfer or its partial file.");
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row), "Remove");
        ClickWebDialogAction("Remove and delete files");
        await WaitFor(() => !queue.Items.Contains(pending), "The confirmed removal did not clear the transfer.");
        Require(!File.Exists(partial), "The explicit delete action left the fixture partial file.");
        Require(_store.Load().Games.Single(game => game.Id == pendingGame.Id).SetupTransferOutcome == "Transfer removed" &&
            pendingGame.Path == "", "Removing a linked transfer lost its setup state.");

        var completed = FindWebTableRow(_webDownloads!, Path.GetFileName(downloaded));
        var completedTransfer = queue.Items.Single(transfer => transfer.Snapshot.OutputPath == downloaded);
        var completedGame = await LinkTransferToGame(completed, completedTransfer);
        var reloaded = _store.Load().Games.Single(game => game.Id == completedGame.Id);
        Require(reloaded.SetupTransferOutcome == "Awaiting setup" && reloaded.Path == "" && PlayActionLabel.Text == "Set up executable",
            "The completed download became launchable before explicit executable setup.");
        var editor = ShowGameEditor(completedGame, false, (_, _) => Task.FromResult<List<string>?>(null));
        UpdateLayout();
        var executable = DialogHost.GetVisualDescendants().OfType<TextBox>().Single(field => AutomationProperties.GetName(field) == "Executable");
        var installed = Path.Combine(Program.DataDirectory, "Installed fixture.exe");
        await File.WriteAllTextAsync(installed, "Fixture placeholder");
        executable.Text = installed;
        ClickWebDialogAction("Save changes");
        await editor;
        Require(completedGame.SetupTransferId == null && completedGame.Path == installed && PlayActionLabel.Text == "Play" && PlayGame.IsEnabled,
            "Explicit executable setup did not enable Play.");
        Navigate(Page.Web);
        SelectWebView(WebView.Downloads);
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(completed), "Remove");
        ClickWebDialogAction("Remove");
        await WaitFor(() => !queue.Items.Any(transfer => transfer.Snapshot.OutputPath == downloaded),
            "Removing the completed transfer did not clear its row.");
        Require(File.Exists(downloaded), "Removing the completed transfer without deletion removed its file.");

        const string closingName = "finished-during-remove.txt";
        var closingPath = queue.ReserveBrowserPath(closingName);
        var closingPartial = closingPath + ".crdownload";
        await File.WriteAllTextAsync(closingPartial, "Finished while removing");
        var closingState = WebDownloadState.Active;
        queue.TrackBrowserDownload(closingPath, () => new WebDownloadProgress(23, 23, closingState),
            () => closingState = WebDownloadState.Cancelled, () =>
            {
                File.Move(closingPartial, closingPath);
                closingState = WebDownloadState.Completed;
            });
        var finishing = queue.Items.Single(transfer => transfer.Snapshot.Name == closingName);
        await queue.RemoveAsync(finishing, deleteFiles: false);
        Require(!queue.Items.Contains(finishing) &&
            await File.ReadAllTextAsync(Path.Combine(WebDownloadDirectory, closingName)) == "Finished while removing",
            "A download that finished during Remove was not kept in Downloads.");

        void WriteTransferArtwork(string assetFolder, int width, int height)
        {
            var folder = Path.Combine(_store.ArtworkDirectory, assetFolder);
            Directory.CreateDirectory(folder);
            using var artwork = new SKBitmap(width, height);
            artwork.Erase(new SKColor(225, 58, 36));
            if (assetFolder == "portraits")
            {
                using var canvas = new SKCanvas(artwork);
                using var stripe = new SKPaint { Color = new SKColor(25, 10, 10) };
                for (var y = height / 5; y < height * 2 / 5; y += 6)
                    canvas.DrawRect(0, y, width, 3, stripe);
            }
            using var jpeg = artwork.Encode(SKEncodedImageFormat.Jpeg, 100);
            var name = pendingGame.SteamId.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".jpg";
            using var file = File.Create(Path.Combine(folder, name));
            jpeg.SaveTo(file);
        }

        void VerifyTransferArtwork(Control control, string fileName, int colourEighth = 1, int grayEighth = 3, bool blurEnabled = true)
        {
            var capture = Path.Combine(captures, fileName);
            CaptureControl(control, capture);
            using var image = SKBitmap.Decode(capture);
            var colour = image.GetPixel(image.Width * colourEighth / 8, image.Height / 2);
            var gray = image.GetPixel(image.Width * grayEighth / 8, image.Height / 2);
            Require(colour.Red > colour.Green + 70 && gray.Red == gray.Green && gray.Green == gray.Blue,
                "The linked game did not reveal colour across the downloaded portion of its artwork.");
            if (control is GameCard)
            {
                var sharpContrast = StripeContrast(image.Width * colourEighth / 8);
                var blurredContrast = StripeContrast(image.Width * grayEighth / 8);
                Require(sharpContrast > 100 && (blurEnabled ? blurredContrast < 25 : blurredContrast > 35),
                    $"Portrait detail did not match the blur setting. Sharp {sharpContrast}, grayscale {blurredContrast}.");
            }

            int StripeContrast(int x)
            {
                var start = image.Height / 4;
                var channels = Enumerable.Range(start, image.Height * 8 / 100).Select(y => image.GetPixel(x, y).Red).ToArray();
                return channels.Max() - channels.Min();
            }
        }
    }

    internal async Task VerifyTransfersOnly(string preview)
    {
        await VerifyTransferGuards();
        Navigate(Page.Web);
        SelectWebView(WebView.Downloads);
        var queue = WebTransferQueue;
        var path = queue.ReserveBrowserPath("game-archive.zip");
        await File.WriteAllTextAsync(path, "Fixture");
        queue.TrackBrowserDownload(path, () => new(7, 7, WebDownloadState.Completed), () => { });
        queue.PollBrowserDownloads();
        await VerifyWebTransferActions(queue.Items.Single().Snapshot.OutputPath!, Path.GetDirectoryName(preview)!);

        var state = WebDownloadState.Active;
        path = queue.ReserveBrowserPath("queued-game.zip");
        queue.TrackBrowserDownload(path, () => new(0, 7, state), () => state = WebDownloadState.Cancelled);
        var pending = queue.Items.Single(item => item.Snapshot.Name == "queued-game.zip");
        AddGame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        var source = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => AutomationProperties.GetName(button) == "Game source");
        await ChoosePreference(source, pending.Snapshot.Name);
        ClickWebDialogAction("Add to library");
        await WaitFor(() => _game?.SetupTransferId == pending.Id, "Add game did not accept a current transfer.");
        pending.RequestCancel();
        queue.PollBrowserDownloads();
        RefreshLinkedTransferGames();
        Require(_game?.SetupTransferOutcome == "Cancelled" && _game.Path == "", "Cancelling a transfer lost the linked game.");

        Navigate(Page.Web);
        SelectWebView(WebView.Downloads);
        var archive = queue.ReserveBrowserPath("awaiting-setup.zip");
        await File.WriteAllTextAsync(archive, "Fixture");
        queue.TrackBrowserDownload(archive, () => new(7, 7, WebDownloadState.Completed), () => { });
        queue.PollBrowserDownloads();
        _refreshWebTransferPage?.Invoke();
        var completed = queue.Items.Single(item => item.Snapshot.Name == "awaiting-setup.zip");
        await LinkTransferToGame(FindWebTableRow(_webDownloads!, completed.Snapshot.Name), completed);
        Capture(preview);
        await VerifyLinkedTransfersDuringClose(queue);
    }

    private async Task VerifyLinkedTransfersDuringClose(WebTransfers queue)
    {
        await LinkActiveDownload("shutdown-active.zip", completesOnClose: false);
        await LinkActiveDownload("shutdown-complete.zip", completesOnClose: true);
        await StopWebTransfersForCloseAsync();

        async Task LinkActiveDownload(string name, bool completesOnClose)
        {
            Navigate(Page.Web);
            SelectWebView(WebView.Downloads);
            var path = queue.ReserveBrowserPath(name);
            var partial = path + ".crdownload";
            await File.WriteAllTextAsync(partial, "Fixture");
            var state = WebDownloadState.Active;
            queue.TrackBrowserDownload(path, () => new(7, 14, state), () =>
            {
                if (completesOnClose)
                {
                    File.Move(partial, path);
                    state = WebDownloadState.Completed;
                }
                else state = WebDownloadState.Cancelled;
            });
            var transfer = queue.Items.Single(item => item.Snapshot.Name == name);
            await LinkTransferToGame(FindWebTableRow(_webDownloads!, name), transfer);
        }
    }

    private async Task VerifyTransferGuards()
    {
        var disposable = Directory.CreateDirectory(Path.Combine(Program.DataDirectory, "watched fixture")).FullName;
        var queue = new WebTransfers(disposable, Path.Combine(disposable, "private"));
        var executable = queue.ReserveBrowserPath("partial.exe");
        try
        {
            await File.WriteAllTextAsync(executable, "Incomplete fixture");
            Require(Discovery.Scan(disposable, CancellationToken.None, IsWebDownloadIncomplete).Count == 0,
                "Discovery surfaced a live staged executable.");
            var game = new Game { Title = "Incomplete game", Path = executable };
            var add = ShowGameEditor(game, true, (_, _) => Task.FromResult<List<string>?>(null));
            UpdateLayout();
            ClickWebDialogAction("Add to library");
            Require(DialogHost.HasModal && !_library.Games.Contains(game), "Add game registered a live staged executable.");
            DialogHost.DismissTop();
            await add;
            Launch(game);
            Require(!DialogHost.HasModal && !_playing.Contains(game.Id), "Launch tried to run a live staged executable.");
        }
        finally
        {
            queue.ReleaseBrowserPath(executable);
            await queue.StopAsync();
        }

        var resumed = false;
        var held = new WebTransfer(new("Held", new(0, 1, WebDownloadState.Active)), () => { }, disposable)
        {
            Start = () => Task.CompletedTask,
            Stop = () => Task.CompletedTask,
            HoldTorrent = _ => { resumed = true; return Task.CompletedTask; },
        };
        held.QueueForGameplay();
        var release = new TaskCompletionSource();
        var removal = held.RunCommandAsync(async () => { await release.Task; held.ReleaseCommands(); });
        var automaticResume = held.ApplyGameplayAsync(false);
        release.SetResult();
        await Task.WhenAll(removal, automaticResume);
        Require(!resumed && !held.HeldForGameplay && !held.GameplayActive, "A queued gameplay command restarted a released transfer.");
    }

    internal void VerifyTransferReopen(string preview)
    {
        var interrupted = _library.Games.Single(game => game.Title == "shutdown-active");
        Require(interrupted.Path == "" && GetEntry(interrupted).TransferStatus == "Transfer interrupted",
            $"Quit recorded an unfinished transfer as {GetEntry(interrupted).TransferStatus}.");
        var cancelled = _library.Games.Single(game => game.Title == "queued-game");
        Require(cancelled.SetupTransferOutcome == "Cancelled", "Quit lost the transfer's explicit cancellation.");
        var finishedDuringClose = _library.Games.Single(game => game.Title == "shutdown-complete");
        Require(finishedDuringClose.SetupTransferOutcome == "Awaiting setup" && finishedDuringClose.Path == "" &&
            File.ReadAllText(Path.Combine(WebDownloadDirectory, "shutdown-complete.zip")) == "Fixture",
            "Quit lost the published output or setup status of a transfer that finished during shutdown.");

        var game = _library.Games.Single(game => game.Title == "awaiting-setup");
        SelectGame(game);
        UpdateLayout();
        Require(_webTransfers == null && game.Path == "" && GetEntry(game).TransferStatus == "Awaiting setup" &&
            PlayActionLabel.Text == "Set up executable", "Reopening the profile lost pending setup or exposed Play.");
        Launch(game);
        Require(!_playing.Contains(game.Id) && !DialogHost.HasModal, "The relaunched profile bypassed executable setup.");
        Capture(preview);
    }

    private void ClickWebDialogAction(string action)
    {
        var dialog = DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single();
        dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, action))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private async Task<Game> LinkTransferToGame(Control row, WebTransfer transfer)
    {
        InvokeWebFixtureMenu(await OpenWebFixtureMenu(row), "Add game");
        await WaitFor(() => DialogHost.HasModal, "The transfer action did not open Add game.");
        ClickWebDialogAction("Add to library");
        await WaitFor(() => !DialogHost.HasModal && _game?.SetupTransferId == transfer.Id, "Add game did not select the linked library entry.");
        return _game!;
    }

    private async Task<FrostedContextMenu> OpenWebFixtureMenu(Control target, Point? point = null)
    {
        UpdateLayout();
        Require(target.ContextMenu is FrostedContextMenu, "The web row had no styled context menu.");
        var menu = (FrostedContextMenu)target.ContextMenu!;
        await WaitFor(() => !menu.IsOpen, "The previous web menu did not finish closing.");
        if (point is { } position)
        {
            Require(target.GetVisualAt(position) != null, "The transfer row did not accept a context click in its empty space.");
            Require(PostWebFixtureClick(target, position, rightClick: true), "Could not send a right-click to the Web view.");
        }
        else
        {
            target.RaiseEvent(new ContextRequestedEventArgs());
        }
        await WaitFor(() => menu.IsOpen, "The web row did not open a styled context menu.");
        await WaitFor(() => menu.RevealProgress == 1, "The web row menu did not finish opening.");
        return menu;
    }

    private bool PostWebFixtureClick(Control target, Point position, bool rightClick)
    {
        var handle = TryGetPlatformHandle()!.Handle;
        var screen = target.PointToScreen(position) - this.PointToScreen(default);
        var coordinates = new IntPtr((screen.Y << 16) | (screen.X & 0xffff));
        return PostMessage(handle, 0x0200, IntPtr.Zero, coordinates) &&
            PostMessage(handle, rightClick ? 0x0204u : 0x0201u, new IntPtr(rightClick ? 2 : 1), coordinates) &&
            PostMessage(handle, rightClick ? 0x0205u : 0x0202u, IntPtr.Zero, coordinates);
    }

    private static void InvokeWebFixtureMenu(ContextMenu menu, string action)
    {
        var item = menu.Items.OfType<MenuItem>().Single(candidate => Equals(candidate.Header, action));
        Require(item.IsEnabled, $"The {action} action was disabled.");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
    }

    private static Border FindWebTableRow(Control view, string name) =>
        view.GetVisualDescendants().OfType<Border>().Single(panel => panel.Name == "WebTableRow" &&
            panel.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == name));

    private static Grid VerifyWebTable(Control view, string barName, string headerName, string[] titles, string rowName)
    {
        var panels = view.GetVisualDescendants().OfType<Border>().ToArray();
        var bar = panels.SingleOrDefault(panel => panel.Name == barName);
        Require(bar?.Child is Grid && Math.Abs(bar.Bounds.Width - view.Bounds.Width) < 1 &&
            bar.TranslatePoint(default, view) is { Y: 0 },
            $"The {barName} did not sit flush at the top of its view.");
        var addressBar = (Grid)bar!.Child!;
        var address = addressBar.Children.OfType<TextBox>().Single();
        if (barName == "WebTransfersAddressBar")
        {
            Require(address.TranslatePoint(default, bar) is { X: 0 }, "The Downloads field did not meet the left edge.");
        }
        Require(address.CornerRadius == default && Math.Abs(address.Bounds.Height - addressBar.Bounds.Height) < 1 &&
            addressBar.Children.OfType<Button>().All(button => button.Content is SymbolIcon),
            "The table address bar did not use a flush field and symbolic actions.");

        var header = panels.Single(panel => panel.Name == headerName);
        var headerCells = (Grid)header.Child!;
        Require(headerCells.Children.OfType<TextBlock>().Select(label => label.Text).SequenceEqual(titles),
            $"The {headerName} did not show the expected columns.");
        Require(headerCells.Children.OfType<TextBlock>().All(label => label.TextAlignment == Avalonia.Media.TextAlignment.Left),
            $"The {headerName} labels were not left-aligned.");
        var row = FindWebTableRow(view, rowName);
        var cells = (Grid)row.Child!;
        Require(cells.Children.OfType<TextBlock>().All(label => label.TextAlignment == Avalonia.Media.TextAlignment.Left),
            $"The {rowName} cells were not left-aligned.");
        Require(row.BorderThickness.Bottom == 1 &&
            headerCells.ColumnDefinitions.Zip(cells.ColumnDefinitions)
                .All(pair => Math.Abs(pair.First.ActualWidth - pair.Second.ActualWidth) < 1),
            $"The {rowName} cells did not line up with the column headers and row divider.");
        return cells;
    }

    private void VerifyWebColumnSizing(Control view, string headerName, string rowName, int column, double minimumFit = 0)
    {
        UpdateLayout();
        var header = (Grid)view.GetVisualDescendants().OfType<Border>().Single(border => border.Name == headerName).Child!;
        var handle = header.Children.OfType<Border>().Single(border =>
            border.Name == "WebTableResizeHandle" && Grid.GetColumn(border) == column);
        var initialWidth = header.ColumnDefinitions[column].ActualWidth;
        var start = handle.TranslatePoint(new Point(handle.Bounds.Width / 2, handle.Bounds.Height / 2), this)
            ?? throw new InvalidOperationException("The column handle was outside the table.");
        var end = new Point(start.X + 42, start.Y);
        var pointer = new Pointer(0, PointerType.Mouse, true);
        var pressed = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        handle.RaiseEvent(new PointerPressedEventArgs(handle, pointer, this, start, 0, pressed, KeyModifiers.None, 1));
        handle.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, handle, pointer, this, end, 0, pressed, KeyModifiers.None));
        handle.RaiseEvent(new PointerReleasedEventArgs(handle, pointer, this, end, 0,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        UpdateLayout();
        var draggedWidth = header.ColumnDefinitions[column].ActualWidth;
        Require(Math.Abs(draggedWidth - initialWidth - 42) < 1, $"The {headerName} divider did not resize when dragged.");
        VerifyRowWidths();

        handle.RaiseEvent(new PointerPressedEventArgs(handle, pointer, this, end, 0, pressed, KeyModifiers.None, 2));
        UpdateLayout();
        var fittedWidth = header.ColumnDefinitions[column].ActualWidth;
        Require(fittedWidth > minimumFit && fittedWidth < draggedWidth - 1, $"The {headerName} edge did not autofit on double-click.");
        VerifyRowWidths();

        void VerifyRowWidths()
        {
            var row = (Grid)FindWebTableRow(view, rowName).Child!;
            Require(!row.Children.OfType<Border>().Any(border => border.Name == "WebTableColumnDivider"),
                $"The {rowName} row had a visible column separator.");
            var rowDefinition = row.ColumnDefinitions[column];
            var headerDefinition = header.ColumnDefinitions[column];
            Require(header.ColumnDefinitions.Zip(row.ColumnDefinitions)
                    .All(pair => Math.Abs(pair.First.ActualWidth - pair.Second.ActualWidth) < .01),
                $"The {rowName} row did not stay aligned after resizing column {column}. " +
                $"Header {headerDefinition.ActualWidth:0.###}, row {rowDefinition.ActualWidth:0.###}.");
        }
    }

    private void SendWebRendererHistoryButton(bool forward)
    {
        const uint extraButtonDown = 0x020B, extraButtonUp = 0x020C;
        var host = IntPtr.Zero;
        EnumChildWindows(TryGetPlatformHandle()!.Handle, (window, _) =>
        {
            var name = new StringBuilder(256);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "Chrome_RenderWidgetHostHWND") return true;

            host = window;
            return false;
        }, IntPtr.Zero);
        Require(host != IntPtr.Zero, "The fixture could not find the native WebView2 renderer window.");
        var button = (forward ? 2 : 1) << 16;
        var keyState = forward ? 0x0040 : 0x0020;
        var point = (32 << 16) | 32;
        Require(PostMessage(host, extraButtonDown, new IntPtr(button | keyState), new IntPtr(point)) &&
            PostMessage(host, extraButtonUp, new IntPtr(button), new IntPtr(point)), "Could not send the mouse button to the renderer.");
    }

    private delegate bool ChildWindowCallback(IntPtr window, IntPtr state);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, ChildWindowCallback callback, IntPtr state);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder name, int capacity);

    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    private static void VerifyWebDownloadInterruptions()
    {
        const CoreWebView2DownloadState interrupted = CoreWebView2DownloadState.Interrupted;
        const CoreWebView2DownloadInterruptReason disconnected = CoreWebView2DownloadInterruptReason.NetworkDisconnected;
        const CoreWebView2DownloadInterruptReason userCancelled = CoreWebView2DownloadInterruptReason.UserCanceled;
        Require(BrowserDownloadState(interrupted, disconnected, canResume: true, paused: false, cancelRequested: false) == WebDownloadState.Stopped,
            "A resumable network interruption was treated as a terminal download failure.");
        Require(BrowserDownloadState(interrupted, disconnected, canResume: false, paused: false, cancelRequested: false) == WebDownloadState.Failed,
            "A terminal network interruption was retained as a resumable download.");
        Require(BrowserDownloadState(interrupted, userCancelled, canResume: false, paused: true, cancelRequested: false) == WebDownloadState.Stopped &&
            BrowserDownloadState(interrupted, userCancelled, canResume: true, paused: true, cancelRequested: true) == WebDownloadState.Cancelled,
            "A paused and an explicitly cancelled browser download did not have distinct states.");
    }

    private async Task VerifyWebStartupRecovery(string root, BrowserTab tab)
    {
        Directory.CreateDirectory(WebDataDirectory);
        var runtime = Path.Combine(WebDataDirectory, "Runtime");
        await File.WriteAllTextAsync(runtime, "The fixture temporarily blocks the runtime directory.");
        try
        {
            NavigateWebAddress(tab, new Uri(root + "/redirect"));
            await WaitFor(() => tab.Browser == null && !tab.Starting && tab.Status.Contains("could not start"),
                "A WebView2 initialization failure did not clear the failed control or report the error.");
        }
        finally
        {
            File.Delete(runtime);
        }

        Require(_webReload?.IsEnabled == true, "The failed browser tab did not offer a retry.");
        _webReload!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => tab.Core?.DocumentTitle == "Web fixture one",
            "The native browser did not open the loopback page after retrying initialization.");
    }

    private async Task VerifyWebProcessRecovery(BrowserTab tab)
    {
        var previous = tab.Core!;
        var address = previous.Source;
        // This controller uses the unique profile created for this verification run.
        Require(String.Equals(previous.Environment.UserDataFolder, Path.Combine(WebDataDirectory, "Runtime"), StringComparison.OrdinalIgnoreCase),
            "The WebView2 runtime did not use the isolated fixture profile.");
        using var browser = Process.GetProcessById((int)previous.BrowserProcessId);
        Require(browser.ProcessName == "msedgewebview2", "The fixture browser PID did not identify its WebView2 process.");
        browser.Kill();
        await WaitFor(() => tab.Core == null && tab.Browser == null,
            "The launcher kept the controller after its fixture WebView2 process exited.");
        Require(_activeWebTab == tab && _webReload?.IsEnabled == true && _webAddress?.Text == address,
            "The launcher lost the failed tab's address or retry action.");
        _webReload!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => tab.Core is { } core && core != previous && core.Source == address && core.DocumentTitle == "Web fixture one",
            "Retrying a failed Browser process did not recreate its controller and page.");
    }

    private async Task VerifyWebBrowserOptions(string root, BrowserTab first)
    {
        var preferences = _library.Preferences;
        var browser = first.Core!;
        preferences.HideWebSingleTab = true;
        UpdateWebTabStripVisibility();
        var tabBar = _webTabBar!;
        if (CanAnimate(tabBar)) Require(_viewMotion.ContainsKey(tabBar), "The tab strip hid without sliding.");
        await WaitFor(() => !tabBar.IsVisible, "The tab strip did not hide with one tab.");
        var additional = AddWebTab(focusAddress: false, useHomepage: false)!;
        if (CanAnimate(tabBar)) Require(_viewMotion.ContainsKey(tabBar), "The tab strip showed without sliding.");
        await WaitFor(() => tabBar.IsVisible && tabBar.Bounds.Height > 0 && !_viewMotion.ContainsKey(tabBar),
            "The tab strip did not reappear with two tabs.");
        CloseWebTab(additional);
        await WaitFor(() => !tabBar.IsVisible, "Closing the extra tab did not hide the strip again.");
        preferences.HideWebSingleTab = false;
        UpdateWebTabStripVisibility();
        await WaitFor(() => tabBar.IsVisible && tabBar.Bounds.Height > 0 && !_viewMotion.ContainsKey(tabBar),
            "The tab strip did not show with the preference enabled.");
        Require(!browser.Settings.IsStatusBarEnabled, "The native browser hover overlay was not disabled.");
        Require(WebAddress.ParseInput("two words", "Google", null)?.Query == "?q=two%20words" &&
            WebAddress.ParseInput("two words", "DDG-NOAI", null)?.Host == "noai.duckduckgo.com" &&
            WebAddress.ParseInput("two words", null, null) == null &&
            WebAddress.ParseInput("example.org", "DDG", null)?.Host == "example.org" &&
            !WebAddress.IsSearchTemplate("file:///local/%s"), "The browser did not distinguish search from navigation.");

        try
        {
            preferences.WebHomepage = root + "/two";
            var home = AddWebTab(focusAddress: false)!;
            await WaitFor(() => home.Core?.DocumentTitle == "Web fixture two", "A new tab did not open the default homepage.");
            preferences.WebSearchEngine = "Custom";
            preferences.WebSearchTemplate = root + "/one?q=%s";
            ApplyWebBrowserPreferences();
            _webAddress!.Text = "space & punctuation?";
            SubmitWebAddress();
            await WaitFor(() => home.Core?.Source == root + "/one?q=space%20%26%20punctuation%3F",
                "Custom search did not navigate with an encoded query.");
            CloseWebTab(home);
            first.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            preferences.DisableWebAdBlocker = true;
            ApplyWebBrowserPreferences();
            await WaitFor(() => _webAdBlockEnabled == false, "The running browser did not disable uBO Lite.");
            preferences.DisableWebAdBlocker = false;
            ApplyWebBrowserPreferences();
            await WaitFor(() => _webAdBlockEnabled == true, "The running browser did not restore uBO Lite.");

            var count = _webTabs.Count;
            browser.Navigate(root + "/auto-popup?blocked");
            await WaitFor(() => browser.DocumentTitle == "Popup attempted", "The fixture did not try to open a pop-up.");
            Require(_webTabs.Count == count, "An automatic pop-up opened with pop-up blocking enabled.");
            preferences.DisableWebPopupBlocking = true;
            browser.Navigate(root + "/auto-popup?allowed");
            await WaitFor(() => _webTabs.Count == count + 1 && _activeWebTab?.Core?.DocumentTitle == "Web fixture two",
                "Disabling pop-up blocking did not open the pop-up in a launcher tab.");
            CloseWebTab(_activeWebTab!);
            first.Select.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            browser.Navigate(root + "/one");
            await WaitFor(() => browser.DocumentTitle == "Web fixture one", "The browser did not return from the pop-up fixture.");
        }
        finally
        {
            preferences.WebHomepage = preferences.WebSearchEngine = preferences.WebSearchTemplate = null;
            preferences.DisableWebAdBlocker = preferences.DisableWebPopupBlocking = false;
            ApplyWebBrowserPreferences();
        }
    }

    private async Task VerifyWebLinkHover(CoreWebView2 browser)
    {
        var browserView = _webBrowser!;
        var host = _webNativeHost!;
        var rendererSize = host.Bounds.Size;
        var position = await browser.ExecuteScriptAsync(
            "(() => { const r = document.querySelector('a').getBoundingClientRect(); return [r.x + 8, r.y + 6]; })()");
        var point = JsonSerializer.Deserialize<double[]>(position)!;
        await browser.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", """{"type":"mouseMoved","x":0,"y":0}""");
        await browser.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
            JsonSerializer.Serialize(new { type = "mouseMoved", x = point[0], y = point[1] }));
        var hovered = await browser.ExecuteScriptAsync("document.querySelector('a:hover')?.pathname");
        Require(hovered == "\"/two\"", "The WebView2 renderer did not register the link hover.");
        Require(!browser.Settings.IsStatusBarEnabled, "The native browser hover overlay was not disabled.");
        Require(!browserView.GetVisualDescendants().OfType<Popup>().Any(popup => popup.IsOpen),
            "Hovering a link opened a launcher popup.");
        var viewportBottom = host.TranslatePoint(new Point(0, host.Bounds.Height), browserView);
        Require(host.Bounds.Size == rendererSize && viewportBottom is { Y: var edge } &&
            Math.Abs(edge - browserView.Bounds.Height) < 1, "Hovering a link changed the browser viewport.");
    }

    private static async Task VerifyWebAdBlocking(CoreWebView2 browser)
    {
        const string redirectedAd = "https://pagead2.googlesyndication.com/pagead/js/adsbygoogle.js?launcher-fixture";
        const string blockedAd = "https://ad.doubleclick.net/ddm/clk/launcher-fixture";
        await browser.CallDevToolsProtocolMethodAsync("Network.enable", "{}");
        await SetOffline(true);
        var requests = browser.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent");
        var failures = browser.GetDevToolsProtocolEventReceiver("Network.loadingFailed");
        string? redirectedRequest = null;
        string? blockedRequest = null;
        string? failure = null;
        var redirectedToExtension = false;
        requests.DevToolsProtocolEventReceived += Request;
        failures.DevToolsProtocolEventReceived += Failed;
        try
        {
            await browser.ExecuteScriptAsync("for (const url of " + JsonSerializer.Serialize(new[] { redirectedAd, blockedAd }) +
                ") document.head.appendChild(Object.assign(document.createElement('script'), { src: url }));");
            await WaitFor(() => redirectedToExtension && failure != null, "The browser did not report uBO Lite handling both ad requests.");
            Require(failure == "net::ERR_BLOCKED_BY_CLIENT", "uBO Lite did not block the ad request: " + failure);
        }
        finally
        {
            requests.DevToolsProtocolEventReceived -= Request;
            failures.DevToolsProtocolEventReceived -= Failed;
            await SetOffline(false);
            await browser.CallDevToolsProtocolMethodAsync("Network.disable", "{}");
        }

        Task<string> SetOffline(bool offline) => browser.CallDevToolsProtocolMethodAsync("Network.emulateNetworkConditions",
            JsonSerializer.Serialize(new { offline, latency = 0, downloadThroughput = -1, uploadThroughput = -1 }));

        void Request(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs args)
        {
            using var payload = JsonDocument.Parse(args.ParameterObjectAsJson);
            var value = payload.RootElement;
            var request = value.GetProperty("request").GetProperty("url").GetString();
            var requestId = value.GetProperty("requestId").GetString();
            if (request == redirectedAd) redirectedRequest = requestId;
            else if (request == blockedAd) blockedRequest = requestId;
            else if (redirectedRequest != null && requestId == redirectedRequest &&
                Uri.TryCreate(request, UriKind.Absolute, out var redirected) && redirected.Scheme == "chrome-extension" &&
                redirected.AbsolutePath == "/web_accessible_resources/googlesyndication_adsbygoogle.js")
            {
                redirectedToExtension = true;
            }
        }

        void Failed(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs args)
        {
            using var payload = JsonDocument.Parse(args.ParameterObjectAsJson);
            var value = payload.RootElement;
            if (blockedRequest != null && value.GetProperty("requestId").GetString() == blockedRequest)
            {
                failure = value.GetProperty("errorText").GetString();
            }
        }
    }

    private static async Task ClickMagnetLink(CoreWebView2 browser)
    {
        var result = await browser.ExecuteScriptAsync(
            "(() => { const r = document.getElementById('magnet').getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2]; })()");
        var point = JsonSerializer.Deserialize<double[]>(result)!;
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
        {
            var input = JsonSerializer.Serialize(new { type, x = point[0], y = point[1], button = "left", clickCount = 1 });
            await browser.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", input);
        }
    }

    private static async Task ServeSlowWebFixture(Stream stream, int rangeStart, CancellationToken token)
    {
        rangeStart = Math.Clamp(rangeStart, 0, WebFixtureSlowBytes - 1);
        var status = rangeStart == 0 ? "200 OK" : "206 Partial Content";
        var contentRange = rangeStart == 0 ? "" : $"Content-Range: bytes {rangeStart}-{WebFixtureSlowBytes - 1}/{WebFixtureSlowBytes}\r\n";
        var remaining = WebFixtureSlowBytes - rangeStart;
        var headers = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nAccept-Ranges: bytes\r\nETag: \"lg-fixture\"\r\n" +
            $"Content-Type: application/octet-stream\r\nContent-Disposition: attachment; filename={WebFixtureSlowName}\r\n" +
            $"{contentRange}Content-Length: {remaining}\r\nConnection: close\r\n\r\n");
        var block = new byte[8192];
        Array.Fill(block, (byte)65);
        try
        {
            await stream.WriteAsync(headers, token).ConfigureAwait(false);
            while (remaining > 0)
            {
                var count = Math.Min(remaining, block.Length);
                await stream.WriteAsync(block.AsMemory(0, count), token).ConfigureAwait(false);
                remaining -= count;
                await Task.Delay(45, token).ConfigureAwait(false);
            }
        }
        catch (IOException) when (!token.IsCancellationRequested)
        {
            // Pausing may close the original HTTP response before the range request arrives.
        }
    }

    private static async Task ServeWebFixture(TcpListener listener, CancellationToken token, QbittorrentFixture? qbittorrent = null)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                using var stream = client.GetStream();
                using var request = new StreamReader(stream, leaveOpen: true);
                var line = await request.ReadLineAsync(token).ConfigureAwait(false);
                if (line == null) continue;
                var rangeStart = 0;
                var contentLength = 0;
                var hasQbitCookie = false;
                string? header;
                do
                {
                    header = await request.ReadLineAsync(token).ConfigureAwait(false);
                    const string rangePrefix = "Range: bytes=";
                    if (header?.StartsWith(rangePrefix, StringComparison.OrdinalIgnoreCase) == true)
                        int.TryParse(header[rangePrefix.Length..].Split('-', 2)[0], out rangeStart);
                    if (header?.StartsWith("Content-Length: ", StringComparison.OrdinalIgnoreCase) == true)
                        int.TryParse(header["Content-Length: ".Length..], out contentLength);
                    if (string.Equals(header, "Cookie: QBT_SID_fixture=web-fixture", StringComparison.OrdinalIgnoreCase))
                        hasQbitCookie = true;
                }
                while (!string.IsNullOrEmpty(header));

                var target = line.Split(' ').ElementAtOrDefault(1);
                if (target?.StartsWith("/qbt/api/v2/", StringComparison.Ordinal) == true)
                {
                    await ServeQbittorrentFixture(target, stream, request, contentLength, hasQbitCookie, qbittorrent, token).ConfigureAwait(false);
                    continue;
                }
                if (target == "/slow")
                {
                    await ServeSlowWebFixture(stream, rangeStart, token).ConfigureAwait(false);
                    continue;
                }
                if (target == "/redirect")
                {
                    await stream.WriteAsync("HTTP/1.1 302 Found\r\nLocation: /one\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token)
                        .ConfigureAwait(false);
                    continue;
                }
                var downloadName = target switch { "/file" => "web-fixture.txt", "/notes" => "release-notes.md", _ => null };
                var download = downloadName != null;
                var title = target == "/two" ? "Web fixture two" : "Web fixture one";
                var content = download
                    ? WebFixtureDownloadContent
                    : $"<!doctype html><title>{title}</title><style>body{{background:#151929;color:#f1f2fc;font:16px Segoe UI;padding:32px}} a{{color:#bfb0ff}}</style><h1>{title}</h1><p><a href=/two>Open page two</a></p><p><a href=/file>Download the fixture</a></p><p><a id=magnet href='magnet:?xt=urn:btih:0123456789012345678901234567890123456789'>Open Magnet link</a></p>";
                if (target?.StartsWith("/auto-popup?", StringComparison.Ordinal) == true)
                    content = "<!doctype html><title>Automatic pop-up</title><script>setTimeout(() => { window.open('/two'); document.title = 'Popup attempted'; }, 0);</script>";
                var payload = Encoding.UTF8.GetBytes(content);
                var type = download ? "application/octet-stream" : "text/html; charset=utf-8";
                var disposition = download ? $"Content-Disposition: attachment; filename={downloadName}\r\n" : "";
                var headers = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 200 OK\r\nContent-Type: {type}\r\n{disposition}Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                try
                {
                    await stream.WriteAsync(headers, token).ConfigureAwait(false);
                    await stream.WriteAsync(payload, token).ConfigureAwait(false);
                }
                catch (IOException) when (!token.IsCancellationRequested)
                {
                    // WebView2 may abandon a favicon or a superseded navigation.
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private static async Task ServeQbittorrentFixture(string path, NetworkStream stream, StreamReader request,
        int contentLength, bool authenticated, QbittorrentFixture? qbittorrent, CancellationToken token)
    {
        string response;
        if (path == "/qbt/api/v2/auth/login")
        {
            var login = new char[Math.Clamp(contentLength, 0, 256)];
            var read = await request.ReadBlockAsync(login, token).ConfigureAwait(false);
            response = read == contentLength && new string(login) == "username=fixture&password=fixture+password"
                ? "HTTP/1.1 204 No Content\r\nSet-Cookie: QBT_SID_fixture=web-fixture; Path=/qbt/\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                : "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        }
        else if (!authenticated)
        {
            response = "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        }
        else
        {
            var version = path == "/qbt/api/v2/app/version" ? "v5.3.0" : path == "/qbt/api/v2/app/webapiVersion" ? "2.16.2" :
                qbittorrent == null ? "" : await qbittorrent.Respond(path, request, contentLength, token).ConfigureAwait(false);
            response = $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {version.Length}\r\nConnection: close\r\n\r\n{version}";
        }
        await stream.WriteAsync(Encoding.ASCII.GetBytes(response), token).ConfigureAwait(false);
    }

    private sealed class QbittorrentFixture
    {
        internal const string Hash = "1234567890123456789012345678901234567890";
        private string? _tag;
        private bool _stopped;
        internal volatile bool Complete;
        internal volatile bool Missing;
        internal volatile string SavePath = "";
        internal volatile string? ContentPath;
        internal int Adds { get; private set; }
        internal int Starts { get; private set; }
        internal int Stops { get; private set; }
        internal int Removals { get; private set; }

        internal void Restore(QbittorrentJob job)
        {
            SavePath = job.ServerTarget;
            ContentPath = job.ContentPath;
            Complete = job.PayloadComplete;
            _tag = job.OwnershipTag;
        }

        internal async Task<string> Respond(string path, StreamReader request, int contentLength, CancellationToken token)
        {
            if (path.StartsWith("/qbt/api/v2/torrents/info?hashes=", StringComparison.Ordinal))
            {
                Require(path.EndsWith(Hash, StringComparison.Ordinal), "The launcher polled a torrent outside the fixture.");
                return _tag == null || Missing ? "[]" : JsonSerializer.Serialize(new[]
                {
                    new
                    {
                        hash = Hash, tags = _tag, name = "demo.bin", save_path = SavePath, content_path = ContentPath ?? SavePath + "/demo.bin",
                        progress = Complete ? 1d : .5d, total_size = 2, state = _stopped ? "stoppedDL" : Complete ? "uploading" : "downloading",
                    }
                });
            }

            if (path == "/qbt/api/v2/torrents/categories") return "{\"Loosey Launcher\":{\"savePath\":\"/elsewhere\"}}";
            if (path == "/qbt/api/v2/auth/logout") return "";
            var content = new char[contentLength];
            Require(await request.ReadBlockAsync(content, token).ConfigureAwait(false) == content.Length,
                "The qBittorrent fixture request body was truncated.");
            var body = new string(content);
            if (path == "/qbt/api/v2/torrents/add")
            {
                var parts = body.Split("\r\n");
                var tagIndex = Array.FindIndex(parts, part => part.EndsWith("name=tags", StringComparison.Ordinal));
                var pathIndex = Array.FindIndex(parts, part => part.EndsWith("name=savepath", StringComparison.Ordinal));
                Require(tagIndex >= 0 && pathIndex >= 0 && parts[pathIndex + 2] == "/downloads" &&
                    body.Contains("name=category\r\n\r\nLoosey Launcher", StringComparison.Ordinal) &&
                    body.Contains("name=contentLayout\r\n\r\nOriginal", StringComparison.Ordinal),
                    "The qBittorrent fixture submission did not use the selected folder, original layout and existing category.");
                SavePath = parts[pathIndex + 2];
                _tag = parts[tagIndex + 2];
                Adds++;
                return $"{{\"success_count\":1,\"failure_count\":0,\"pending_count\":0,\"added_torrent_ids\":[\"{Hash}\"]}}";
            }
            Require(body.StartsWith("hashes=" + Hash, StringComparison.Ordinal), "A qBittorrent operation did not constrain its torrent hash.");
            switch (path)
            {
                case "/qbt/api/v2/torrents/start":
                    Starts++;
                    _stopped = false;
                    break;
                case "/qbt/api/v2/torrents/stop":
                    Stops++;
                    _stopped = true;
                    break;
                case "/qbt/api/v2/torrents/delete":
                    Removals++;
                    _tag = null;
                    Require(body.EndsWith("deleteFiles=false", StringComparison.Ordinal), "The fixture received an unexpected deletion.");
                    break;
                default:
                    Require(false, "Unexpected qBittorrent fixture route: " + path);
                    break;
            }
            return "";
        }
    }
}
