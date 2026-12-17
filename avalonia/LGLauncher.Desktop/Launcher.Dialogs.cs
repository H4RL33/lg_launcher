using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly FilePickerFileType Executables = new("Windows executables") { Patterns = ["*.exe"] };
    private static readonly FilePickerFileType GameLaunchFiles = new("Game launch files") { Patterns = GameSessions.LaunchFilePatterns };
    private static readonly FilePickerFileType Images = new("Images") { Patterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp"] };
    private const int ContributionReminderInterval = 50;
    private const string ProjectRepositoryUrl = "https://github.com/H4RL33/lg_launcher";
    private bool _contributionReminderPending;
    private Button? _fontPicker;
    private string[]? _systemFonts;
    private sealed record FontOption(string? Name, string Label);

    private void ApplyFont()
    {
        var saved = _library.Preferences.InterfaceFont;
        FontFamily = String.IsNullOrWhiteSpace(saved) ? _defaultFont : new FontFamily(saved);
        FontSize = EffectiveFontSize;
        var resources = Application.Current!.Resources;
        resources["LG.InterfaceFont"] = FontFamily;
        var difference = FontSize - _defaultFontSize;
        foreach (var size in new[] { 10, 11, 12, 13, 15, 16, 17, 20, 30, 31, 41 })
            resources[$"LG.Font.{size}"] = size + difference;
        // Native popups sit outside the layout transform.
        resources["LG.PopupFont.12"] = (12 + difference) * EffectiveInterfaceScale;
        resources["LG.PopupFont.13"] = (13 + difference) * EffectiveInterfaceScale;
    }

    private Button BuildFontPicker()
    {
        _systemFonts ??= FontManager.Current.SystemFonts.Select(font => font.Name)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var options = new List<FontOption> { new(null, "System default") };
        options.AddRange(_systemFonts.Select(name => new FontOption(name, name)));
        var saved = _library.Preferences.InterfaceFont;
        var current = options.Find(option => String.Equals(option.Name, saved, StringComparison.CurrentCultureIgnoreCase));
        if (current == null && !String.IsNullOrWhiteSpace(saved))
        {
            current = new FontOption(saved, saved);
            options.Insert(1, current);
        }
        current ??= options[0];
        var picker = BuildChoicePicker("Interface font", options, current, choice => choice.Label, selected =>
        {
            var preferences = _library.Preferences;
            if (!SavePreference(preferences.InterfaceFont, selected.Name, value => preferences.InterfaceFont = value, ApplyFont)) return false;
            Status(selected.Name == null ? "Restored the default interface font." : "Interface font updated.");
            return true;
        }, textSearch: true);
        foreach (var item in picker.ContextMenu!.Items.OfType<MenuItem>())
        {
            if (item.Tag is not FontOption option) continue;
            var name = option.Name;
            // Symbol-only faces map ordinary letters to pictograms.
            var face = name == null || name.Contains("Wingdings", StringComparison.OrdinalIgnoreCase) ||
                name is "Symbol" or "Webdings" or "Marlett" or "Segoe MDL2 Assets" or "Segoe Fluent Icons"
                ? _defaultFont : new FontFamily(name);
            item.HeaderTemplate = new FuncDataTemplate<string>((label, _) => new TextBlock
            {
                Text = label, FontFamily = face, FontWeight = FontWeight.Normal, VerticalAlignment = VerticalAlignment.Center
            });
        }
        picker.MinWidth = 100;
        picker.MaxWidth = 252;
        picker.HorizontalAlignment = HorizontalAlignment.Right;
        return _fontPicker = picker;
    }

    private Task<bool> ShowModal(ModalDialog dialog)
    {
        DismissFooterFlyout();
        if (_closed) return Task.FromResult(false);
        dialog.Closed += (_, _) =>
        {
            CancelMotion(dialog);
            Dispatcher.UIThread.Post(() =>
            {
                TryReviewMissingExecutables();
                _ = TryOfferLocalQbittorrentStart();
                TryShowContributionReminder();
                TryAutomaticUpdate();
            }, DispatcherPriority.Background);
        };
        var result = DialogHost.Show(dialog);
        AnimateView(dialog);
        return result;
    }

    private static TextBox TextField(string? text, string name)
    {
        var box = new TextBox { Text = text ?? "", Classes = { "lg" } };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static TextBox ModalTextField(string? text, string name)
    {
        var field = TextField(text, name);
        field.Classes.Add("lg-modal-field");
        return field;
    }

    private static void Field(StackPanel body, string label, Control control)
    {
        body.Children.Add(new StackPanel { Spacing = 5, Children = { Label(label, muted: true), control } });
    }

    private static Button DialogActions(ModalDialog dialog, string submit, Action? action, bool defaultAction = true)
    {
        var cancel = ActionButton("Cancel", () => dialog.Close(), "quiet");
        dialog.InitialFocus = cancel;
        dialog.Footer.Children.Add(cancel);
        var save = ActionButton(submit, action, "primary");
        if (defaultAction) dialog.DefaultButton = save;
        dialog.Footer.Children.Add(save);
        return save;
    }

    private Task<bool> Confirm(string title, string message, string action = "Continue", bool destructive = false)
    {
        var dialog = new ModalDialog(title, 453);
        dialog.Body.Children.Add(Label(message, muted: true));
        var confirm = DialogActions(dialog, action, () => dialog.Close(true), defaultAction: false);
        if (destructive)
        {
            confirm.Classes.Remove("primary");
            confirm.Classes.Add("destructive");
        }
        return ShowModal(dialog);
    }

    private Task Notice(string title, string message)
    {
        var dialog = new ModalDialog(title, 453);
        dialog.Body.Children.Add(Label(message, muted: true));
        var close = ActionButton("OK", () => dialog.Close(), "primary");
        dialog.InitialFocus = dialog.DefaultButton = close;
        dialog.Footer.Children.Add(close);
        return ShowModal(dialog);
    }

    private async Task<bool> ShowFirstUsagePrompts()
    {
        if (_library.UsageNoticeAccepted) return true;
        if (!await UsageNotice()) return false;
        if (_library.Folder == null) await OfferLibraryDirectory();
        if (UpdateInstaller.SupportsAutomaticUpdates && !_library.Preferences.AutomaticUpdates) await OfferAutomaticUpdates();
        return true;
    }

    private void RecordGameReturn()
    {
        var returns = ++_library.GameReturns;
        if (!_library.Preferences.DisableContributionReminders && (returns == 1 || returns % ContributionReminderInterval == 0))
            _contributionReminderPending = true;
    }

    private void TryShowContributionReminder()
    {
        if (!_contributionReminderPending || _library.Preferences.DisableContributionReminders || _closed || _allowClose ||
            _updateHandoff || _playing.Count > 0 || !IsVisible || WindowState == WindowState.Minimized || DialogHost.HasModal) return;

        _contributionReminderPending = false;
        var dialog = new ModalDialog("Thanks for using Loosey Launcher", 453);
        dialog.Body.Children.Add(Label("If you find Loosey Launcher useful, you’re welcome to support its development on Ko-fi."));
        dialog.Body.Children.Add(Label("You can also suggest an idea or report a bug on GitHub."));
        var github = IconButton("View on GitHub", "LG.Icon.ExternalLink", () => _ = OpenProjectPage(ProjectRepositoryUrl, "GitHub"));
        var kofi = IconButton("Visit Ko-fi", "LG.Icon.KoFi", OpenSupportPage);
        AutomationProperties.SetName(github, "View on GitHub");
        AutomationProperties.SetName(kofi, "Visit Ko-fi");
        dialog.Body.Children.Add(Actions(github, kofi));
        var close = ActionButton("Close", () => dialog.Close(), "quiet");
        dialog.InitialFocus = dialog.DefaultButton = close;
        dialog.Footer.Children.Add(close);
        _ = ShowModal(dialog);
    }

    private Task<bool> UsageNotice()
    {
        var dialog = new ModalDialog("Use games you’re authorized to play", 475);
        dialog.Body.Children.Add(Label(UsageDisclosure));
        var warning = Label("", muted: true);
        dialog.Body.Children.Add(warning);
        var exit = ActionButton("Exit", () => dialog.Close(), "quiet");
        dialog.InitialFocus = exit;
        dialog.Footer.Children.Add(exit);
        dialog.Footer.Children.Add(ActionButton("I understand", () =>
        {
            _library.UsageNoticeAccepted = true;
            if (Save()) dialog.Close(true);
            else
            {
                _library.UsageNoticeAccepted = false;
                _saveFailed = false;
                warning.Text = "Your acknowledgment could not be saved. Check that your user profile is writable and try again.";
            }
        }, "primary"));
        return ShowModal(dialog);
    }

    private async void AddFromFile()
    {
        var path = await PickLocalPath("Choose a game executable", _library.Folder, GameLaunchFiles);
        if (path == null) return;
        if (IsWebDownloadIncomplete(path))
        {
            await Notice("Download in progress", "Choose the installed executable after the download finishes.");
            return;
        }
        var existing = _library.Games.Find(game => game.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            SelectGame(existing);
            Status("This executable is already in your library.");
            return;
        }
        EditGame(new Game { Title = Discovery.FriendlyName(Path.GetFileNameWithoutExtension(path)), Path = path }, true);
    }

    private Task<string?> PickLibraryDirectory() =>
        PickLocalPath("Choose game library directory", _library.Folder);

    private Task OfferLibraryDirectory()
    {
        var dialog = new ModalDialog("Game library directory", 470);
        dialog.Body.Children.Add(Label("Choose where your installed games are stored. New games found there appear in Discoveries for review."));
        dialog.Body.Children.Add(Label("You can set or change this directory later in Settings > Storage.", muted: true));
        var warning = Label("", muted: true);
        warning.IsVisible = false;
        dialog.Body.Children.Add(warning);

        var skip = ActionButton("Skip for now", () => dialog.Close(), "quiet");
        var choose = ActionButton("Choose directory", () => _ = SelectDirectory(), "primary");
        dialog.InitialFocus = skip;
        dialog.Footer.Children.Add(skip);
        dialog.Footer.Children.Add(choose);
        return ShowModal(dialog);

        async Task SelectDirectory()
        {
            if (await PickLibraryDirectory() is not { } path || _closed) return;
            if (SaveLibraries([new(path), .. _library.Libraries], startDiscovery: false)) dialog.Close(true);
            else
            {
                warning.Text = "The library directory could not be saved.";
                warning.IsVisible = true;
            }
        }
    }

    private async void DeleteCollection(GameCollection collection)
    {
        if (!await Confirm("Delete collection", $"Delete “{collection.Name}”? The games will stay in your library.", "Delete collection")) return;
        _library.Collections.Remove(collection);
        foreach (var game in _library.Games) game.CollectionIds.Remove(collection.Id);
        if (Save()) Status("Collection deleted.");
        Navigate(Page.Collections);
    }

    private async void EditGame(Game game, bool adding) => await ShowGameEditor(game, adding,
        (id, token) => _steam.GetGenres(id, token));

    private async Task ShowGameEditor(Game game, bool adding, Func<int, CancellationToken, Task<List<string>?>> getSteamGenres,
        Func<string, CancellationToken, Task<List<SteamMatch>>>? searchSteam = null,
        Func<CancellationToken, WindowsDesktop.InstalledApp[]>? installedApps = null)
    {
        var metadata = adding ? null : ActionButton("Manage metadata", () => _ = ShowGameMetadata(game), "quiet");
        if (metadata != null) metadata.HorizontalAlignment = HorizontalAlignment.Left;
        var dialog = new ModalDialog(adding ? "Add game" : "Edit game", 574, footerLeading: metadata);
        var body = dialog.Body;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        var token = lifetime.Token;
        dialog.Closed += (_, _) => lifetime.Cancel();
        var title = ModalTextField(game.Title, "Game title");
        title.MaxLength = 150;
        Field(body, "Game title", title);
        var executable = ModalTextField(game.Path, "Executable");
        var selectedTransfer = game.SetupTransferId == null ? null : GameTransfer(game);
        var automaticTransferTitle = UsesTransferTitle(game) ? title.Text?.Trim() : null;
        var transferTitleFromSteam = false;
        var browse = ActionButton("Browse", async () =>
        {
            string? start;
            try { start = Path.GetDirectoryName(executable.Text) ?? game.SetupTransferFolder; }
            catch (ArgumentException) { start = _library.Folder; }
            var path = await PickLocalPath("Choose a game executable", start, GameLaunchFiles);
            if (path != null && !token.IsCancellationRequested) executable.Text = path;
        });
        var pathField = Beside(executable, browse);
        var useApp = game.WindowsAppId != null;
        var appId = game.WindowsAppId;
        var appField = new StackPanel { Spacing = 5, IsVisible = useApp };
        var fileField = new StackPanel { IsVisible = !useApp };
        Field(fileField, "Executable", pathField);
        var sources = new List<(string Label, bool Packaged, WebTransfer? Transfer)> { ("Installed executable", false, null) };
        if (OperatingSystem.IsWindows() || useApp) sources.Add(("Microsoft Store app", true, null));
        if (adding && game.SetupTransferId == null && _webTransfers is { } transfers)
            sources.AddRange(transfers.Items.Where(item => item.LocalTargetAvailable &&
                !_library.Games.Any(entry => entry.SetupTransferId == item.Id))
                .Select(item => (item.Snapshot.Name, false, (WebTransfer?)item)));
        if (sources.Count > 1 && game.SetupTransferId == null)
        {
            var picker = BuildChoicePicker("Game source", sources, sources[useApp ? 1 : 0], source => source.Label, source =>
            {
                selectedTransfer = source.Transfer;
                transferTitleFromSteam = false;
                useApp = source.Packaged;
                fileField.IsVisible = !useApp;
                appField.IsVisible = useApp;
                if (useApp && appField.Children.Count == 0) _ = LoadApps();
                pathField.IsEnabled = selectedTransfer == null;
                if (selectedTransfer != null)
                {
                    automaticTransferTitle = TransferSuggestedTitle(selectedTransfer);
                    title.Text = automaticTransferTitle;
                    executable.Clear();
                }
                return true;
            });
            Field(body, "Game source", picker);
        }

        async Task LoadApps()
        {
            appField.Children.Add(Label("Loading Windows apps…", muted: true));
            try
            {
                var apps = await Task.Run(() => (installedApps ?? WindowsDesktop.InstalledApps)(token), token);
                if (token.IsCancellationRequested) return;
                var current = apps.FirstOrDefault(item => item.Id == appId);
                var previousName = current?.Name;
                var picker = BuildChoicePicker<WindowsDesktop.InstalledApp?>("Windows app", apps, current,
                    item => item?.Name ?? (appId == null ? "Choose an app" : "App unavailable · Choose another"), item =>
                    {
                        if (item == null) return false;
                        if (string.IsNullOrWhiteSpace(title.Text) || adding && title.Text == previousName)
                            title.Text = item.Name;
                        previousName = item.Name;
                        appId = item.Id;
                        return true;
                    }, textSearch: true);
                appField.Children.Clear();
                if (apps.Length > 0) Field(appField, "Windows app", picker);
                else appField.Children.Add(Label("No packaged Windows apps were found.", muted: true));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or
                UnauthorizedAccessException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
            {
                if (token.IsCancellationRequested) return;
                appField.Children.Clear();
                appField.Children.Add(Label("Windows could not list installed apps. Reopen the editor to try again.", muted: true));
            }
        }
        pathField.IsEnabled = adding ? selectedTransfer == null : game.SetupTransferId == null || CanSetUpTransferGame(game);
        if (!adding && game.SetupTransferId != null)
        {
            LinkedTransferChanged += RefreshExecutable;
            dialog.Closed += (_, _) => LinkedTransferChanged -= RefreshExecutable;
        }
        void RefreshExecutable() => pathField.IsEnabled = CanSetUpTransferGame(game);
        body.Children.Add(fileField);
        body.Children.Add(appField);
        if (useApp) _ = LoadApps();
        if (game.SetupTransferId != null)
            body.Children.Add(Label("Choose the installed game executable after downloading and installing the game.", muted: true));
        var arguments = ModalTextField(game.Arguments, "Launch arguments");
        Field(body, "Launch arguments (optional)", arguments);
        var displayedSeconds = Math.Max(0, game.PlaySeconds);
        var originalHours = (displayedSeconds / 3600).ToString(CultureInfo.InvariantCulture);
        var originalMinutes = (displayedSeconds % 3600 / 60).ToString(CultureInfo.InvariantCulture);
        var hours = ModalTextField(originalHours, "Total playtime hours");
        var minutes = ModalTextField(originalMinutes, "Total playtime minutes");
        var playtimeError = Label("", muted: true);
        playtimeError.IsVisible = false;
        AutomationProperties.SetLiveSetting(playtimeError, AutomationLiveSetting.Polite);
        if (!adding)
        {
            var hoursColumn = new StackPanel();
            var minutesColumn = new StackPanel();
            Field(hoursColumn, "Hours", hours);
            Field(minutesColumn, "Minutes", minutes);
            Grid.SetColumn(minutesColumn, 1);
            var duration = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("*,*"),
                ColumnSpacing = 8,
                Children = { hoursColumn, minutesColumn }
            };
            Field(body, "Total playtime", duration);
            body.Children.Add(playtimeError);
        }
        var app = ModalTextField(game.SteamId > 0 ? game.SteamId.ToString(CultureInfo.InvariantCulture) : null, "Steam App ID");
        WireSteamAppSearch(body, app, title, searchSteam ?? ((query, cancellation) => _steam.Search(query, cancellation)), token,
            match =>
            {
                if (selectedTransfer == null && game.SetupTransferId == null || automaticTransferTitle == null ||
                    title.Text?.Trim() != automaticTransferTitle || String.IsNullOrWhiteSpace(match.Title)) return;
                automaticTransferTitle = match.Title;
                transferTitleFromSteam = true;
                title.Text = automaticTransferTitle;
            });
        var savedGenreText = String.Join(", ", game.GenreNames);
        var genreField = ModalTextField(savedGenreText, "Genres");
        genreField.PlaceholderText = "Genres, separated by commas";
        var originalGenres = genreField.Text;
        var steamGenres = new Button { Content = "Use Steam genres", Classes = { "lg" } };
        var genreStatus = Label("", muted: true);
        genreStatus.IsVisible = false;
        var fetchedGenreId = 0;
        string? fetchedGenreText = null;
        List<string>? fetchedGenres = null;
        steamGenres.Click += async (_, _) =>
        {
            genreStatus.IsVisible = true;
            if (!TrySteamAppId(app.Text, out var requestedId))
            {
                genreStatus.Text = String.IsNullOrWhiteSpace(app.Text)
                    ? "Enter a Steam App ID to look up genres."
                    : "Steam App ID must be a positive number.";
                return;
            }

            var previousText = genreField.Text;
            var submit = dialog.DefaultButton!;
            if (steamGenres.IsFocused) genreField.Focus();
            steamGenres.IsEnabled = submit.IsEnabled = false;
            genreStatus.Text = "Loading Steam genres…";
            try
            {
                var found = await getSteamGenres(requestedId, token);
                if (token.IsCancellationRequested) return;
                if (!TrySteamAppId(app.Text, out var currentId) || currentId != requestedId || genreField.Text != previousText)
                    genreStatus.Text = "The App ID or genres changed. Use Steam genres again to refresh them.";
                else if (found == null)
                    genreStatus.Text = "Steam could not provide genres for this App ID.";
                else if (found.Count == 0)
                    genreStatus.Text = "Steam lists no genres for this App ID.";
                else
                {
                    fetchedGenreId = requestedId;
                    fetchedGenres = found;
                    fetchedGenreText = genreField.Text = String.Join(", ", found);
                    genreStatus.IsVisible = false;
                }
            }
            catch (HttpRequestException) { if (!token.IsCancellationRequested) genreStatus.Text = "Steam is unavailable. Try again or enter genres manually."; }
            catch (OperationCanceledException) { if (!token.IsCancellationRequested) genreStatus.Text = "Steam genre lookup timed out. Try again."; }
            finally { if (!token.IsCancellationRequested) steamGenres.IsEnabled = submit.IsEnabled = true; }
        };
        Field(body, "Genres", Beside(genreField, steamGenres));
        body.Children.Add(genreStatus);
        var tagsField = ModalTextField(String.Join(", ", game.TagNames), "Tags");
        tagsField.PlaceholderText = "Tags, separated by commas";
        var originalTags = tagsField.Text;
        var tagsStatus = Label("", muted: true);
        tagsStatus.IsVisible = false;
        (int Id, List<string> Values, string? Text)? fetchedTags = null;
        var steamTags = new Button { Content = "Use Steam tags", Classes = { "lg" } };
        steamTags.Click += (_, _) => _ = LoadSteamTags();
        Field(body, "Tags", Beside(tagsField, steamTags));
        if (game.UsesRawg) body.Children.Add(RawgLink());
        body.Children.Add(tagsStatus);
        var accent = game.CustomAccentColour;
        if (!adding) Field(body, "Accent colour", BuildGameAccentEditor(game, colour => accent = colour));
        var scale = game.Scale;
        Field(body, "Scale", BuildChoicePicker("Game scale", Enum.GetValues<GameScale>(), scale,
            choice => choice == GameScale.Unspecified ? "Unspecified" : choice.ToString(), choice =>
            {
                scale = choice;
                return true;
            }));
        var error = Label("", muted: true);
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        body.Children.Add(error);
        var previousSteamId = game.SteamId;
        DialogActions(dialog, adding ? "Add to library" : "Save changes", () =>
        {
            var name = title.Text?.Trim() ?? "";
            if (name.Length == 0) { error.Text = "Enter a game title."; return; }
            var playSeconds = game.PlaySeconds;
            var changedPlaytime = !adding && (hours.Text?.Trim() != originalHours || minutes.Text?.Trim() != originalMinutes);
            if (changedPlaytime && !Game.TryParsePlaytime(hours.Text, minutes.Text, out playSeconds))
            {
                playtimeError.Text = "Enter whole hours and minutes (0–59) within the supported playtime range.";
                playtimeError.IsVisible = true;
                Dispatcher.UIThread.Post(() => playtimeError.BringIntoView(), DispatcherPriority.Loaded);
                return;
            }
            playtimeError.IsVisible = false;
            var typedPath = executable.Text?.Trim().Trim('"') ?? "";
            var transferId = selectedTransfer?.Id ?? game.SetupTransferId;
            var pending = transferId != null && typedPath.Length == 0;
            var path = "";
            if (pending && _library.Games.Any(entry => entry != game && entry.SetupTransferId == transferId))
            { error.Text = "This transfer already has a game in the library."; return; }
            if (useApp)
            {
                if (!WindowsDesktop.IsPackagedAppId(appId)) { error.Text = "Choose a Windows app."; return; }
                if (_library.Games.Any(entry => entry != game && string.Equals(entry.WindowsAppId, appId, StringComparison.OrdinalIgnoreCase)))
                { error.Text = "This Windows app is already in the library."; return; }
            }
            else if (!pending)
            {
                if (!Path.IsPathFullyQualified(typedPath)) { error.Text = "Choose an executable using its full path."; return; }
                try { path = Path.GetFullPath(typedPath); }
                catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
                { error.Text = "Enter a valid Windows executable path."; return; }
                if (!GameSessions.IsLaunchFile(path) ||
                    ((adding || !path.Equals(game.Path, StringComparison.OrdinalIgnoreCase)) && !File.Exists(path)))
                { error.Text = "Choose an existing .exe, .cmd, .ps1, or .bat file."; return; }
                if (IsWebDownloadIncomplete(path) || transferId != null && !CanSetUpTransferGame(game))
                { error.Text = "Wait for the download to finish and choose the installed executable."; return; }
                if (_library.Games.Any(entry => entry != game && path.Equals(entry.Path, StringComparison.OrdinalIgnoreCase)))
                { error.Text = "This executable is already in the library."; return; }
            }
            var id = 0;
            var typedId = app.Text?.Trim() ?? "";
            if (typedId.Length > 0 && !TrySteamAppId(typedId, out id))
            { error.Text = "Select a Steam search result or enter a positive App ID."; return; }
            var genres = ParseGenreInput(genreField.Text);
            var usingFetchedGenres = fetchedGenres != null && genreField.Text == fetchedGenreText;
            var editedGenres = !usingFetchedGenres && genreField.Text != originalGenres;
            if (editedGenres && genres.Any(genre => genre.Length > 45))
            {
                error.Text = "Enter genres of up to 45 characters each.";
                return;
            }
            var previousDetails = (game.Title, game.Path, game.WindowsAppId, game.Arguments, game.SteamId, game.PlaySeconds);
            var previousSetup = (game.SetupTransferId, game.SetupTransferFolder, game.SetupTransferOutcome, game.SetupTransferAutoTitle);
            var previousGenres = (game.Genres, game.ManualGenres, game.GenreSteamId, game.SteamGenresComplete);
            var previousTags = (game.SteamTags, game.TagSteamId, game.ManualTags);
            var previousClassification = (game.Scale, game.AddedUtc, game.CustomAccentColour);
            var previousIgnoredPaths = _library.IgnoredPaths;
            var previouslyUnsaved = _saveFailed;
            var steamIdChanged = game.SteamId != id;
            var retryGenres = false;
            if (usingFetchedGenres && fetchedGenreId == id)
            {
                game.Genres = [.. fetchedGenres!];
                // An explicit Steam choice must survive the preferred RAWG lookup.
                game.ManualGenres = _rawgMode == RawgMode.Preferred;
                game.GenreSteamId = id;
                game.SteamGenresComplete = true;
            }
            else if (editedGenres && genres.Length > 0)
            {
                game.Genres = [.. genres];
                game.ManualGenres = true;
                game.GenreSteamId = 0;
                game.SteamGenresComplete = false;
            }
            else if (usingFetchedGenres || editedGenres || (!game.ManualGenres && steamIdChanged))
            {
                game.Genres = null;
                game.ManualGenres = false;
                game.GenreSteamId = 0;
                game.SteamGenresComplete = false;
                retryGenres = true;
            }
            game.Title = name;
            game.Path = path;
            game.WindowsAppId = useApp ? appId : null;
            game.SetupTransferId = pending ? transferId : null;
            game.SetupTransferFolder = pending ? game.SetupTransferFolder ?? selectedTransfer?.TargetDirectory : null;
            game.SetupTransferOutcome = pending ? game.SetupTransferOutcome : null;
            game.SetupTransferAutoTitle = pending ? !transferTitleFromSteam && name == automaticTransferTitle : null;
            if (pending && selectedTransfer is { Snapshot: { } snapshot })
            {
                if (snapshot.OutputPath != null)
                {
                    game.SetupTransferOutcome = "Awaiting setup";
                    game.SetupTransferFolder = PublishedGameFolder(snapshot.OutputPath, selectedTransfer.TargetDirectory);
                }
                else if (snapshot.Progress.State is WebDownloadState.Cancelled or WebDownloadState.Failed)
                    game.SetupTransferOutcome = DescribeWebTransferState(snapshot.Progress);
            }
            game.Arguments = arguments.Text ?? "";
            game.PlaySeconds = playSeconds;
            if (steamIdChanged)
            {
                game.SteamTags = null;
                game.TagSteamId = 0;
            }
            if (fetchedTags is { } fetched && fetched.Id == id && tagsField.Text == fetched.Text)
            {
                game.SteamTags = fetched.Values;
                game.TagSteamId = id;
                game.ManualTags = _rawgMode == RawgMode.Preferred ? [.. fetched.Values] : null;
            }
            else if (tagsField.Text != originalTags && tagsField.Text != fetchedTags?.Text)
            {
                game.ManualTags = [.. ParseGenreInput(tagsField.Text)];
            }
            game.Scale = scale;
            game.CustomAccentColour = accent;
            game.SteamId = id;
            game.RawgMode = _rawgMode;
            var previousSocialActivity = _library.SocialGameOutbox;
            if (adding)
            {
                game.AddedUtc = DateTime.UtcNow;
                _library.Games.Add(game);
                RecordSocialGameActivity(game, "added");
            }
            if (previousIgnoredPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
                _library.IgnoredPaths = previousIgnoredPaths.Where(item => !path.Equals(item, StringComparison.OrdinalIgnoreCase)).ToList();

            if (!Save())
            {
                (game.Title, game.Path, game.WindowsAppId, game.Arguments, game.SteamId, game.PlaySeconds) = previousDetails;
                (game.SetupTransferId, game.SetupTransferFolder, game.SetupTransferOutcome, game.SetupTransferAutoTitle) = previousSetup;
                (game.Genres, game.ManualGenres, game.GenreSteamId, game.SteamGenresComplete) = previousGenres;
                (game.SteamTags, game.TagSteamId, game.ManualTags) = previousTags;
                (game.Scale, game.AddedUtc, game.CustomAccentColour) = previousClassification;
                if (adding) _library.Games.Remove(game);
                _library.SocialGameOutbox = previousSocialActivity;
                _library.IgnoredPaths = previousIgnoredPaths;
                _saveFailed = previouslyUnsaved;
                error.Text = "The library could not be saved. Check that the profile folder is writable and try again.";
                Dispatcher.UIThread.Post(() => error.BringIntoView(), DispatcherPriority.Loaded);
                return;
            }

            if (adding || steamIdChanged) QueueSocialFriendsRefresh();
            _discoveries.RemoveAll(item => path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
            if (retryGenres) _attemptedGenres.Remove(id);
            if (steamIdChanged)
            {
                _attemptedTags.Remove(id);
            }
            if (steamIdChanged || pending && UsesTransferTitle(game)) _attemptedGameDetails.Remove(id);
            Status(adding ? "Added " + name + " to your library." : "Game updated.");
            InvalidateEntry(game);
            dialog.Close(true);
        });
        dialog.InitialFocus = title;
        if (!await ShowModal(dialog)) return;
        RefreshManagedGameStatus();
        if (adding) SelectGame(game); else Render();
        if (adding && game.SteamId == 0) TryMatch(game);
        else if (game.SteamId > 0 && (adding || game.SteamId != previousSteamId)) _ = EnsureHeader(game.SteamId, _background.Token);
        QueueSteamMetadata();

        async Task LoadSteamTags()
        {
            tagsStatus.IsVisible = true;
            if (!TrySteamAppId(app.Text, out var requestedId))
            {
                tagsStatus.Text = "Enter a positive Steam App ID to look up tags.";
                return;
            }
            var submit = dialog.DefaultButton!;
            if (!submit.IsEnabled) return;
            var previousText = tagsField.Text;
            steamGenres.IsEnabled = steamTags.IsEnabled = submit.IsEnabled = false;
            tagsStatus.Text = "Loading Steam tags…";
            try
            {
                var tags = requestedId == game.SteamId && game.HasSteamTags ? game.SteamTags :
                    await _steam.GetStoreTags(requestedId, token);
                if (token.IsCancellationRequested) return;
                if (!TrySteamAppId(app.Text, out var currentId) || currentId != requestedId || tagsField.Text != previousText)
                    tagsStatus.Text = "The App ID or tags changed. Use Steam tags again to refresh them.";
                else if (tags == null)
                    tagsStatus.Text = "Steam could not provide tags for this App ID.";
                else
                {
                    tagsField.Text = String.Join(", ", tags);
                    fetchedTags = (requestedId, tags, tagsField.Text);
                    tagsStatus.IsVisible = false;
                }
            }
            catch (HttpRequestException) { if (!token.IsCancellationRequested) tagsStatus.Text = "Steam is unavailable. Try again or enter tags manually."; }
            catch (OperationCanceledException) { if (!token.IsCancellationRequested) tagsStatus.Text = "Steam tag lookup timed out. Try again."; }
            finally
            {
                if (!token.IsCancellationRequested) steamGenres.IsEnabled = steamTags.IsEnabled = submit.IsEnabled = true;
            }
        }
    }

    private void WireSteamAppSearch(StackPanel body, TextBox app, TextBox title,
        Func<string, CancellationToken, Task<List<SteamMatch>>> find, CancellationToken lifetime, Action<SteamMatch> selected)
    {
        app.MaxLength = 150;
        app.PlaceholderText = "App ID or game title";
        AutomationProperties.SetHelpText(app, "Enter an App ID or search by game title.");
        var search = new Button { Content = "Search Steam", Classes = { "lg" }, IsEnabled = _playing.Count == 0 };
        Field(body, "Steam App ID (optional)", Beside(app, search));
        var matches = new ListBox
        {
            DisplayMemberBinding = new Binding(nameof(SteamMatch.Label)), MaxHeight = 120,
            IsVisible = false, Classes = { "lg" }
        };
        AutomationProperties.SetName(matches, "Steam search results");
        body.Children.Add(matches);
        var status = Label("", muted: true);
        status.IsVisible = false;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        body.Children.Add(status);
        CancellationTokenSource? pending = null;

        app.TextChanged += (_, _) => _ = Search(app.Text?.Trim() ?? "", asTyped: true);
        app.KeyDown += async (_, args) =>
        {
            if (args.Key != Key.Enter || AppQuery() is not { } query) return;
            args.Handled = true;
            await Search(query);
        };
        search.Click += async (_, _) => await Search(AppQuery() ?? title.Text?.Trim() ?? "");
        matches.SelectionChanged += (_, _) =>
        {
            if (matches.SelectedItem is not SteamMatch match) return;
            selected(match);
            app.Text = match.Id.ToString(CultureInfo.InvariantCulture);
            app.Focus();
        };

        string? AppQuery() => app.Text is { } value && value.Any(Char.IsLetter) ? value.Trim() : null;

        async Task Search(string query, bool asTyped = false)
        {
            pending?.Cancel();
            matches.IsVisible = false;
            matches.ItemsSource = null;
            status.IsVisible = false;
            if (lifetime.IsCancellationRequested || asTyped && (!query.Any(Char.IsLetter) || query.Length < 2)) return;

            status.IsVisible = true;
            if (_playing.Count > 0) { status.Text = "Steam search is paused during gameplay."; return; }
            if (query.Length < 2) { status.Text = "Enter at least two characters to search Steam."; return; }

            using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            pending = request;
            status.Text = "Searching Steam…";
            try
            {
                if (asTyped) await Task.Delay(350, request.Token);
                var found = await find(query, request.Token);
                if (request.IsCancellationRequested) return;
                matches.ItemsSource = found;
                matches.IsVisible = found.Count > 0;
                status.Text = found.Count > 0 ? "Select a match to fill in its App ID." : "No Steam matches found.";
                if (matches.IsVisible && app.IsFocused)
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (app.IsFocused && matches.IsEffectivelyVisible) matches.BringIntoView();
                    }, DispatcherPriority.Loaded);
            }
            catch (HttpRequestException) { if (!request.IsCancellationRequested) status.Text = "Steam is unavailable. You can enter an App ID manually."; }
            catch (OperationCanceledException) { if (!request.IsCancellationRequested) status.Text = "Steam search timed out."; }
            finally { if (ReferenceEquals(pending, request)) pending = null; }
        }
    }

    private static bool TrySteamAppId(string? value, out int id) =>
        Int32.TryParse(value?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    private Control BuildGameAccentEditor(Game game, Action<string?> select)
    {
        Color? current = ColourPicker.TryParseHex(game.CustomAccentColour, out var saved) ? saved : null;
        var automatic = DefaultAccentColour ?? BuiltInAccentColour;
        if (!_library.Preferences.DisableArtworkAccent && MatchesDetailsArtwork(game) && _artworkAccent is { } detected)
            automatic = detected;
        var value = Label("", muted: true);
        value.VerticalAlignment = VerticalAlignment.Center;
        var swatch = ColourPicker.Swatch(automatic);
        swatch.VerticalAlignment = VerticalAlignment.Center;
        var reset = ActionButton("Reset", null, "quiet");
        var choose = ActionButton("Choose colour", null);
        Click(reset, () => SetDraft(null));
        AutomationProperties.SetName(reset, "Reset game accent colour");
        Click(choose, () =>
        {
            var editor = new ColourPicker(automatic, current ?? automatic);
            var picker = new ModalDialog("Game accent colour", 420);
            editor.HexField.Classes.Add("lg-modal-field");
            picker.Body.Children.Add(editor);
            DialogActions(picker, "Apply", () =>
            {
                if (!editor.TryGetColour(out var colour)) return;
                SetDraft(colour);
                picker.Close(true);
            });
            picker.InitialFocus = editor.HexField;
            editor.HexField.SelectAll();
            _ = ShowModal(picker);
        });
        AutomationProperties.SetName(choose, "Game accent colour");
        RefreshDraft();
        return SettingsActionRow(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { swatch, value }
        }, Actions(choose, reset));

        void SetDraft(Color? colour)
        {
            current = colour;
            select(colour is { } custom ? ColourPicker.FormatHex(custom) : null);
            RefreshDraft();
        }

        void RefreshDraft()
        {
            swatch.Background = new SolidColorBrush(current ?? automatic);
            value.Text = current is { } custom ? ColourPicker.FormatHex(custom) : "Automatic";
            reset.IsEnabled = current.HasValue;
            AutomationProperties.SetHelpText(choose, $"Current value {value.Text}");
        }
    }

    private static Grid Beside(Control input, Button button)
    {
        var grid = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 8, Children = { input, button } };
        Grid.SetColumn(button, 1);
        return grid;
    }

    private void GameMenu(Control owner, Game game)
    {
        var menu = BuildGameMenu(game, PlacementMode.Bottom);
        owner.ContextMenu = menu;
        menu.Open(owner);
    }

    private ContextMenu BuildGameMenu(Game game, PlacementMode placement, bool deferActions = false)
    {
        var menu = LauncherMenus.Create(placement);
        var refresh = deferActions ? null : PopulateGameActions(game, menu.Items);
        menu.Opening += (_, _) => (refresh ??= PopulateGameActions(game, menu.Items))();
        return menu;
    }

    private Action PopulateGameActions(Game game, ItemCollection items)
    {
        MenuItem? edit = null;
        if (game.Archive == null)
        {
            if (game.WindowsAppId == null) items.AddAction("Open Folder", () => OpenGameFolder(game), "LG.Icon.FolderOpen");
            edit = items.AddAction("Edit game", () => { if (!ArchiveOwnsGame(game)) EditGame(game, false); }, "LG.Icon.Edit");
        }
        items.AddAction("Manage metadata", () => _ = ShowGameMetadata(game), "LG.Icon.Artwork");
        var refresh = items.AddAction("Refresh from Steam", () => _ = RefreshGameFromSteam(game), "LG.Icon.Refresh");
        items.AddAction("Add to collection", async () => await ShowCollectionPicker(game), "LG.Icon.Plus");
        var move = game.WindowsAppId == null && game.SetupTransferId == null
            ? items.AddAction(game.Archive == null ? "Move game" : "Move archive",
                () => _ = game.Archive == null ? ManageInstalledMove(game) : ManageArchiveMove(game), "LG.Icon.Move")
            : null;
        var archive = items.AddAction(game.Archive == null ? "Archive" : "Restore",
            () => _ = ManageGameArchive(game), "LG.Icon.Archive");
        items.AddSeparator();
        items.AddAction("Remove from library", () => _ = RemoveGameFromLibrary(game), "LG.Icon.Delete", destructive: true);
        RefreshActions();
        return RefreshActions;

        void RefreshActions()
        {
            if (edit != null) edit.IsEnabled = !ArchiveOwnsGame(game);
            refresh.IsEnabled = game.SteamId > 0 && _playing.Count == 0 && !_steamRefreshes.Contains(game.SteamId);
            archive.IsEnabled = CanRequestGameArchive(game);
            if (move != null) move.IsEnabled = ArchiveAvailable(game) && !IsGameArchiveQueued(game);
        }
    }

    private async void OpenGameFolder(Game game)
    {
        try
        {
            var path = game.SetupTransferFolder ?? Path.GetDirectoryName(game.Path);
            if (!Directory.Exists(path))
            {
                await Notice("Folder unavailable", "The game’s folder could not be found. Edit the game to update its executable path.");
                return;
            }
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path!) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Notice("Could not open folder", error.Message);
        }
    }

}
