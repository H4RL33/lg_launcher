using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly HttpClient RawgHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private RawgClient _rawg = new(RawgHttp);
    private RawgMode _rawgMode;
    private CancellationTokenSource? _rawgWork;
    private readonly HashSet<string> _rawgAttempts = new(StringComparer.OrdinalIgnoreCase);
    private string? _rawgError;
    private event Action? RawgStatusChanged;

    private void ApplyRawgSource(bool rejected = false)
    {
        _rawgWork?.Cancel();
        _rawgWork = null;
        _rawgAttempts.Clear();
        _rawgError = null;
        var prefs = _library.Preferences;
        var configured = !rejected && !String.IsNullOrWhiteSpace(ReadProtectedKey(prefs.RawgKeyBlob));
        if (!configured) prefs.PreferRawg = false;
        _rawgMode = !configured ? RawgMode.Disabled : prefs.PreferRawg ? RawgMode.Preferred : RawgMode.Fallback;
        foreach (var game in _library.Games) game.RawgMode = _rawgMode;
    }

    private Button RawgLink()
    {
        var link = ActionButton("Data by RAWG", () => _ = OpenProjectPage("https://rawg.io/", "RAWG"), "quiet");
        link.HorizontalAlignment = HorizontalAlignment.Left;
        ToolTip.SetTip(link, "Open rawg.io");
        return link;
    }

    private Control BuildRawgSettings()
    {
        var prefs = _library.Preferences;
        var rows = new StackPanel { Spacing = 12 };
        rows.AttachedToVisualTree += (_, _) => RawgStatusChanged += Refresh;
        rows.DetachedFromVisualTree += (_, _) => RawgStatusChanged -= Refresh;
        Refresh();
        return Section("Game metadata", rows);

        void Refresh()
        {
            rows.Children.Clear();
            var enabled = _rawgMode != RawgMode.Disabled;
            var setup = ActionButton("Configure", async () => await ConfigureRawg());
            AutomationProperties.SetName(setup, "Configure RAWG");
            var state = _rawgError ?? (enabled ? "API key saved" : "API key required");
            Control actions = setup;
            if (enabled && _rawgError != null)
            {
                var retry = QuietIconButton("Retry RAWG", "LG.Icon.Refresh", () =>
                {
                    _rawgError = null;
                    Refresh();
                    _ = QueueRawg();
                });
                retry.VerticalAlignment = VerticalAlignment.Center;
                actions = Actions(retry, setup);
            }
            rows.Children.Add(SettingsActionRow(new StackPanel
            {
                Spacing = 3, Children = { Label("RAWG"), Label(state, muted: true) }
            }, actions));
            const string title = "Default metadata source";
            var picker = BuildChoicePicker(title, new[] { false, true }, enabled && prefs.PreferRawg,
                rawg => rawg ? "RAWG" : "Steam", rawg => enabled &&
                    SavePreference(prefs.PreferRawg, rawg, value => prefs.PreferRawg = value, SourceChanged));
            picker.IsEnabled = enabled;
            picker.Width = 116;
            var description = enabled ? "Choose the source for genres and tags. RAWG also supplies release dates, developers and publishers for games without a Steam match."
                : "Add a RAWG key to choose where genres and tags come from.";
            rows.Children.Add(SettingsActionRow(new StackPanel
            {
                Spacing = 3, Children = { Label(title), Label(description, muted: true) }
            }, picker));
        }
    }

    private void SourceChanged()
    {
        ApplyRawgSource();
        RawgStatusChanged?.Invoke();
        RenderSidebar();
        QueueSteamMetadata();
    }

    private async Task<bool> ConfigureRawg()
    {
        var prefs = _library.Preferences;
        var key = ModalTextField(null, "RAWG API key");
        key.PasswordChar = '●';
        key.PlaceholderText = _rawgMode == RawgMode.Disabled ? "Enter API key" : "Enter a replacement API key";
        var dialog = new ModalDialog("Configure RAWG", 500)
        {
            MaxWidth = 500, Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        using var lifetime = new CancellationTokenSource();
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Body.Children.Add(Label("Use your own RAWG API key. The launcher sends game titles to RAWG for games without a Steam match, or for all games if RAWG is your default.", muted: true));
        dialog.Body.Children.Add(key);
        var status = Label("Your key is protected by your Windows account.", muted: true);
        dialog.Body.Children.Add(status);
        dialog.Body.Children.Add(ActionButton("Get an API key", () => _ = OpenProjectPage("https://rawg.io/apidocs", "RAWG"), "quiet"));
        if (!String.IsNullOrEmpty(prefs.RawgKeyBlob))
            dialog.Body.Children.Add(ActionButton("Remove saved key", () => Store(null), "quiet"));
        var save = DialogActions(dialog, "Save key", null);
        save.Click += async (_, _) => await Validate();
        dialog.InitialFocus = key;
        save.IsEnabled = false;
        key.TextChanged += (_, _) => save.IsEnabled = key.IsEnabled && !String.IsNullOrWhiteSpace(key.Text);
        return await ShowModal(dialog);

        async Task Validate()
        {
            var value = key.Text?.Trim();
            if (String.IsNullOrEmpty(value) || value.Length > 512 || value.Any(c => c <= ' ' || c >= 127))
            {
                status.Text = "Enter a valid RAWG API key.";
                return;
            }
            save.IsEnabled = key.IsEnabled = false;
            status.Text = "Checking your key with RAWG…";
            try
            {
                await _rawg.ValidateAsync(value, lifetime.Token);
                if (!lifetime.IsCancellationRequested) Store(value);
            }
            catch (Exception error) when (RawgFailure(error))
            {
                if (!lifetime.IsCancellationRequested) status.Text = RawgMessage(error);
            }
            finally { if (!lifetime.IsCancellationRequested) save.IsEnabled = key.IsEnabled = true; }
        }

        void Store(string? value)
        {
            var previous = (prefs.RawgKeyBlob, prefs.PreferRawg);
            var failed = _saveFailed;
            try
            {
                prefs.RawgKeyBlob = value == null ? null : WindowsProtectedSecret.Protect(value);
                if (value == null) prefs.PreferRawg = false;
                if (Save())
                {
                    SourceChanged();
                    dialog.Close(true);
                    return;
                }
                status.Text = "The profile could not be saved.";
            }
            catch (Exception error) when (error is IOException or CryptographicException)
            {
                status.Text = "Windows could not protect the key.";
            }
            (prefs.RawgKeyBlob, prefs.PreferRawg) = previous;
            _saveFailed = failed;
        }
    }

    private async Task<RawgMetadata?> FindRawgGame(Game game, CancellationToken token)
    {
        if (ReadProtectedKey(_library.Preferences.RawgKeyBlob) is not { } key) return null;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(token);
        var dialog = new ModalDialog("Find on RAWG", 500);
        dialog.Closed += (_, _) => work.Cancel();
        var query = ModalTextField(game.Title, "RAWG game title");
        query.MaxLength = 150;
        var status = Label("", muted: true);
        var results = new StackPanel { Spacing = 6 };
        dialog.Body.Children.Add(query);
        dialog.Body.Children.Add(status);
        dialog.Body.Children.Add(results);
        dialog.Body.Children.Add(RawgLink());
        RawgMetadata? selection = null;
        var search = DialogActions(dialog, "Search", null);
        search.Click += async (_, _) => await Search();
        dialog.InitialFocus = query;
        var opened = ShowModal(dialog);
        _ = Search();
        return await opened ? selection : null;

        async Task Search()
        {
            if (!search.IsEnabled || String.IsNullOrWhiteSpace(query.Text)) return;
            search.IsEnabled = false;
            var title = query.Text.Trim();
            status.Text = "Searching RAWG…";
            results.Children.Clear();
            try
            {
                var matches = await _rawg.SearchAsync(title, key, work.Token);
                if (work.IsCancellationRequested) return;
                status.Text = matches.Length == 0 ? "No games found. Try another title." : "Choose a game to use its genres and tags.";
                foreach (var match in matches)
                {
                    var name = match.Metadata.Name + (String.IsNullOrWhiteSpace(match.Released) ? "" : $" · {match.Released}");
                    var button = ActionButton(name, async () =>
                    {
                        results.IsEnabled = search.IsEnabled = false;
                        status.Text = "Loading game details…";
                        try
                        {
                            var metadata = match.Metadata with { Title = game.Title };
                            selection = game.SteamId > 0 ? metadata : await _rawg.WithDetailsAsync(metadata, key, work.Token);
                            if (!work.IsCancellationRequested) dialog.Close(true);
                        }
                        catch (Exception error) when (RawgFailure(error))
                        {
                            if (work.IsCancellationRequested) return;
                            status.Text = RawgMessage(error);
                            results.IsEnabled = search.IsEnabled = true;
                        }
                    });
                    button.HorizontalAlignment = HorizontalAlignment.Stretch;
                    button.HorizontalContentAlignment = HorizontalAlignment.Left;
                    button.Content = Label(name);
                    results.Children.Add(button);
                }
            }
            catch (Exception error) when (RawgFailure(error))
            {
                if (!work.IsCancellationRequested) status.Text = RawgMessage(error);
            }
            finally { if (!work.IsCancellationRequested) search.IsEnabled = true; }
        }
    }

    private static bool RawgFailure(Exception error) =>
        error is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException;

    private static string RawgMessage(Exception error) => error switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } =>
            "RAWG rejected the API key. Check the key and try again.",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "RAWG request limit reached. Try again later.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "RAWG could not find this game.",
        HttpRequestException { StatusCode: { } status } => $"RAWG returned HTTP {(int)status}. Try again later.",
        OperationCanceledException => "RAWG took too long to respond. Try again later.",
        InvalidDataException or JsonException => "RAWG returned unexpected data.",
        _ => "Could not reach RAWG. Try again later."
    };

    private Task QueueRawg() => CanFetch ? FetchRawg() : Task.CompletedTask;

    private bool NeedsRawg(Game game) => game.WantsRawg && !String.IsNullOrWhiteSpace(game.Title) &&
        !_rawgAttempts.Contains(game.Title) && (game.UsesRawg ? game.SteamId <= 0 && game.Rawg.Details == null :
            game.SteamId <= 0 || !game.ManualGenres || game.ManualTags == null) &&
        (_rawgMode == RawgMode.Preferred || !_matching.Contains(game)) && _rawgError == null;

    private static bool TemporaryRawgFailure(Exception error) => error is IOException or OperationCanceledException or
        HttpRequestException { StatusCode: null or HttpStatusCode.RequestTimeout or >= HttpStatusCode.InternalServerError };

    private async Task<RawgMetadata?> LookupRawg(string title, RawgMetadata? cached, bool details, string key, CancellationToken token)
    {
        var match = cached;
        for (var retry = 0; ; retry++)
        {
            try
            {
                if (match == null)
                {
                    match = RawgClient.ExactMatch(await _rawg.SearchAsync(title, key, token), title);
                    token.ThrowIfCancellationRequested();
                    if (match == null) return null;
                    if (details) await Task.Delay(500, token);
                }
                return details ? await _rawg.WithDetailsAsync(match, key, token) : match;
            }
            catch (Exception error) when (!token.IsCancellationRequested && retry < 2 && TemporaryRawgFailure(error))
            {
                // The network may still be coming online at sign-in. Keep a successful search across detail retries.
                await Task.Delay(TimeSpan.FromSeconds(retry == 0 ? 2 : 10), token);
            }
            catch (Exception error) when (error is JsonException or InvalidDataException or
                HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity })
            {
                // A missing game or malformed record must not disable the provider for the entire library.
                return null;
            }
        }
    }

    private async Task FetchRawg()
    {
        if (_rawgWork != null || _rawgMode == RawgMode.Disabled || _rawgError != null ||
            ReadProtectedKey(_library.Preferences.RawgKeyBlob) is not { } key) return;
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        _rawgWork = work;
        var token = work.Token;
        var changed = false;
        try
        {
            while (!_closed && !token.IsCancellationRequested)
            {
                var next = _game != null && NeedsRawg(_game) && _library.Games.Contains(_game)
                    ? _game : _library.Games.FirstOrDefault(NeedsRawg);
                if (next == null) break;
                var title = next.Title;
                var cached = next.UsesRawg ? next.Rawg : null;
                var match = await LookupRawg(title, cached, next.SteamId <= 0, key, token);
                token.ThrowIfCancellationRequested();
                if (match == null) _rawgAttempts.Add(title);
                else
                {
                    var entries = _library.Games.Where(game => game.WantsRawg &&
                        (cached == null ? !game.UsesRawg : ReferenceEquals(game.Rawg, cached)) &&
                        String.Equals(game.Title, title, StringComparison.OrdinalIgnoreCase)).ToArray();
                    if (entries.Length > 0)
                    {
                        if (!SaveRawg(entries, match)) break;
                        changed = true;
                        if (_game != null && entries.Contains(_game) && _page == Page.Game)
                        {
                            RenderGenres(_game);
                            RenderStoreTags(_game);
                        }
                        if (SearchDropdown.IsVisible) ShowSearchResults();
                    }
                }
                if (next.SteamId > 0 && !next.UsesRawg)
                {
                    _ = QueueGenres();
                    _ = QueueStoreTags();
                }
                await Task.Delay(500, token);
            }
        }
        catch (Exception error) when (RawgFailure(error))
        {
            if (!token.IsCancellationRequested)
            {
                if (error is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden })
                    ApplyRawgSource(rejected: true);
                _rawgError = RawgMessage(error);
                Status(_rawgError);
                RawgStatusChanged?.Invoke();
                if (_rawgMode == RawgMode.Disabled) Render();
            }
        }
        finally
        {
            if (_rawgWork == work) _rawgWork = null;
            if (CanFetch && _rawgMode != RawgMode.Fallback && (_rawgError != null || !token.IsCancellationRequested))
            {
                _ = QueueGenres();
                _ = QueueStoreTags();
            }
            if (changed && !_closed && _page is Page.Home or Page.Collections) Render();
        }
    }

    private bool SaveRawg(Game[] entries, RawgMetadata match)
    {
        var previous = entries.Select(game => (Game: game, game.Rawg)).ToArray();
        var failed = _saveFailed;
        foreach (var game in entries) game.Rawg = match;
        if (Save()) return true;
        foreach (var entry in previous) entry.Game.Rawg = entry.Rawg;
        _saveFailed = failed;
        return false;
    }
}
