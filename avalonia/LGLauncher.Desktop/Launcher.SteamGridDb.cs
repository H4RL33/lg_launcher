using System.Security.Cryptography;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Primitives.PopupPositioning;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    private string? ReadSteamGridDbKey() => ReadProtectedKey(_library.Preferences.SteamGridDbKeyBlob);

    private static string? ReadProtectedKey(string? blob)
    {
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
        CancellationTokenSource? currentQuery = null;
        Task thumbnailWork = Task.CompletedTask;
        Task queryWork = Task.CompletedTask;
        var thumbnails = new List<Bitmap>();
        SteamGridDbArtwork[] artwork = [];
        SteamGridDbArtwork? selected = null;
        var page = 0;
        var largest = false;
        SteamGridDbGame[] suggestions = [];
        string? suggestedTitle = null;
        string? loadedTitle = null;

        var message = Label("", muted: true);
        message.IsVisible = false;
        message.PropertyChanged += (_, args) =>
        {
            if (args.Property == TextBlock.TextProperty) message.IsVisible = !String.IsNullOrEmpty(message.Text);
        };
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
        search.PlaceholderText = "Find a game on SteamGridDB";
        search.MaxLength = 120;
        var results = new ListBox
        {
            Name = "SteamGridDbGameSuggestions", Classes = { "lg", "lg-search-results", "lg-rule-suggestions" }, MaxHeight = 192,
            ItemTemplate = new FuncDataTemplate<SteamGridDbGame>((item, _) => new TextBlock
            {
                Text = item?.Name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            })
        };
        AutomationProperties.SetName(results, "SteamGridDB game suggestions");
        KeyboardNavigation.SetTabNavigation(results, KeyboardNavigationMode.None);
        var frame = new Border { Classes = { "lg-search-frame" }, Child = results };
        var dropdown = new Grid { Classes = { "lg-search-dropdown" }, Height = 0, Children = { frame } };
        var popup = new Popup
        {
            Name = "SteamGridDbTitleSuggestions", PlacementTarget = this, Placement = PlacementMode.BottomEdgeAlignedLeft,
            VerticalOffset = 4, ShouldUseOverlayLayer = true, IsLightDismissEnabled = true, OverlayDismissEventPassThrough = true,
            PlacementConstraintAdjustment = PopupPositionerConstraintAdjustment.FlipY | PopupPositionerConstraintAdjustment.SlideX,
            Child = new LayoutTransformControl
            {
                Child = dropdown, LayoutTransform = new ScaleTransform(EffectiveInterfaceScale, EffectiveInterfaceScale)
            }
        };
        var searchFields = new StackPanel { Children = { search, popup } };
        var toolbar = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        var header = new StackPanel { Spacing = 8, Children = { searchFields, toolbar } };
        var previous = ActionButton("Previous", null);
        var next = ActionButton("Next", null);
        var pageLabel = Label("", muted: true);
        pageLabel.VerticalAlignment = VerticalAlignment.Center;
        var pages = new WrapPanel { ItemSpacing = 6, LineSpacing = 4, Children = { previous, pageLabel, next } };
        var kindTitle = kind switch
        {
            SteamGridDbKind.Backdrop => "Backdrop artwork",
            SteamGridDbKind.Portrait => "Portrait artwork",
            SteamGridDbKind.Icon => "Game icon",
            _ => "Game logo"
        };
        var dialog = new ModalDialog("SteamGridDB · " + kindTitle, 1040, header, pages, body)
        {
            Name = "SteamGridDbPicker", MaxWidth = 1040, MaxHeight = 760, Width = double.NaN,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var use = DialogActions(dialog, kind == SteamGridDbKind.Icon ? "Use icon" : "Use artwork", () => dialog.Close(true), defaultAction: false);
        var sort = BuildChoicePicker("Sort artwork", new[] { false, true }, false, value => value ? "Largest" : "Top rated", value =>
        {
            largest = value;
            artwork = SteamGridDbClient.OrderArtwork(artwork, largest);
            page = 0;
            ShowPage();
            return true;
        });
        toolbar.Children.Add(sort);
        sort.IsEnabled = false;
        previous.Click += (_, _) => ChangePage(-1);
        next.Click += (_, _) => ChangePage(1);
        var matched = game.SteamId > 0;
        dialog.InitialFocus = matched ? sort : search;
        search.TextChanged += (_, _) =>
        {
            if (!search.IsFocused || String.Equals(search.Text, loadedTitle, StringComparison.Ordinal))
                return;
            loadedTitle = null;
            suggestedTitle = null;
            popup.IsOpen = false;
            ResetArtwork();
            RunQuery(queryToken => FindGames(showResults: true, delay: true, queryToken));
        };
        search.GotFocus += (_, _) => { if (loadedTitle == null) ShowSuggestions(); };
        search.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!search.IsFocused && !results.IsKeyboardFocusWithin) popup.IsOpen = false;
        });
        search.LayoutUpdated += (_, _) => { if (popup.IsOpen) PositionSuggestions(); };
        search.PointerPressed += (_, _) => ShowSuggestions();
        popup.Closed += (_, _) => dropdown.Classes.Remove("lg-motion");
        search.AddHandler(KeyDownEvent, HandleSuggestionsKey, RoutingStrategies.Tunnel);
        results.AddHandler(KeyDownEvent, HandleSuggestionsKey, RoutingStrategies.Tunnel);
        results.Tapped += (_, args) =>
        {
            if ((args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.Content is SteamGridDbGame item)
                ChooseGame(item);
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
                RunQuery(queryToken => LoadArtwork(game.SteamId, useSteamId: true, queryToken));
            else
                RunQuery(queryToken => FindGames(showResults: true, delay: false, queryToken));
            return await result ? selected : null;
        }
        finally
        {
            DialogHost.SizeChanged -= FitDialog;
            popup.IsOpen = false;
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
            var height = kind switch
            {
                SteamGridDbKind.Portrait => tileWidth * 1.5,
                SteamGridDbKind.Icon => tileWidth,
                _ => tileWidth * 0.62
            };
            var availableHeight = scroll.Viewport.Height - gap;
            if (availableHeight > 0) height = Math.Min(height, availableHeight);
            foreach (var button in grid.Children) button.Height = Math.Max(64, height);
        }

        void RunQuery(Func<CancellationToken, Task> action)
        {
            if (lifetime.IsCancellationRequested) return;
            currentQuery?.Cancel();
            var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            currentQuery = request;
            var work = Query(action, request);
            queryWork = queryWork.IsCompletedSuccessfully ? work : Task.WhenAll(queryWork, work);
        }

        async Task Query(Func<CancellationToken, Task> action, CancellationTokenSource request)
        {
            try
            {
                await action(request.Token);
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (OperationCanceledException)
            {
                message.Text = "SteamGridDB did not respond in time. Try again.";
            }
            catch (Exception error) when (IsArtworkError(error))
            {
                message.Text = error is InvalidDataException ? error.Message : "Could not reach SteamGridDB. Try again.";
            }
            finally
            {
                if (ReferenceEquals(currentQuery, request)) currentQuery = null;
                request.Dispose();
            }
        }

        async Task FindGames(bool showResults, bool delay, CancellationToken queryToken)
        {
            var title = search.Text?.Trim();
            if (title is not { Length: >= 2 })
            {
                message.Text = "Type at least two characters to find a game.";
                return;
            }
            if (delay) await Task.Delay(260, queryToken);
            message.Text = "Searching SteamGridDB…";
            var terms = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var found = Rank(await _steamGridDb.SearchAsync(title, key, queryToken));
            if (found.Length == 0 && terms[0].Length >= 5)
            {
                var prefix = terms[0][..Math.Max(3, terms[0].Length / 2)];
                found = Rank(await _steamGridDb.SearchAsync(prefix, key, queryToken));
            }
            queryToken.ThrowIfCancellationRequested();
            suggestedTitle = title;
            suggestions = found;
            if (found.FirstOrDefault() is { } first && first.Name.Equals(title, StringComparison.OrdinalIgnoreCase))
            {
                loadedTitle = search.Text;
                await LoadArtwork(first.Id, useSteamId: false, queryToken);
                return;
            }
            message.Text = found.Length == 0 ? "No matching SteamGridDB games." : "Choose a game from the suggestions.";
            if (showResults) ShowSuggestions();

            SteamGridDbGame[] Rank(SteamGridDbGame[] matches) => matches
                .Select(item => (Item: item, Score: CollectionSearchScore(item.Name, terms)))
                .Where(match => match.Score.HasValue)
                .OrderBy(match => match.Item.Name.Equals(title, StringComparison.OrdinalIgnoreCase) ? 0
                    : match.Item.Name.StartsWith(title, StringComparison.OrdinalIgnoreCase) ? 1 : 2)
                .ThenBy(match => match.Score).ThenBy(match => Math.Abs(match.Item.Name.Length - title.Length))
                .Select(match => match.Item).Take(12).ToArray();
        }

        void ShowSuggestions()
        {
            if (!search.IsFocused || suggestions.Length == 0 ||
                !String.Equals(search.Text?.Trim(), suggestedTitle, StringComparison.Ordinal))
                return;
            results.ItemsSource = suggestions;
            results.SelectedIndex = Math.Max(-1, Array.FindIndex(suggestions, item =>
                item.Name.Equals(suggestedTitle, StringComparison.OrdinalIgnoreCase)));
            PositionSuggestions();
            popup.IsOpen = true;
            dropdown.Classes.Set("lg-motion", _motion);
            ResizeSearchResults(dropdown, frame, results, suggestions.Length);
        }

        void PositionSuggestions()
        {
            if (search.TranslatePoint(default, this) is not { } start ||
                search.TranslatePoint(new Point(search.Bounds.Width, search.Bounds.Height), this) is not { } end) return;
            dropdown.Width = search.Bounds.Width;
            popup.PlacementRect = new Rect(start, end);
        }

        void ChooseGame(SteamGridDbGame item)
        {
            loadedTitle = item.Name;
            search.Text = item.Name;
            search.CaretIndex = item.Name.Length;
            search.Focus();
            popup.IsOpen = false;
            RunQuery(queryToken => LoadArtwork(item.Id, useSteamId: false, queryToken));
        }

        void HandleSuggestionsKey(object? sender, KeyEventArgs args)
        {
            if (args.KeyModifiers != KeyModifiers.None) return;
            if (args.Key is Key.Down or Key.Up)
            {
                if (!popup.IsOpen) ShowSuggestions();
                if (!popup.IsOpen) return;
                var index = results.SelectedIndex + (args.Key == Key.Down ? 1 : -1);
                results.SelectedIndex = Math.Clamp(index, 0, results.ItemCount - 1);
                results.ScrollIntoView(results.SelectedIndex);
            }
            else if (popup.IsOpen && args.Key == Key.Escape)
            {
                popup.IsOpen = false;
            }
            else if (popup.IsOpen && args.Key == Key.Enter && (results.SelectedItem ?? results.Items[0]) is SteamGridDbGame item)
            {
                ChooseGame(item);
            }
            else if (!popup.IsOpen && args.Key == Key.Enter)
            {
                RunQuery(queryToken => FindGames(showResults: true, delay: false, queryToken));
            }
            else return;
            args.Handled = true;
        }

        async Task LoadArtwork(int id, bool useSteamId, CancellationToken queryToken)
        {
            ResetArtwork();
            message.Text = "Loading artwork…";
            var found = await _steamGridDb.ArtworkAsync(kind, id, useSteamId, key, queryToken);
            queryToken.ThrowIfCancellationRequested();
            artwork = SteamGridDbClient.OrderArtwork(found, largest);
            sort.IsEnabled = artwork.Length > 1;
            selected = artwork.FirstOrDefault();
            message.Text = artwork.Length == 0 ? "No matching artwork. Try another game." : "";
            ShowPage();
        }

        void ResetArtwork()
        {
            sort.IsEnabled = false;
            artwork = [];
            selected = null;
            page = 0;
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
