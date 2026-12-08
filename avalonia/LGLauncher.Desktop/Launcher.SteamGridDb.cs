using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private static readonly HttpClient SteamGridDbHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private SteamGridDbClient _steamGridDb = new(SteamGridDbHttp);

    private Control BuildSteamGridDbSetting()
    {
        var state = Label("", muted: true);
        RefreshState();
        var configure = ActionButton("Configure", async () =>
        {
            await ConfigureSteamGridDb();
            RefreshState();
        });
        AutomationProperties.SetName(configure, "Configure SteamGridDB");
        var description = Label("Browse community artwork on demand from Manage metadata.", muted: true);
        return SettingsActionRow(new StackPanel { Spacing = 3, Children = { Label("SteamGridDB"), description, state } }, configure);

        void RefreshState() => state.Text = ReadSteamGridDbKey() == null ? "API key required" : "API key saved";
    }

    private string? ReadSteamGridDbKey()
    {
        var blob = _library.Preferences.SteamGridDbKeyBlob;
        if (!OperatingSystem.IsWindows() || String.IsNullOrEmpty(blob)) return null;
        try
        {
            return WindowsProtectedSecret.Unprotect(blob);
        }
        catch (Exception error) when (error is FormatException or IOException or CryptographicException)
        {
            return null;
        }
    }

    private async Task<bool> ConfigureSteamGridDb()
    {
        var key = ModalTextField(null, "SteamGridDB API key");
        key.PasswordChar = '●';
        key.PlaceholderText = ReadSteamGridDbKey() == null ? "Enter API key" : "Enter a replacement API key";
        var dialog = new ModalDialog("Configure SteamGridDB", 500) { MaxWidth = 500, Width = double.NaN, HorizontalAlignment = HorizontalAlignment.Stretch };
        var status = Label("Paste the API key from your SteamGridDB account.", muted: true);
        dialog.Body.Children.Add(status);
        dialog.Body.Children.Add(key);
        dialog.Body.Children.Add(ActionButton("Get an API key", () => _ = OpenProjectPage(SteamGridDbClient.KeyPage, "SteamGridDB"), "quiet"));
        if (!String.IsNullOrEmpty(_library.Preferences.SteamGridDbKeyBlob))
            dialog.Body.Children.Add(ActionButton("Remove saved key", () => SaveKey(null), "quiet"));
        var save = DialogActions(dialog, "Save key", () =>
        {
            var value = key.Text?.Trim();
            if (String.IsNullOrEmpty(value) || value.Length > 512 || value.Any(character => character <= ' ' || character >= '\u007f'))
            {
                status.Text = "Enter a valid SteamGridDB API key.";
                return;
            }
            SaveKey(value);
        });
        save.IsEnabled = false;
        key.TextChanged += (_, _) => save.IsEnabled = !String.IsNullOrWhiteSpace(key.Text);
        dialog.InitialFocus = key;
        return await ShowModal(dialog);

        void SaveKey(string? value)
        {
            var prefs = _library.Preferences;
            var previous = prefs.SteamGridDbKeyBlob;
            var previouslyUnsaved = _saveFailed;
            try
            {
                prefs.SteamGridDbKeyBlob = value == null ? null : WindowsProtectedSecret.Protect(value);
                if (Save())
                {
                    dialog.Close(true);
                    return;
                }
            }
            catch (Exception error) when (error is IOException or CryptographicException)
            {
                status.Text = "Windows could not protect the API key.";
                return;
            }
            prefs.SteamGridDbKeyBlob = previous;
            _saveFailed = previouslyUnsaved;
            status.Text = "The API key could not be saved. Check that your profile is writable.";
        }
    }

    private static string SteamGridDbFileName(SteamGridDbArtwork artwork) =>
        $"SteamGridDB #{artwork.Id}" + (String.IsNullOrWhiteSpace(artwork.Author) ? "" : $" · {artwork.Author}");

    private async Task<SteamGridDbArtwork?> BrowseSteamGridDb(Game game, SteamGridDbKind kind, CancellationToken token)
    {
        var key = ReadSteamGridDbKey();
        if (key == null && await ConfigureSteamGridDb()) key = ReadSteamGridDbKey();
        if (key == null || token.IsCancellationRequested) return null;
        return await ShowSteamGridDbPicker(game, kind, key, token);
    }

    private async Task<SteamGridDbArtwork?> ShowSteamGridDbPicker(Game game, SteamGridDbKind kind, string key, CancellationToken token)
    {
        const int pageSize = 12;
        const double gap = 10;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var thumbnailSlots = new SemaphoreSlim(4);
        CancellationTokenSource? pageWork = null;
        Task thumbnailWork = Task.CompletedTask;
        Task queryWork = Task.CompletedTask;
        var thumbnails = new List<Bitmap>();
        SteamGridDbArtwork[] artwork = [];
        SteamGridDbArtwork? selected = null;
        var page = 0;
        var largest = false;
        var busy = false;

        var message = Label("", muted: true);
        message.IsVisible = false;
        message.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBlock.TextProperty) message.IsVisible = !String.IsNullOrEmpty(message.Text);
        };
        var gameName = Label("", muted: true);
        var grid = new UniformGrid { Name = "SteamGridDbGrid", Columns = 3 };
        var scroll = new ScrollViewer
        {
            Name = "SteamGridDbScroll", Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var body = new Grid
        {
            RowDefinitions = RowDefinitions.Parse("Auto,*"), RowSpacing = 8, Margin = new Thickness(22, 0, 22, 4),
            Children = { message, scroll }
        };
        Grid.SetRow(scroll, 1);
        var search = ModalTextField(game.Title, "SteamGridDB game title");
        var matches = new StackPanel { Spacing = 6 };
        var searchButton = ActionButton("Search titles", null);
        var searchFields = new StackPanel { Spacing = 6, Children = { SettingsActionRow(search, searchButton), matches } };
        var changeGame = ActionButton("Find another game", () =>
        {
            searchFields.IsVisible = !searchFields.IsVisible;
            if (searchFields.IsVisible) search.Focus();
        }, "quiet");
        var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        var header = new StackPanel { Spacing = 7, Children = { gameName, toolbar, searchFields } };
        var previous = ActionButton("Previous", null);
        var next = ActionButton("Next", null);
        var pageLabel = Label("", muted: true);
        pageLabel.VerticalAlignment = VerticalAlignment.Center;
        var pages = new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { previous, pageLabel, next } };
        var kindTitle = kind switch
        {
            SteamGridDbKind.Backdrop => "Backdrop artwork",
            SteamGridDbKind.Portrait => "Portrait artwork",
            _ => "Game logo"
        };
        var dialog = new ModalDialog("SteamGridDB · " + kindTitle, 1040, header, pages, body)
        {
            Name = "SteamGridDbPicker", MaxWidth = 1040, MaxHeight = 760, Width = double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var use = DialogActions(dialog, "Use artwork", () => dialog.Close(true), defaultAction: false);
        var sort = BuildChoicePicker("Sort artwork", new[] { false, true }, false, value => value ? "Largest" : "Top rated", value =>
        {
            largest = value;
            artwork = SteamGridDbClient.OrderArtwork(artwork, largest);
            page = 0;
            ShowPage();
            return true;
        });
        toolbar.Children.Add(sort);
        toolbar.Children.Add(changeGame);
        sort.IsEnabled = false;
        searchButton.Click += (_, _) => RunQuery(FindGames);
        previous.Click += (_, _) => ChangePage(-1);
        next.Click += (_, _) => ChangePage(1);
        var matched = game.SteamId > 0;
        searchFields.IsVisible = !matched;
        dialog.InitialFocus = matched ? sort : search;
        search.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            RunQuery(FindGames);
        };
        grid.KeyDown += (_, args) =>
        {
            if (args.Source is not Button button) return;
            var index = grid.Children.IndexOf(button);
            var target = args.Key switch
            {
                Key.Left => index - 1,
                Key.Right => index + 1,
                Key.Up => index - grid.Columns,
                Key.Down => index + grid.Columns,
                Key.Home => 0,
                Key.End => grid.Children.Count - 1,
                _ => index
            };
            if (target < 0 || target >= grid.Children.Count || target == index) return;
            args.Handled = true;
            grid.Children[target].Focus(NavigationMethod.Directional);
        };
        dialog.Closed += (_, _) => lifetime.Cancel();
        DialogHost.SizeChanged += FitDialog;
        scroll.SizeChanged += (_, _) => FitGrid();
        scroll.PropertyChanged += (_, args) =>
        {
            if (args.Property == ScrollViewer.ViewportProperty) FitGrid();
        };
        FitDialog(null, null);
        ShowPage();
        try
        {
            var result = ShowModal(dialog);
            if (matched)
                RunQuery(() => LoadArtwork(game.SteamId, game.Title, useSteamId: true));
            else
                RunQuery(FindGames);
            return await result ? selected : null;
        }
        finally
        {
            DialogHost.SizeChanged -= FitDialog;
            lifetime.Cancel();
            pageWork?.Cancel();
            await queryWork;
            await thumbnailWork;
            pageWork?.Dispose();
            ClearGrid();
        }

        void FitDialog(object? sender, SizeChangedEventArgs? args)
        {
            var window = DialogHost.Bounds.Size;
            if (window.Width <= 0 || window.Height <= 0) window = MainShell.Bounds.Size;
            dialog.Margin = new Thickness(window.Width < 520 || window.Height < 400 ? 10 : 24);
            dialog.Height = Math.Max(0, Math.Min(dialog.MaxHeight, window.Height - dialog.Margin.Top - dialog.Margin.Bottom));
        }

        void FitGrid()
        {
            var width = scroll.Viewport.Width;
            if (width <= 0) return;
            grid.Columns = width switch { >= 810 => 4, >= 480 => 3, >= 300 => 2, _ => 1 };
            var tileWidth = width / grid.Columns - gap;
            var height = kind == SteamGridDbKind.Portrait ? tileWidth * 1.5 : tileWidth * 0.62;
            var availableHeight = scroll.Viewport.Height - gap;
            if (availableHeight > 0) height = Math.Min(height, availableHeight);
            foreach (var button in grid.Children) button.Height = Math.Max(64, height);
        }

        void RunQuery(Func<Task> action)
        {
            if (!busy && !lifetime.IsCancellationRequested) queryWork = Query(action);
        }

        async Task Query(Func<Task> action)
        {
            busy = true;
            searchButton.IsEnabled = matches.IsEnabled = false;
            message.Text = "Contacting SteamGridDB…";
            try
            {
                await action();
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            catch (OperationCanceledException)
            {
                message.Text = "SteamGridDB did not respond in time. Try again.";
                searchFields.IsVisible = true;
            }
            catch (Exception error) when (IsArtworkError(error))
            {
                message.Text = error is InvalidDataException ? error.Message : "Could not reach SteamGridDB. Try again.";
                searchFields.IsVisible = true;
            }
            finally
            {
                busy = false;
                searchButton.IsEnabled = matches.IsEnabled = true;
            }
        }

        async Task FindGames()
        {
            matches.Children.Clear();
            var title = search.Text?.Trim();
            if (String.IsNullOrWhiteSpace(title))
            {
                message.Text = "Enter a game title to search.";
                return;
            }
            var found = await _steamGridDb.SearchAsync(title, key, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            message.Text = found.Length == 0 ? "No matching SteamGridDB games." : "Choose the matching game.";
            if (found.Length == 0) return;
            matches.Children.Add(BuildChoicePicker("SteamGridDB game", found.Cast<SteamGridDbGame?>().Prepend(null),
                null, match => match?.Name ?? "Choose a game", match =>
                {
                    if (match == null) return false;
                    RunQuery(() => LoadArtwork(match.Id, match.Name, useSteamId: false));
                    return true;
                }));
        }

        async Task LoadArtwork(int id, string title, bool useSteamId)
        {
            use.IsEnabled = false;
            sort.IsEnabled = false;
            artwork = [];
            selected = null;
            page = 0;
            ShowPage();
            var found = await _steamGridDb.ArtworkAsync(kind, id, useSteamId, key, lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            gameName.Text = title;
            artwork = SteamGridDbClient.OrderArtwork(found, largest);
            sort.IsEnabled = artwork.Length > 1;
            selected = artwork.FirstOrDefault();
            message.Text = artwork.Length == 0 ? "No matching artwork. Try another game." : "";
            searchFields.IsVisible = artwork.Length == 0;
            ShowPage();
        }

        void ChangePage(int offset)
        {
            page += offset;
            ShowPage();
        }

        void ClearGrid()
        {
            grid.Children.Clear();
            foreach (var thumbnail in thumbnails) thumbnail.Dispose();
            thumbnails.Clear();
        }

        void ShowPage()
        {
            var priorWork = thumbnailWork;
            var priorPage = pageWork;
            priorPage?.Cancel();
            pageWork = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var pageToken = pageWork.Token;
            ClearGrid();
            scroll.Offset = default;
            var pageCount = (artwork.Length + pageSize - 1) / pageSize;
            pages.IsVisible = pageCount > 1;
            previous.IsEnabled = page > 0;
            next.IsEnabled = page + 1 < pageCount;
            pageLabel.Text = $"{page + 1} / {pageCount}";
            use.IsEnabled = selected != null;
            var loads = new List<Task>();
            foreach (var item in artwork.Skip(page * pageSize).Take(pageSize))
            {
                var name = $"{SteamGridDbFileName(item)} · {item.Width} × {item.Height} · Score {item.Score}";
                var placeholder = Symbol("LG.Icon.Artwork", 25);
                var image = new Image { Stretch = Stretch.Uniform, IsVisible = false };
                var button = ActionButton(name, () => SelectArtwork(item));
                button.Content = new Grid { Children = { placeholder, image } };
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.VerticalContentAlignment = VerticalAlignment.Stretch;
                button.Margin = new Thickness(gap / 2);
                button.Padding = new Thickness(4);
                button.Tag = item.Id;
                ToolTip.SetTip(button, name);
                AutomationProperties.SetName(button, name);
                ApplySelection(button);
                grid.Children.Add(button);
                loads.Add(LoadThumbnail(item, image, placeholder, pageToken));
            }
            FitGrid();
            thumbnailWork = RetirePage(priorWork, priorPage, loads);
        }

        static async Task RetirePage(Task previousWork, CancellationTokenSource? previousPage, List<Task> loads)
        {
            await previousWork;
            previousPage?.Dispose();
            await Task.WhenAll(loads);
        }

        void SelectArtwork(SteamGridDbArtwork item)
        {
            selected = item;
            use.IsEnabled = true;
            foreach (var button in grid.Children.OfType<Button>()) ApplySelection(button);
        }

        void ApplySelection(Button button)
        {
            var active = selected != null && Equals(button.Tag, selected.Id);
            button.Classes.Set("selected", active);
            AutomationProperties.SetHelpText(button, active ? "Selected artwork" : null);
        }

        async Task LoadThumbnail(SteamGridDbArtwork item, Image image, Control placeholder, CancellationToken pageToken)
        {
            try
            {
                await thumbnailSlots.WaitAsync(pageToken);
                try
                {
                    using var bytes = new MemoryStream();
                    await _steamGridDb.CopyImageAsync(item.Thumbnail, bytes, 2 * 1024 * 1024, pageToken);
                    var bitmap = await Task.Run(() =>
                    {
                        bytes.Position = 0;
                        using (var input = new SKManagedStream(bytes, disposeManagedStream: false))
                        using (var codec = SKCodec.Create(input))
                        {
                            var pixels = ReadArtworkDimensions(codec);
                            if ((long)pixels.Width * pixels.Height > 4_000_000) throw new InvalidDataException("Thumbnail is too large.");
                        }
                        bytes.Position = 0;
                        return new Bitmap(bytes);
                    }, pageToken);
                    if (pageToken.IsCancellationRequested)
                    {
                        bitmap.Dispose();
                        return;
                    }
                    thumbnails.Add(bitmap);
                    image.Source = bitmap;
                    image.IsVisible = true;
                    placeholder.IsVisible = false;
                }
                finally
                {
                    thumbnailSlots.Release();
                }
            }
            catch (Exception error) when (error is OperationCanceledException || IsArtworkError(error)) { }
        }
    }
}
