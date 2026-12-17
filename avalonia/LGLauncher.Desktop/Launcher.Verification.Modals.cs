using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifyWindowsApps(string preview)
    {
        var folder = Path.GetDirectoryName(preview)!;
        var installed = await Task.Run(() => WindowsDesktop.InstalledApps(CancellationToken.None));
        Require(installed.All(item => WindowsDesktop.IsPackagedAppId(item.Id)) &&
            !WindowsDesktop.IsPackagedAppId(@"C:\Games\Game.exe"), "Windows app discovery returned an invalid target.");
        Console.WriteLine($"Found {installed.Length} packaged Windows apps.");
        const string id = "Example.Racer_123456789abcd!Game";
        Task Edit(Game game, bool adding) => ShowGameEditor(game, adding, (_, _) => Task.FromResult<List<string>?>(null),
            installedApps: _ => [new(id, "Racing Horizon"), new("Example.Space_123456789abcd!App", "Space Flight")]);
        Button? Find(string name) => DialogHost.GetVisualDescendants().OfType<Button>()
            .SingleOrDefault(button => AutomationProperties.GetName(button) == name);
        async Task<Button> AppPicker()
        {
            await WaitFor(() => Find("Windows app") != null, "The Windows app picker did not load.");
            UpdateLayout();
            return Find("Windows app")!;
        }
        (Width, Height) = (730, 510);
        var game = new Game { Title = "", Path = "" };
        var adding = Edit(game, true);
        UpdateLayout();
        await ChoosePreference(Find("Game source")!, "Microsoft Store app");
        var picker = await AppPicker();
        await ChoosePreference(picker, "Racing Horizon");
        Capture(preview);
        ActiveModDialog!.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await adding;
        var saved = _store.Load().Games.Single(item => item.Id == game.Id);
        Require(saved.WindowsAppId == id && saved.Title == "Racing Horizon" && saved.Path == "" &&
            PlayGame.IsEnabled && !GameModsButton.IsVisible && !CanRequestGameArchive(game),
            "The packaged target did not persist or exposed file operations.");
        (Width, Height) = (1230, 805);
        var editing = Edit(game, false);
        picker = await AppPicker();
        Require(AutomationProperties.GetHelpText(picker) == "Current value Racing Horizon", "Edit lost the app identity.");
        await ChoosePreference(picker, "Space Flight");
        Capture(Path.Combine(folder, "windows-app-edit.png"));
        ActiveModDialog!.Close();
        await editing;
        Require(game.WindowsAppId == id, "Cancelling changed the saved app.");
    }

    internal async Task VerifyNotificationHistory(string preview)
    {
        var originalSize = (Width, Height);
        var originalPage = _page;
        var captures = Path.GetDirectoryName(preview)!;
        var existingRows = _notifications.Items.Count(item => item.IsVisibleTo(SocialNotificationRecipient));
        var verifyWindows = OperatingSystem.IsWindows() &&
            Environment.GetEnvironmentVariable("LG_LAUNCHER_VERIFY_WINDOWS_NOTIFICATIONS") == "1";
        using var windows = verifyWindows ? new WindowsNotifications(this) : null;

        if (existingRows == 0)
        {
            PressBell();
            Require(IsFooterFlyoutOpen(OpenNotifications) && _page == originalPage,
                "Opening notification history changed the current page.");
            Require(History().Children.Single() is TextBlock { Text: "No notifications yet." },
                "An empty notification history did not show its empty state.");
            PressBell();
            Require(!IsFooterFlyoutOpen(OpenNotifications), "The bell did not toggle the empty flyout closed.");
        }

        var fixture = new[]
        {
            new LauncherNotification(LauncherNotificationKind.Transfer, "notification-transfer", "Download complete", "Test archive"),
            new LauncherNotification(LauncherNotificationKind.Discovery, "notification-discovery", "New game to review", "Star Voyage"),
            new LauncherNotification(LauncherNotificationKind.Update, "notification-update", "Launcher update available", "v0.1.20"),
            new LauncherNotification(LauncherNotificationKind.Rss, "notification-rss", "A new update for Star Voyage", "Mentions Star Voyage")
        };
        Require(RecordNotifications(fixture) && RecordNotifications(fixture) && NotificationCount.Text == "4",
            "The notification bell did not show the number of distinct unread events.");
        PressBell();
        Require(_page == originalPage && IsFooterFlyoutOpen(OpenNotifications),
            "Opening notification history changed the current page.");
        Require(History().Children.OfType<Button>().Count() == existingRows + fixture.Length + 1,
            "The notification bell did not show the existing history, all four new events, and the read action.");

        await WaitFor(() => Row("notification-update").IsEffectivelyVisible,
            "The update row was not ready for keyboard focus.");
        Require(Row("notification-update").Focus(), "The update notification could not receive keyboard focus.");
        var newEntry = new LauncherNotification(LauncherNotificationKind.Rss, "notification-live", "A new Steam Community article",
            "The extended article title and detail wrap inside the launcher notification history when they reach the edge of the card.");
        var priorMotion = _motion;
        _motion = true;
        Require(RecordNotifications([newEntry]) && NotificationCount.Text == "5" &&
            IsFooterFlyoutOpen(OpenNotifications) && History().Children.OfType<Button>().Any(row =>
                AutomationProperties.GetAutomationId(row) == "NotificationHistory.notification-live"),
            "New events did not refresh the open notification flyout and bell.");
        await WaitFor(() => Row("notification-update").IsFocused,
            "The focused notification lost keyboard focus when a new event arrived.");
        var incoming = Row("notification-live");
        await WaitFor(() => incoming.Opacity is > 0 and < 1 && incoming.Bounds.Height > 0,
            "The new notification did not slide into history.");
        CaptureControl(StatusFlyout, Path.Combine(captures, "notification-row-in.png"));
        await WaitFor(() => incoming.Opacity == 1, "The new notification did not settle.");
        _motion = priorMotion;

        try
        {
            foreach (var width in new[] { 730, 1230, 1600 })
            {
                Width = width;
                Height = width == 730 ? 510 : 740;
                await Task.Delay(85);
                if (!IsFooterFlyoutOpen(OpenNotifications))
                    OpenFooterFlyout(OpenNotifications, NotificationFlyoutTitle, BuildNotificationHistory);
                await WaitFor(() => IsFooterFlyoutOpen(OpenNotifications) && StatusFlyout.Bounds.Width > 0,
                    "Notification history did not reopen after the window resized.");
                UpdateLayout();
                Require(History().Bounds.Width > 0 && History().Children.OfType<Button>()
                    .All(row => row.Bounds.Width <= History().Bounds.Width + 1),
                    "A notification row overflowed its flyout.");
                var captureWidth = Math.Round(Bounds.Width);
                Capture(Path.Combine(captures, $"notifications-{captureWidth}.png"));
                CaptureControl(StatusFlyout, Path.Combine(captures, $"notifications-panel-{captureWidth}.png"));
                if (width == 730)
                {
                    var scroll = FooterFlyoutScroll()
                        ?? throw new InvalidOperationException("The notification history did not provide a scrollable viewport.");
                    await VerifyFooterWheel(scroll, History().Children.OfType<Button>().First());
                    scroll.Offset = new Vector(0, scroll.Extent.Height - scroll.Viewport.Height);
                    Require(scroll.Offset.Y > 0, "The narrow notification history did not scroll to the last row.");
                    Capture(Path.Combine(captures, $"notifications-scrolled-{captureWidth}.png"));
                    scroll.Offset = default;
                }
            }
        }
        finally
        {
            (Width, Height) = originalSize;
        }

        PressBell();
        if (windows != null) await windows.VerifyShellDelivery(OpenNotificationHistoryFromWindows);
        else OpenNotificationHistoryFromWindows();
        Require(_page == originalPage && IsFooterFlyoutOpen(OpenNotifications),
            "Activating a notification summary did not open the flyout over the current page.");

        if (windows == null)
        {
            var blocker = new ModalDialog("Notification fixture", 360);
            var pending = ShowModal(blocker);
            OpenNotificationHistoryFromWindows();
            Require(DialogHost.HasModal && !IsFooterFlyoutOpen(OpenNotifications),
                "A notification summary stole focus from the active dialog.");
            blocker.Close();
            await pending;
            await WaitFor(() => IsFooterFlyoutOpen(OpenNotifications), "The deferred notification history did not open.");
        }

        if (windows != null)
            await windows.VerifyShellDelivery(() => OpenNotification(fixture[2], restore: true));
        else Row("notification-update").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(_page == Page.About && NotificationCount.Text == "4" && !IsFooterFlyoutOpen(OpenNotifications),
            "Reading an update notification did not close the flyout, mark the item read, and open About.");

        PressBell();
        History().Children.OfType<Button>().Single(button => Equals(button.Content, "Mark all as read"))
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(_page == Page.About && IsFooterFlyoutOpen(OpenNotifications) && !NotificationCount.IsVisible &&
            _notifications.Items.All(item => item.Read) && !History().Children.OfType<Button>()
                .Single(button => Equals(button.Content, "Mark all as read")).IsEnabled,
            "Marking notification history as read did not refresh the open flyout and clear the unread count.");
        if (Program.VerificationMode == "--verify-notifications")
        {
            await WaitFor(() => StatusFlyout.TranslatePoint(default, this) is { X: > 0, Y: > 0 },
                "The refreshed notification flyout did not return to its footer position.");
            Capture(preview);
        }
        CloseFooterFlyout();

        void PressBell() => OpenNotifications.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        Button Row(string key) => History().Children.OfType<Button>()
            .Single(row => AutomationProperties.GetAutomationId(row) == $"NotificationHistory.{key}");

        StackPanel History() => StatusFlyout.Content as StackPanel ??
            throw new InvalidOperationException("The notification history content is missing.");
    }

    private async Task VerifyFooterWheel(ScrollViewer scroll, Control source)
    {
        if (SmoothScroll.GetSystemWheelUnits(horizontal: false) == 0) return;
        var previousMotion = Classes.Contains("lg-motion");
        using var pointer = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
        try
        {
            Classes.Set("lg-motion", true);
            scroll.Offset = default;
            Wheel();
            Require(scroll.Offset.Y == 0, "The notification wheel jumped immediately with motion enabled.");
            await WaitFor(() => scroll.Offset.Y > 0, "The notification wheel did not move the fly-out.");

            SmoothScroll.Cancel(scroll);
            Classes.Set("lg-motion", false);
            scroll.Offset = default;
            Wheel();
            Require(scroll.Offset.Y > 0, "The notification wheel did not scroll immediately with Reduce Motion.");
        }
        finally
        {
            SmoothScroll.Cancel(scroll);
            Classes.Set("lg-motion", previousMotion);
        }

        void Wheel() => source.RaiseEvent(new PointerWheelEventArgs(
            source, pointer, TopLevel.GetTopLevel(source) ?? this, default, 0, new PointerPointProperties(),
            KeyModifiers.None, new Vector(0, -1)));
    }

    private async Task VerifyLauncherModals(Game game, string preview)
    {
        await VerifyAutomaticUpdatePrompt(preview);
        SelectGame(game);
        GameOptions.Focus();
        var steamResult = new TaskCompletionSource<List<string>?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var steamMatches = new TaskCompletionSource<List<SteamMatch>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var searchedTitle = "";
        var requestedSteamId = 0;
        var originalGenres = game.Genres?.ToArray() ?? [];
        var editing = ShowGameEditor(game, false, (id, _) =>
        {
            requestedSteamId = id;
            return steamResult.Task;
        }, (query, _) =>
        {
            searchedTitle = query;
            return steamMatches.Task;
        });
        UpdateLayout();
        Require(DialogHost.HasModal && !MainShell.IsEffectivelyEnabled, "The game editor did not block the launcher behind it.");
        var fields = DialogHost.GetVisualDescendants().OfType<TextBox>().ToArray();
        Require(fields.Length == 8 && fields.All(field => field.VerticalContentAlignment == VerticalAlignment.Center),
            "Expected eight vertically centered Edit game text fields. Found " +
            String.Join(", ", fields.Select(field => $"{AutomationProperties.GetName(field)} ({field.VerticalContentAlignment})")) + ".");
        var title = fields.Single(field => AutomationProperties.GetName(field) == "Game title");
        var app = fields.Single(field => AutomationProperties.GetName(field) == "Steam App ID");
        var genres = fields.Single(field => AutomationProperties.GetName(field) == "Genres");
        Require(DialogHost.GetVisualDescendants().OfType<Button>().Any(button =>
            AutomationProperties.GetName(button) == "Game accent colour"), "Edit game did not offer an accent colour override.");
        Require(fields.Any(field => AutomationProperties.GetName(field) == "Tags") &&
            DialogHost.GetVisualDescendants().OfType<Button>().Any(button => Equals(button.Content, "Use Steam tags")),
            "The game editor did not offer manual and Steam tags.");
        await WaitFor(() => title.IsFocused, "Opening Edit game did not focus the title.");
        app.Focus();
        app.Text = "Elden Rign";
        await WaitFor(() => searchedTitle == "Elden Rign", "Typing a title in the Steam App ID field did not request suggestions.");
        steamMatches.SetResult([new SteamMatch(1245620, "ELDEN RING", null)]);
        var results = DialogHost.GetVisualDescendants().OfType<ListBox>().Single(list =>
            AutomationProperties.GetName(list) == "Steam search results");
        await WaitFor(() => results.IsVisible, "The App ID field did not display its Steam suggestions.");
        var searchSize = (Width, Height);
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(65);
            results.BringIntoView();
            UpdateLayout();
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"steam-app-search-{size.Item1}.png"));
        }
        (Width, Height) = searchSize;
        var originalId = game.SteamId;
        results.SelectedIndex = 0;
        Require(app.Text == "1245620" && game.SteamId == originalId,
            "Selecting a Steam suggestion did not fill the App ID without changing the saved game.");
        var useSteam = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Use Steam genres"));
        app.Text = "invalid";
        useSteam.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(requestedSteamId == 0 && genres.Text == String.Join(", ", originalGenres), "An invalid Steam ID changed the genres or triggered a lookup.");
        app.Text = "4200";
        useSteam.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(requestedSteamId == 4200 && genres.Text == String.Join(", ", originalGenres), "The genre action did not use the current App ID or cleared the field while loading.");
        steamResult.SetResult(["Action", "Adventure", "Racing", "Simulation"]);
        await WaitFor(() => genres.Text == "Action, Adventure, Racing, Simulation", "The complete Steam genres were not populated before saving.");
        Require((game.Genres ?? []).SequenceEqual(originalGenres), "A Steam lookup changed the saved game before confirmation.");
        Capture(Path.Combine(Path.GetDirectoryName(preview)!, "edit-game-modal.png"));
        var restoreSize = (Width, Height);
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(65);
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"edit-game-playtime-{size.Item1}.png"));
        }
        (Width, Height) = restoreSize;
        await VerifyGameEditorFilePicker(game, preview);

        var manage = DialogHost.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, "Manage metadata"));
        manage.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        var metadata = DialogHost.GetVisualDescendants().OfType<ModalDialog>()
            .Single(dialog => AutomationProperties.GetName(dialog) == "Manage metadata");
        var labels = metadata.GetVisualDescendants().OfType<TextBlock>().ToArray();
        var heading = labels.Single(text => text.Text == "Manage metadata");
        var gameTitle = labels.Single(text => text.Text == game.Title);
        var uploads = metadata.GetVisualDescendants().OfType<MediaFileField>().ToArray();
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(85);
            var headingPosition = heading.TranslatePoint(default, metadata)!.Value;
            var gameTitlePosition = gameTitle.TranslatePoint(default, metadata)!.Value;
            Require(gameTitlePosition.X >= headingPosition.X + heading.Bounds.Width &&
                Math.Abs(metadata.Bounds.Width - gameTitlePosition.X - gameTitle.Bounds.Width - headingPosition.X) < 1 &&
                VerticallyCentred(heading, gameTitle, metadata), "The game title was not aligned at the right of the metadata heading.");
            foreach (var field in uploads.Where(field => field.FileLabel != "Theme music"))
            {
                var fieldLabels = field.GetVisualDescendants().OfType<TextBlock>().ToArray();
                var fieldHeading = fieldLabels.Single(text => text.Text == field.FileLabel);
                var recommendation = fieldLabels.Single(text => text.Text?.Contains("recommended", StringComparison.Ordinal) == true);
                Require(VerticallyCentred(fieldHeading, recommendation, field),
                    $"The recommendation for {field.FileLabel} was not centred beside its heading.");
            }
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"manage-metadata-{size.Item1}.png"));
            if (size.Item1 == 730)
            {
                var mediaScroll = metadata.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(control => ReferenceEquals(control.Content, metadata.Body));
                Require(mediaScroll.Extent.Height > mediaScroll.Viewport.Height && mediaScroll.Extent.Width <= mediaScroll.Viewport.Width + 1,
                    "The narrow metadata body did not scroll vertically within the modal.");
                mediaScroll.Offset = new Vector(0, mediaScroll.Extent.Height - mediaScroll.Viewport.Height);
                await Task.Delay(85);
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, "manage-metadata-730-scrolled.png"));
                mediaScroll.Offset = default;
            }
        }
        Require(uploads.Select(field => field.FileLabel)
            .SequenceEqual(["Backdrop artwork", "Portrait artwork", "Game logo", "Game icon", "Theme music"]),
            "Manage metadata did not show upload controls for all supported media.");
        var advice = uploads.Take(4).Select(field => field.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text?.Contains("recommended", StringComparison.Ordinal) == true).Text).ToArray();
        Require(advice[0]!.Contains("16:9", StringComparison.Ordinal) && advice[1]!.Contains("2:3", StringComparison.Ordinal) &&
            advice[2]!.Contains("transparent PNG", StringComparison.Ordinal) && advice[3]!.Contains("256 × 256", StringComparison.Ordinal),
            "The image fields did not explain their recommended sizes or format.");
        var logoPosition = metadata.GetVisualDescendants().OfType<NumericUpDown>().SingleOrDefault();
        Require(logoPosition is { Value: 50 }, "Manage metadata did not default the Recently played logo position to centre.");
        var iconField = uploads.Single(field => field.FileLabel == "Game icon");
        Require(logoPosition!.TranslatePoint(default, iconField) is { Y: > 0 },
            "The logo position control interrupted the image fields.");
        logoPosition!.Value = 25;
        metadata.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitFor(() => !metadata.IsAttachedToVisualTree(), "Saving the logo position did not close Manage metadata.");
        var reopenMetadata = ShowGameMetadata(game);
        UpdateLayout();
        Require(DialogHost.GetVisualDescendants().OfType<NumericUpDown>().Single().Value == 25 &&
            _store.Load().Games.Single(entry => entry.Id == game.Id).EffectiveRecentLogoPosition == 25,
            "Manage metadata did not reopen with the saved per-game logo position.");
        DialogHost.DismissTop();
        await reopenMetadata;
        Require(DialogHost.HasModal && title.Text == game.Title && app.Text == "4200", "Managing metadata discarded pending game edits.");
        (Width, Height) = restoreSize;
        UpdateLayout();

        genres.Focus();
        var confirming = Confirm("Test nested confirmation", "The editor should stay open after this closes.");
        UpdateLayout();
        var dismiss = DialogHost.GetVisualDescendants().OfType<Button>().Single(button => button.IsEffectivelyEnabled && Equals(button.Content, "Cancel"));
        await WaitFor(() => dismiss.IsFocused, "The nested confirmation did not focus Cancel.");
        dismiss.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
        Require(!await confirming && DialogHost.HasModal && genres.IsFocused, "Dismissing a nested confirmation did not restore the game editor's focus.");
        genres.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
        await editing;
        Require(!DialogHost.HasModal && MainShell.IsEffectivelyEnabled && GameOptions.IsFocused && (game.Genres ?? []).SequenceEqual(originalGenres),
            "Cancelling Edit game did not discard the fetched values and return focus to the launcher.");
        var savedSeconds = game.PlaySeconds;
        var savedLaunch = game.LastPlayedUtc;
        var unchanged = ShowGameEditor(game, false, (_, _) => Task.FromResult<List<string>?>(null));
        UpdateLayout();
        var chooseAccent = DialogHost.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Game accent colour");
        chooseAccent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UpdateLayout();
        var accentPicker = DialogHost.GetVisualDescendants().OfType<ModalDialog>()
            .Single(dialog => AutomationProperties.GetName(dialog) == "Game accent colour");
        var accentField = accentPicker.GetVisualDescendants().OfType<TextBox>().Single();
        accentField.Text = "#CE783D";
        foreach (var size in new[] { (730, 510), (1230, 805), (1600, 900) })
        {
            (Width, Height) = size;
            await Task.Delay(65);
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"edit-game-accent-{size.Item1}.png"));
        }
        (Width, Height) = restoreSize;
        accentPicker.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(game.CustomAccentColour == null, "Applying a colour in the picker changed the game before Save changes.");
        DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single().DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await unchanged;
        var saved = _store.Load().Games.Single(entry => entry.Id == game.Id);
        Require(saved.PlaySeconds == savedSeconds && saved.LastPlayedUtc == savedLaunch && saved.CustomAccentColour == "#CE783D",
            "The editor did not preserve untouched playtime and save the game accent override.");
        var resettingAccent = ShowGameEditor(game, false, (_, _) => Task.FromResult<List<string>?>(null));
        UpdateLayout();
        DialogHost.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Reset game accent colour")
            .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single().DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await resettingAccent;
        Require(_store.Load().Games.Single(entry => entry.Id == game.Id).CustomAccentColour == null,
            "Resetting the game accent override did not return the game to its automatic accent.");
        await VerifyGameEditorSaveFailure(game, preview);

        static bool VerticallyCentred(Control first, Control second, Control relativeTo)
        {
            var firstCentre = first.TranslatePoint(new Point(0, first.Bounds.Height / 2), relativeTo);
            var secondCentre = second.TranslatePoint(new Point(0, second.Bounds.Height / 2), relativeTo);
            return firstCentre is { } firstPoint && secondCentre is { } secondPoint && Math.Abs(firstPoint.Y - secondPoint.Y) < 1;
        }
    }

    private async Task VerifyGameEditorFilePicker(Game game, string preview)
    {
        var editor = DialogHost.Children.OfType<ModalDialog>().Single();
        var executable = editor.GetVisualDescendants().OfType<TextBox>()
            .Single(field => AutomationProperties.GetName(field) == "Executable");
        var browse = editor.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Browse"));
        var originalPath = executable.Text;
        var candidate = Path.Combine(Program.DataDirectory, "New Discovery.exe");
        if (OperatingSystem.IsWindows())
        {
            var unavailableDownloads = @"\\127.0.0.1\LGLauncher-unavailable-fixture-share";
            var localListing = await Task.Run(() => ListWebFiles(Program.DataDirectory, Program.DataDirectory,
                unavailableDownloads, null, CancellationToken.None, requireFolder: true));
            Require(localListing.Readable && localListing.Entries.Any(entry => entry.FullPath == candidate),
                "An unavailable Downloads location prevented the file picker from listing an unrelated local folder.");
        }

        browse.Focus();
        await OpenPicker();
        DialogHost.DismissTop();
        Require(editor.IsEffectivelyEnabled && browse.IsFocused && executable.Text == originalPath,
            "Cancelling the executable picker did not restore the editor and preserve its draft.");

        var restoreSize = (Width, Height);
        var sizes = new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) };
        var scripts = new[] { ".cmd", ".ps1", ".bat" }.Select(extension =>
            Path.Combine(Program.DataDirectory, "Launch fixture" + extension)).ToArray();
        try
        {
            foreach (var script in scripts) File.WriteAllText(script, "");
            foreach (var size in sizes)
            {
                (Width, Height) = size;
                await Task.Delay(85);
                var picker = await OpenPicker();
                var address = picker.GetVisualDescendants().OfType<TextBox>().Single(field => field.Name == "WebFilesPath");
                var entries = picker.GetVisualDescendants().OfType<ListBox>().Single(list => list.Name == "WebFilesEntries");
                await WaitFor(() => new[] { candidate }.Concat(scripts).All(path =>
                    entries.Items.OfType<WebFileEntry>().Any(entry => entry.FullPath == path)),
                    "Browse did not list executables and launch scripts from the current executable's folder.");
                Require(address.Text == Program.DataDirectory &&
                    entries.Items.OfType<WebFileEntry>().Where(entry => !entry.IsFolder)
                        .All(entry => GameSessions.IsLaunchFile(entry.FullPath)),
                    "The executable picker did not use the editor's start folder and file filter.");
                entries.SelectedItem = entries.Items.OfType<WebFileEntry>().Single(entry => entry.FullPath == scripts[^1]);
                var choose = picker.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Use this file"));
                await WaitFor(() => choose.IsEnabled, "Selecting an executable did not enable confirmation.");
                UpdateLayout();
                var addressBar = picker.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "WebFilesAddressBar");
                var newDirectory = addressBar.GetVisualDescendants().OfType<Button>()
                    .Single(button => button.Name == "WebFilesCreateDirectory");
                Require(addressBar.TranslatePoint(default, picker) is { Y: >= 0 and <= 1 } &&
                    !picker.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.Text == "Choose a game executable" && label.IsEffectivelyVisible),
                    "The file picker reserved space for a title above its address bar.");
                Require(FitsPicker(address, picker) && FitsPicker(choose, picker) &&
                    FitsPicker(newDirectory, picker) && newDirectory.IsEnabled,
                    $"The executable picker's address, New Directory, or confirmation was unavailable at {size.Width} DIPs.");
                Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"edit-game-file-picker-{size.Width}.png"));

                if (size != sizes[^1])
                {
                    DialogHost.DismissTop();
                    continue;
                }

                newDirectory.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var prompt = DialogHost.Children.OfType<ModalDialog>().Single(dialog => dialog != picker && dialog != editor);
                const string directoryName = "Picker test folder";
                prompt.Body.GetVisualDescendants().OfType<TextBox>().Single().Text = directoryName;
                prompt.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Create"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var created = Path.Combine(Program.DataDirectory, directoryName);
                await WaitFor(() => Directory.Exists(created) && entries.Items.OfType<WebFileEntry>()
                        .Any(entry => entry.FullPath == created && entry.IsFolder),
                    "The executable picker toolbar did not create and display the folder.");
                entries.SelectedItem = entries.Items.OfType<WebFileEntry>().Single(entry => entry.FullPath == scripts[^1]);
                await WaitFor(() => choose.IsEnabled, "The executable picker could not select a file after creating a directory.");
                choose.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitFor(() => executable.Text == scripts[^1], "The selected launch script did not populate the draft.");
                Require(editor.IsEffectivelyEnabled && game.Path == originalPath,
                    "Selecting an executable closed the editor or changed the saved game before confirmation.");
            }
        }
        finally
        {
            foreach (var script in scripts) File.Delete(script);
            (Width, Height) = restoreSize;
            executable.Text = originalPath;
            UpdateLayout();
        }

        static bool FitsPicker(Control control, ModalDialog picker) =>
            control.TranslatePoint(default, picker) is { } point && point.X >= -1 && point.Y >= -1 &&
            point.X + control.Bounds.Width <= picker.Bounds.Width + 1 && point.Y + control.Bounds.Height <= picker.Bounds.Height + 1;

        async Task<ModalDialog> OpenPicker()
        {
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitFor(() => DialogHost.Children.OfType<ModalDialog>().Any(dialog =>
                AutomationProperties.GetName(dialog) == "Choose a game executable"), "Browse did not open an internal executable picker.");
            Require(!editor.IsEffectivelyEnabled, "The executable picker did not block the editor behind it.");
            UpdateLayout();
            return DialogHost.Children.OfType<ModalDialog>().Single(dialog =>
                AutomationProperties.GetName(dialog) == "Choose a game executable");
        }
    }

    private async Task VerifyGameEditorSaveFailure(Game game, string preview)
    {
        const int steamId = 4200;
        await WaitFor(() => _scan == null, "The folder scan did not finish before the save failure checks.");
        var libraryPath = Path.Combine(Program.DataDirectory, "library.json");
        var discovery = _discoveries.Single(item => Path.GetFileName(item.Path) == "New Discovery.exe");
        var saved = File.ReadAllText(libraryPath);
        var originalGames = _library.Games.ToArray();
        var originalDiscoveries = _discoveries.ToArray();
        var originalIgnored = _library.IgnoredPaths.ToArray();
        var originalDetails = (game.Title, game.Path, game.Arguments, game.SteamId, game.Genres, game.ManualGenres,
            game.GenreSteamId, game.SteamGenresComplete, game.SteamTags, game.TagSteamId, game.PlaySeconds);
        var originalLastPlayed = game.LastPlayedUtc;
        var originalReturns = _library.GameReturns;
        var originalSaveFailed = _saveFailed;
        var originalGenreAttempt = _attemptedGenres.Contains(steamId);
        var originalTagAttempt = _attemptedTags.Contains(steamId);
        var originalSize = (Width, Height);
        var originalWatcher = _watcher;
        var added = new Game { Title = discovery.Title, Path = discovery.Path };
        var retrySaved = false;

        try
        {
            // Keep the fixture's overlapping ignored and discovered path stable while the dialog is open.
            _watcher = null;
            _library.IgnoredPaths.Add(discovery.Path);
            _attemptedGenres.Add(steamId);
            _attemptedTags.Add(steamId);
            foreach (var adding in new[] { true, false })
            {
                _saveFailed = !adding;
                var editing = ShowGameEditor(adding ? added : game, adding, (_, _) => Task.FromResult<List<string>?>(null));
                UpdateLayout();
                var dialog = DialogHost.GetVisualDescendants().OfType<ModalDialog>().Single();
                var title = Field("Game title");
                var path = Field("Executable");
                var arguments = Field("Launch arguments");
                var app = Field("Steam App ID");
                var genres = Field("Genres");
                title.Text = "Save failure fixture";
                path.Text = discovery.Path;
                arguments.Text = "--fixture";
                app.Text = steamId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                genres.Text = "";
                TextBox? hours = null;
                TextBox? minutes = null;
                if (!adding)
                {
                    hours = Field("Total playtime hours");
                    minutes = Field("Total playtime minutes");
                    Require(hours.Text == "1" && minutes.Text == "9", "The editor did not show the saved total in hours and minutes.");
                    hours.Text = "2";
                    minutes.Text = "60";
                    dialog.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(DialogHost.HasModal && game.PlaySeconds == originalDetails.PlaySeconds &&
                        dialog.Body.Children.OfType<TextBlock>().Any(label => label.IsVisible && label.Text?.Contains("0–59", StringComparison.Ordinal) == true),
                        "An invalid playtime did not leave the editor open with validation feedback.");
                    minutes.Text = "15";
                }

                using (File.Open(libraryPath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var sizes = adding ? new[] { originalSize } : new[] { (730d, 510d), (1230d, 805d), (1600d, 900d) };
                    foreach (var size in sizes)
                    {
                        (Width, Height) = size;
                        await Task.Delay(65);
                        dialog.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Require(DialogHost.HasModal && !editing.IsCompleted,
                            "The game editor closed after a failed save.");
                        Require(title.Text == "Save failure fixture" && path.Text == discovery.Path && arguments.Text == "--fixture" &&
                            app.Text == "4200" && genres.Text == "" && (adding || hours?.Text == "2" && minutes?.Text == "15"),
                            "The editor discarded the unsaved draft.");
                        Require(originalDetails == (game.Title, game.Path, game.Arguments, game.SteamId, game.Genres, game.ManualGenres,
                                game.GenreSteamId, game.SteamGenresComplete, game.SteamTags, game.TagSteamId, game.PlaySeconds) &&
                            game.LastPlayedUtc == originalLastPlayed && _library.GameReturns == originalReturns &&
                            _library.Games.SequenceEqual(originalGames) && File.ReadAllText(libraryPath) == saved,
                            "A failed game save changed the library.");
                        Require(_discoveries.SequenceEqual(originalDiscoveries) && _library.IgnoredPaths.SequenceEqual(originalIgnored.Append(discovery.Path)),
                            "A failed game save changed discoveries or ignored paths.");
                        Require(_saveFailed == !adding && _attemptedGenres.Contains(steamId) && _attemptedTags.Contains(steamId),
                            "A failed game save changed the previous save failure or metadata retry state.");
                        await WaitFor(() => dialog.Body.Children.OfType<TextBlock>().Any(label => label.Text?.Contains("try again", StringComparison.Ordinal) == true),
                            "The editor did not explain how to retry a failed save.");
                        if (!adding)
                        {
                            await Task.Delay(65);
                            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"edit-game-save-failure-{size.Item1}.png"));
                        }
                    }
                }

                if (adding) dialog.Close();
                else dialog.DefaultButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!DialogHost.HasModal, "The game editor did not close after a successful retry or cancellation.");
                await editing;
                if (adding) continue;
                retrySaved = true;
                var persisted = _store.Load().Games.Single(entry => entry.Id == game.Id);
                Require(persisted.Title == "Save failure fixture" && persisted.Path == discovery.Path && persisted.Arguments == "--fixture" &&
                    persisted.SteamId == steamId && persisted.PlaySeconds == 8100 && persisted.LastPlayedUtc == originalLastPlayed &&
                    _library.GameReturns == originalReturns && !_discoveries.Contains(discovery) && !_library.IgnoredPaths.Contains(discovery.Path) &&
                    !_attemptedGenres.Contains(steamId) && !_attemptedTags.Contains(steamId) && !_saveFailed,
                    "Retrying a game save did not persist the draft and clear the matching discovery.");

                TextBox Field(string name) => dialog.GetVisualDescendants().OfType<TextBox>()
                    .Single(field => AutomationProperties.GetName(field) == name);
            }
        }
        finally
        {
            (Width, Height) = originalSize;
            _library.Games.Remove(added);
            (game.Title, game.Path, game.Arguments, game.SteamId, game.Genres, game.ManualGenres, game.GenreSteamId,
                game.SteamGenresComplete, game.SteamTags, game.TagSteamId, game.PlaySeconds) = originalDetails;
            _library.IgnoredPaths = [.. originalIgnored];
            _discoveries = [.. originalDiscoveries];
            _watcher = originalWatcher;
            if (!originalGenreAttempt) _attemptedGenres.Remove(steamId);
            else _attemptedGenres.Add(steamId);
            if (!originalTagAttempt) _attemptedTags.Remove(steamId);
            else _attemptedTags.Add(steamId);
            if (retrySaved)
            {
                InvalidateEntry(game);
                Require(Save(), "The game editor fixture could not restore the library.");
                Render();
            }
            _saveFailed = originalSaveFailed;
        }
        await WaitFor(() => _detailsRequest == null && _artwork.Picture != null, "The fixture game's artwork did not return after the save checks.");
    }

    private async Task VerifyAutomaticUpdatePrompt(string preview)
    {
        Require(!new LauncherPreferences().AutomaticUpdates && !_library.Preferences.AutomaticUpdates,
            "Automatic installation was enabled for a new or migrated profile.");
        var windowWidth = Width;
        var windowHeight = Height;
        var offer = OfferAutomaticUpdates();
        foreach (var size in new[] { (Width: 730, Height: 510), (Width: 1230, Height: 805), (Width: 1600, Height: 900) })
        {
            Width = size.Width;
            Height = size.Height;
            await Task.Delay(100);
            Capture(Path.Combine(Path.GetDirectoryName(preview)!, $"automatic-updates-prompt-{size.Width}.png"));
        }
        var keepManual = PromptButton("Keep manual updates");
        await WaitFor(() => keepManual.IsFocused, "The automatic-update prompt did not focus its manual choice.");
        keepManual.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = Key.Escape });
        Require(!await offer && !_store.Load().Preferences.AutomaticUpdates,
            "Dismissing the prompt enabled automatic updates.");

        offer = OfferAutomaticUpdates();
        UpdateLayout();
        PromptButton("Keep manual updates").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(!await offer && !_store.Load().Preferences.AutomaticUpdates,
            "Keeping manual updates enabled automatic updates.");

        offer = OfferAutomaticUpdates();
        UpdateLayout();
        PromptButton("Enable automatic updates").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(await offer && _store.Load().Preferences.AutomaticUpdates, "Opting in did not persist the automatic-update preference.");
        _library.Preferences.AutomaticUpdates = false;
        Require(Save(), "The update prompt fixture could not reset the preference.");
        Width = windowWidth;
        Height = windowHeight;
        UpdateLayout();

        Button PromptButton(string label) => DialogHost.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyEnabled && Equals(button.Content, label));
    }
}
