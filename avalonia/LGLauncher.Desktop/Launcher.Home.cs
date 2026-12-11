using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const int GameTileColumnSpacing = 12;
    private static readonly Thickness HomeLibraryRowMargin = new(0, 4, 0, 10);
    private const double RecentlyPlayedCardWidth = 268;
    private const int RecentlyPlayedArtworkWidth = 640;
    private const int RecentlyPlayedArtworkHeight = 360;
    private const int RecentlyPlayedLogoWidth = 320;
    private const int RecentlyPlayedLogoHeight = 152;
    private readonly HashSet<int> _unavailableShelfBackdrops = [];
    private readonly HashSet<ContextMenu> _homePointerMenus = [];
    private bool _homeMenuFocusScroll;

    private void RenderHome()
    {
        PageTitle.Text = "Home";
        RenderHomeRss();
        var recent = _library.RecentlyPlayed(DateTime.UtcNow).ToArray();
        var collections = _library.Collections.OrderBy(collection => collection.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        if (recent.Length == 0)
        {
            PageBody.Children.Add(Heading("Recently played"));
            PageBody.Children.Add(Label(_library.Games.Any(game => game.LastPlayedUtc.HasValue)
                ? "No games played in this period."
                : "Launch a game to see it here.", muted: true));
        }
        else AddRecentlyPlayedShelf(recent);

        if (collections.Length == 0)
        {
            PageBody.Children.Add(Heading("Collections"));
            PageBody.Children.Add(ActionButton("New collection", () => EditCollection(null)));
        }
        else AddHomeShelf("Collections", "HomeCollectionsRow", collections.Select(CollectionBrowseCard), 200,
            scrollbar: ScrollBarVisibility.Hidden);

        if (_library.Games.Count == 0)
        {
            PageBody.Children.Add(Heading("Library"));
            PageBody.Children.Add(Label("Add a game or set up a library directory to get started.", muted: true));
            PageBody.Children.Add(Actions(ActionButton("Add game", AddFromFile, "primary"),
                ActionButton("Storage settings", () => Navigate(Page.Storage))));
        }
        else
        {
            var title = Heading("Library");
            title.VerticalAlignment = VerticalAlignment.Center;
            PageBody.Children.Add(new Grid
            {
                Name = "HomeLibraryHeader", ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto,*"), ColumnSpacing = 12,
                Children = { title, HomeLibrarySortPicker(), ReadyToPlayToggle() }
            });
            PageBody.Children.Add(new ContentControl
            {
                Name = "HomeLibraryReadyEmpty", Content = Label("No games ready to play.", muted: true)
            });
            PageBody.Children.Add(HomeLibraryGrid());
        }
    }

    private void AddRecentlyPlayedShelf(Game[] games)
    {
        var cards = games.Select(game =>
        {
            var card = new LandscapeGameCard
            {
                Title = game.Title,
                IsArchived = game.Archive != null && !_library.Preferences.HideTileArchiveIndicator,
                LogoVerticalPosition = game.EffectiveRecentLogoPosition,
                Command = new LauncherCommand(() => SelectGame(game)),
                ContextMenu = BuildGameMenu(game, PlacementMode.Pointer, deferActions: true)
            };
            ToolTip.SetTip(card, GameCardTooltip(game));
            if (game.Archive != null) Avalonia.Automation.AutomationProperties.SetHelpText(card, "Archived");
            return card;
        }).ToArray();
        var viewer = AddHomeShelf("Recently played", "RecentlyPlayedRow", cards, RecentlyPlayedCardWidth,
            scrollbar: ScrollBarVisibility.Hidden, fitCardWidth: true);
        var requests = new Dictionary<int, CancellationTokenSource>();
        viewer.ScrollChanged += (_, args) =>
        {
            if (args.Source == viewer) UpdateMedia();
        };
        // The details page hides the Home surface before replacing its visual tree.
        ContentScroll.PropertyChanged += PageVisibilityChanged;
        viewer.DetachedFromVisualTree += (_, _) =>
        {
            ContentScroll.PropertyChanged -= PageVisibilityChanged;
            ReleaseAll();
        };

        void PageVisibilityChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property == IsVisibleProperty && !ContentScroll.IsVisible) ReleaseAll();
        }

        void UpdateMedia()
        {
            if (_closed || !ContentScroll.IsVisible || !viewer.IsEffectivelyVisible || !viewer.IsAttachedToVisualTree())
            {
                ReleaseAll();
                return;
            }
            if (viewer.Viewport.Width <= 0) return;
            var stride = cards[0].Width + GameTileColumnSpacing;
            // Keep one card ready on either side without retaining artwork for the entire library.
            var first = Math.Clamp((int)Math.Floor(viewer.Offset.X / stride) - 1, 0, cards.Length - 1);
            var last = Math.Clamp((int)Math.Ceiling((viewer.Offset.X + viewer.Viewport.Width) / stride), first, cards.Length - 1);
            foreach (var index in requests.Keys.Where(index => index < first || index > last).ToArray())
                Release(index);
            for (var index = first; index <= last; index++)
            {
                if (requests.ContainsKey(index)) continue;
                var request = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
                requests[index] = request;
                var game = games[index];
                _ = LoadRecentlyPlayedMedia(cards[index], game.SteamId, game.CustomArtworkId, game.CustomLogoId, request.Token);
            }
        }

        void ReleaseAll()
        {
            foreach (var index in requests.Keys.ToArray()) Release(index);
        }

        void Release(int index)
        {
            var request = requests[index];
            requests.Remove(index);
            request.Cancel();
            request.Dispose();
            ReleaseRecentlyPlayedMedia(cards[index]);
        }
    }

    private static void ReleaseRecentlyPlayedMedia(LandscapeGameCard card)
    {
        var artwork = card.Artwork as Bitmap;
        var logo = card.Logo as Bitmap;
        card.Artwork = null;
        card.Logo = null;
        artwork?.Dispose();
        logo?.Dispose();
    }

    private async Task LoadRecentlyPlayedMedia(LandscapeGameCard card, int steamId, string? artworkId, string? logoId,
        CancellationToken token, bool profileLogos = false)
    {
        try
        {
            if (profileLogos)
            {
                var hasSteamHeader = await LoadArtwork();
                if (!hasSteamHeader) await LoadLogo();
            }
            else
            {
                await Task.WhenAll(LoadArtwork(), LoadLogo());
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }

        async Task<bool> LoadArtwork()
        {
            var (image, hasSteamHeader) = await LoadRecentlyPlayedArtwork(steamId, artworkId, card.IsArchived,
                RecentlyPlayedArtworkWidth, RecentlyPlayedArtworkHeight, token);
            SetImage(image, picture => card.Artwork = picture);
            return hasSteamHeader;
        }

        async Task LoadLogo()
        {
            if (token.IsCancellationRequested || (!profileLogos && !_library.Preferences.UseGameLogos)) return;
            try
            {
                var image = await Decode(_store.CustomArtworkPath(logoId), RecentlyPlayedLogoWidth, RecentlyPlayedLogoHeight);
                if (image == null && steamId > 0)
                {
                    image = await Task.Run(() => ReadCachedGameLogo(steamId, RecentlyPlayedLogoWidth, RecentlyPlayedLogoHeight), token);
                    if (image == null && !token.IsCancellationRequested && CanFetch && !_unavailableGameLogos.Contains(steamId))
                    {
                        var path = await _steam.GetLogo(steamId, token, refresh: _steam.CachedLogo(steamId) != null);
                        image = await Decode(path, RecentlyPlayedLogoWidth, RecentlyPlayedLogoHeight);
                        if (image == null) _unavailableGameLogos.Add(steamId);
                    }
                }
                if (image != null && card.IsArchived)
                {
                    using var original = image;
                    image = DesaturateArtwork(original, dim: false);
                }
                SetImage(image, picture => card.Logo = picture);
            }
            catch (Exception error) when (IsArtworkError(error)) { }
        }

        Task<Bitmap?> Decode(string? path, int width, int height) => DecodeRecentlyPlayedBitmap(path, width, height, false, token);

        void SetImage(Bitmap? picture, Action<Bitmap> show)
        {
            if (picture == null) return;
            if (_closed || token.IsCancellationRequested) picture.Dispose();
            else show(picture);
        }
    }

    private async Task<(Bitmap? Picture, bool HasSteamHeader)> LoadRecentlyPlayedArtwork(int steamId, string? customArtworkId, bool archived,
        int width, int height, CancellationToken token)
    {
        try
        {
            var custom = _store.CustomArtworkPath(customArtworkId);
            var detail = steamId > 0
                ? Path.Combine(_store.ArtworkDirectory, "backdrops", steamId.ToString(CultureInfo.InvariantCulture) + ".jpg")
                : null;
            var shelf = _steam.CachedShelfBackdrop(steamId);
            var image = await Decode(custom) ?? await Decode(detail) ?? await Decode(shelf);
            if (image == null && steamId > 0 && CanFetch && !_unavailableShelfBackdrops.Contains(steamId))
            {
                var path = await _steam.GetShelfBackdrop(steamId, token, refresh: shelf != null);
                image = await Decode(path);
                if (image == null) _unavailableShelfBackdrops.Add(steamId);
            }
            if (image == null && steamId > 0)
            {
                await EnsureHeader(steamId, token);
                image = await Decode(_steam.CachedArtwork(steamId));
                return (image, image != null);
            }
            return (image, false);
        }
        catch (Exception error) when (IsArtworkError(error)) { return (null, false); }

        Task<Bitmap?> Decode(string? path) => DecodeRecentlyPlayedBitmap(path, width, height, archived, token);
    }

    private static Task<Bitmap?> DecodeRecentlyPlayedBitmap(string? path, int width, int height, bool archived,
        CancellationToken token) =>
        path == null ? Task.FromResult<Bitmap?>(null) :
            Task.Run(() =>
            {
                var picture = File.Exists(path) ? TryReadBitmap(path, width, height) : null;
                if (picture == null || !archived) return picture;
                using (picture) return DesaturateArtwork(picture);
            }, token);

    private ScrollViewer AddHomeShelf(string title, string name, IEnumerable<Control> cards, double cardWidth, Panel? host = null,
        ScrollBarVisibility scrollbar = ScrollBarVisibility.Auto, Control? headerContent = null, bool fitCardWidth = false)
    {
        const int spacing = GameTileColumnSpacing;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, Margin = new Thickness(0, 4, 0, 4) };
        foreach (var card in cards)
        {
            card.Width = cardWidth;
            row.Children.Add(card);
        }
        var viewer = new ScrollViewer
        {
            Name = name, Content = row,
            HorizontalScrollBarVisibility = scrollbar,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var previous = Arrow("Previous", "Scroll " + title + " left", "LG.Icon.ChevronLeft", -1);
        var next = Arrow("Next", "Scroll " + title + " right", "LG.Icon.Chevron", 1);
        var arrows = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, IsVisible = false, Children = { previous, next } };
        headerContent ??= Heading(title);
        headerContent.VerticalAlignment = VerticalAlignment.Center;
        var heading = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), Children = { headerContent, arrows } };
        Grid.SetColumn(arrows, 1);
        if (fitCardWidth)
        {
            var maximumCardWidth = cardWidth;
            viewer.SizeChanged += (_, args) =>
            {
                if (!args.WidthChanged || args.NewSize.Width <= 0) return;
                cardWidth = Math.Min(maximumCardWidth, args.NewSize.Width);
                foreach (var card in row.Children) card.Width = cardWidth;
            };
        }
        viewer.ScrollChanged += (_, args) =>
        {
            if (args.Source != viewer) return;
            var maximum = viewer.Extent.Width - viewer.Viewport.Width;
            arrows.IsVisible = viewer.Viewport.Width > 0 && maximum > .5;
            previous.IsEnabled = viewer.Offset.X > .5;
            next.IsEnabled = viewer.Offset.X < maximum - .5;
        };
        var shelfHost = host ?? PageBody;
        shelfHost.Children.Add(heading);
        shelfHost.Children.Add(viewer);
        return viewer;

        Button Arrow(string suffix, string accessibleName, string icon, int direction)
        {
            var button = new Button
            {
                Name = name + suffix, Classes = { "lg" }, Content = Symbol(icon, 16),
                Width = 30, MinHeight = 30, Padding = new Thickness(0),
            };
            AutomationProperties.SetName(button, accessibleName);
            ToolTip.SetTip(button, accessibleName);
            Click(button, () =>
            {
                var stride = cardWidth + spacing;
                var visibleCards = Math.Max(1, Math.Floor((viewer.Viewport.Width + spacing) / stride));
                SmoothScroll.MoveBy(viewer, new Vector(direction * visibleCards * stride, 0), TimeSpan.FromMilliseconds(220));
            });
            return button;
        }
    }

    private Button HomeLibrarySortPicker()
    {
        var picker = BuildLibrarySortPicker();
        picker.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(picker, 1);
        return picker;
    }

    private ToggleSwitch ReadyToPlayToggle()
    {
        const string label = "Ready to play";
        var prefs = _library.Preferences;
        var toggle = new ToggleSwitch
        {
            IsChecked = prefs.HomeReadyToPlayOnly, OnContent = label, OffContent = label,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left
        };
        AutomationProperties.SetName(toggle, label);
        ToolTip.SetTip(toggle, "Hide archived games and games waiting for download or setup.");
        Grid.SetColumn(toggle, 2);
        toggle.IsCheckedChanged += (_, _) =>
        {
            var requested = toggle.IsChecked == true;
            var previous = prefs.HomeReadyToPlayOnly;
            if (requested != previous && !SavePreference(previous, requested, value => prefs.HomeReadyToPlayOnly = value,
                () => RefreshHomeLibrarySort(fromSidebar: false)))
                toggle.IsChecked = previous;
        };
        return toggle;
    }

    private void RefreshHomeLibrarySort(bool fromSidebar)
    {
        if (PageBody.Children.OfType<ItemsControl>().FirstOrDefault(view => view.Name == "HomeLibraryGrid") is not { } library) return;
        var scroll = ContentScroll.Offset;
        var positions = CanAnimate(library) ? CaptureCardPositions(HomeLibraryTiles(library)) : null;
        PopulateHomeLibrary(library, library.Bounds.Width > 0 ? FittingGameTileColumns(library.Bounds.Width) : GameTileColumns);
        if (fromSidebar && PageBody.Children.OfType<Grid>().FirstOrDefault(grid => grid.Name == "HomeLibraryHeader") is { } header)
            header.Children[1] = HomeLibrarySortPicker();

        // New virtualized rows can temporarily shrink the extent while their portraits are sized.
        if (scroll.Y <= 0 && positions == null) return;
        ContentScroll.UpdateLayout();
        ContentScroll.Offset = scroll;
        if (positions != null)
        {
            ContentScroll.UpdateLayout();
            AnimateCardPositions(HomeLibraryTiles(library), positions);
        }
    }

    private static IEnumerable<Border> HomeLibraryTiles(ItemsControl library) =>
        library.GetVisualDescendants().OfType<HomeLibraryRow>().SelectMany(row => row.Children.OfType<Border>());

    private void PopulateHomeLibrary(ItemsControl library, int columns)
    {
        var games = _library.Preferences.HomeReadyToPlayOnly
            ? _library.Games.Where(game => game.Archive == null && game.SetupTransferId == null)
            : _library.Games;
        var rows = SortedGames(games, _librarySort).Chunk(columns).ToArray();
        library.ItemsSource = rows;
        library.IsVisible = rows.Length > 0;
        if (PageBody.Children.OfType<ContentControl>().FirstOrDefault(label => label.Name == "HomeLibraryReadyEmpty") is { } empty)
            empty.IsVisible = rows.Length == 0;
    }

    private ItemsControl HomeLibraryGrid()
    {
        var columns = GameTileColumns;
        double TileWidth(double width) => (width - (columns - 1) * GameTileColumnSpacing) / columns;
        var library = new ItemsControl
        {
            Name = "HomeLibraryGrid",
            ItemsPanel = new FuncTemplate<Panel>(() => new HomeLibraryPanel((row, width) =>
                GameCard.PortraitHeight(TileWidth(width)) + HomeLibraryRowMargin.Top + HomeLibraryRowMargin.Bottom +
                (row.Any(ShowsTilePlaytime) ? GameCard.PlaytimeCaptionHeight : 0)))
        };
        library.ItemTemplate = new FuncDataTemplate<Game[]>((row, _) =>
        {
            if (row == null) return null;
            var grid = new HomeLibraryRow(TileWidth) { Columns = columns };
            foreach (var game in row)
            {
                var card = BuildGameCard(game);
                if (card.ContextMenu is { } menu) PreserveHomeScrollForPointerMenu(menu);
                // Keep the movement and the card's hover transition on separate transforms.
                var tile = new Border { Child = card, Tag = game };
                tile.DetachedFromVisualTree += (_, _) => CancelMotion(tile);
                grid.Children.Add(tile);
            }
            return grid;
        });
        PopulateHomeLibrary(library, columns);
        library.SizeChanged += (_, args) =>
        {
            if (!args.WidthChanged || args.NewSize.Width <= 0) return;
            var fitting = FittingGameTileColumns(args.NewSize.Width);
            if (columns == fitting) return;
            columns = fitting;
            PopulateHomeLibrary(library, columns);
        };
        return library;
    }

    private void PreserveHomeScrollForPointerMenu(ContextMenu menu)
    {
        menu.Opened += (_, _) =>
        {
            // Avalonia anchors keyboard-invoked context menus below the control, even when the menu's default is Pointer.
            if (menu.Parent is not Popup { Placement: PlacementMode.Pointer } || !_homePointerMenus.Add(menu) ||
                _homePointerMenus.Count != 1) return;
            _homeMenuFocusScroll = ContentScroll.BringIntoViewOnFocusChange;
            ContentScroll.SetCurrentValue(ScrollViewer.BringIntoViewOnFocusChangeProperty, false);
        };
        menu.Closed += (_, _) =>
        {
            // The popup restores focus before Closed. Let it return to the previously focused control without moving Home.
            if (_homePointerMenus.Remove(menu) && _homePointerMenus.Count == 0)
                ContentScroll.SetCurrentValue(ScrollViewer.BringIntoViewOnFocusChangeProperty, _homeMenuFocusScroll);
        };
    }

    private sealed class HomeLibraryRow : UniformGrid
    {
        private readonly Func<double, double> _tileWidth;

        public HomeLibraryRow(Func<double, double> tileWidth)
        {
            _tileWidth = tileWidth;
            ColumnSpacing = GameTileColumnSpacing;
            Margin = HomeLibraryRowMargin;
            // Rounding each cell independently can push the last card past the row.
            UseLayoutRounding = false;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            var width = _tileWidth(availableSize.Width);
            var window = TopLevel.GetTopLevel(this) as Launcher;
            var scale = window?.EffectiveInterfaceScale ?? 1;
            var pixelWidth = width * scale * (window?.RenderScaling ?? 1);
            foreach (Border tile in Children)
            {
                var card = (GameCard)tile.Child!;
                card.SizeArtworkForWidth(width);
                // Reuse the composed tile during scrolling, bounded to the decoded portrait width.
                if (pixelWidth <= PortraitBitmapWidth)
                {
                    if (card.CacheMode is not BitmapCache cache || cache.RenderAtScale != scale)
                        card.CacheMode = new BitmapCache { RenderAtScale = scale };
                }
                else if (card.CacheMode != null) card.CacheMode = null;
            }
            return base.MeasureOverride(availableSize);
        }
    }
}
