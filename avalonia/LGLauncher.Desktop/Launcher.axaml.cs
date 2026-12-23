using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher : Window
{
    private enum Page
    {
        Home, Web, Collections, Discoveries, Rss, RssArticle, Settings, Appearance, Widgets, Behaviour, RssSettings,
        LibrarySettings, Storage, BrowserSettings, TransferSettings, FileViewerSettings, SocialSettings, Mods, About, Game,
        CommunityHub, CommunityPost, CommunityProfile
    }

    private readonly LibraryStore _store;
    private readonly Library _library;
    private readonly SteamCatalog _steam;
    private readonly GameSessions _sessions = new();
    private readonly HashSet<string> _playing = [];
    private readonly HashSet<Game> _pendingMatches = [];
    private readonly HashSet<Game> _matching = [];
    private readonly Dictionary<Game, LibraryEntry> _entries = [];
    private readonly FontFamily _defaultFont;
    private readonly double _defaultFontSize;
    private readonly Size _unscaledWindowMinimum;
    private readonly bool _verification = Program.VerificationMode != null;
    private LibraryEntry[] _shownEntries = [];
    private LibraryEntry[] _shownArchivedEntries = [];
    private SidebarCollection[] _shownCollections = [];
    private List<Discovery> _discoveries = [];
    private Dictionary<string, LibraryWatcher>? _watcher;
    private CancellationTokenSource? _scan;
    private CancellationTokenSource _background = new();
    private Page _page;
    private Game? _game;
    private GameCollection? _collection;
    private bool _updatingSidebar;
    private bool _ready;
    private bool _closed;
    private bool _allowClose;
    private bool _confirmingClose;
    private bool _saveFailed;
    private bool _rescan;
    private string? _lastStatusMessage;
    private int _offset;
    private int _sort;
    private int _librarySort;
    private int _collectionsSort;
    private int _archivedSort;
    private UniformGrid? _cardGrid;

    public Launcher(LibraryStore store, Library library)
    {
        InitializeComponent();
        DialogHost.Underlay = ShellSurface;
        WindowTitle.Text = Title = $"Loosey Launcher {UpdateFeed.ReleaseTag(UpdateFeed.CurrentVersion)}";
        _store = store;
        _library = library;
        ApplyRawgSource();
        _steam = new SteamCatalog(store.ArtworkDirectory, CanDecodeSteamArtwork);
        _artworkOptimizer = new ArtworkOptimizer(store.ArtworkDirectory, _steam.ArtworkPublishLock);
        _assetCleanup = new GameAssetCleanup(store, _artworkOptimizer);
        if (Program.VerificationMode != "--verify-existing" &&
            File.Exists(Path.Combine(Path.GetDirectoryName(store.ArtworkDirectory)!, "library.json")))
            _ = _assetCleanup.Saved(library);
        _artworkOptimizer.Replaced += OnDepthSourceChanged;
        _steam.ArtworkPublished += OnFetchedArtwork;
        _rssReader = new RssReader(Program.DataDirectory);
        _notifications = new LauncherNotifications(Path.Combine(Program.DataDirectory, "notifications.json"));
        _rssTimer.Tick += (_, _) =>
        {
            if (!_rssRefreshing) RequestRssRefresh();
        };
        _defaultFont = FontFamily;
        _defaultFontSize = FontSize;
        _unscaledWindowMinimum = new Size(MinWidth, MinHeight);
        ApplyMotionPreference();
        SmoothScroll.EnableWheel(this);
        ApplyInterfaceScale();
        ApplyTranslucency();
        ApplyColourway();
        ApplyWidgetTheme();
        using var icon = typeof(Launcher).Assembly.GetManifestResourceStream("LGLauncher.Icon.ico");
        if (icon != null) Icon = new WindowIcon(icon);
        ArtworkHost.Content = _artwork;
        InitializeArtwork();
        if (OperatingSystem.IsWindows())
        {
            WindowsDesktop.UseCompositorFrame(this, DragBar.Height * EffectiveInterfaceScale);
            DragBar.IsVisible = true;
            Opened += (_, _) => WindowsDesktop.ApplySystemCorners(this);
        }
        Click(MinimizeWindow, () => WindowState = WindowState.Minimized);
        Click(MaximizeWindow, () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
        Click(CloseWindow, Close);
        InitializeSocialWidget();
        InitializeSocialPresence();
        InitializeSocialGameDetails();
        PropertyChanged += (_, args) =>
        {
            if (args.Property != WindowStateProperty) return;
            UpdateThemeMusic();
            var maximized = WindowState == WindowState.Maximized;
            MaximizeGlyph.Data = (Geometry?)this.FindResource(maximized ? "LG.Icon.Restore" : "LG.Icon.Maximize");
            var verb = maximized ? "Restore" : "Maximize";
            ToolTip.SetTip(MaximizeWindow, verb);
            AutomationProperties.SetName(MaximizeWindow, verb);
        };
        Click(HomeNav, () => Navigate(Page.Home));
        Click(CollectionsNav, () => Navigate(Page.Collections));
        var collectionsIcon = Symbol("LG.Icon.Library", 19);
        collectionsIcon.Data = LucideIconCatalog.Find("grid-2x2")?.Geometry ?? collectionsIcon.Data;
        CollectionsNavIcon.Content = collectionsIcon;
        var webIcon = Symbol("LG.Icon.ExternalLink", 19);
        webIcon.Data = LucideIconCatalog.Find("globe")?.Geometry ?? webIcon.Data;
        WebNavIcon.Content = webIcon;
        Click(WebNav, () => Navigate(Page.Web));
        DialogHost.PropertyChanged += (_, args) =>
        {
            if (args.Property == IsVisibleProperty) UpdateWebBrowserVisibility();
        };
        Click(RssNav, () => Navigate(Page.Rss));
        Click(OpenReviews, () => Navigate(Page.Discoveries));
        InitializeFooterFlyout();
        InitializeOperations();
        InitializeNotifications();
        Click(SettingsNav, () => Navigate(Page.Settings));
        Click(GameModsButton, () => { if (_game is { } game) _ = ShowGameMods(game); });
        Click(RequestModButton, () => OpenModNotes(ModRequestPage));
        Click(SupportButton, OpenSupportPage);
        Click(AddGame, () => EditGame(new Game { Title = "", Path = "" }, true));
        Click(AddCollection, () => _ = ChooseCollectionType());
        Click(UpdateAction, () =>
        {
            if (_updateInstall != null) _updateInstall.Cancel();
            else _ = InstallUpdate(false);
        });
        Click(PlayGame, () =>
        {
            if (_game?.Archive != null) _ = ManageGameArchive(_game);
            else if (_game?.SetupTransferId != null) EditGame(_game, false);
            else Launch(_game);
        });
        InitializeTitleAudio();
        Click(GameOptions, () => { if (_game != null) GameMenu(GameOptions, _game); });
        Click(RefreshSteamButton, () => { if (_game != null) _ = RefreshGameFromSteam(_game); });
        if (!_verification && StartsMinimised) WindowState = WindowState.Minimized;
        LibraryGames.SelectionChanged += (_, _) =>
        {
            if (!_updatingSidebar && LibraryGames.SelectedItem is LibraryEntry item) SelectGame(item.Game);
        };
        ArchivedGames.SelectionChanged += (_, _) =>
        {
            if (!_updatingSidebar && ArchivedGames.SelectedItem is LibraryEntry item) SelectGame(item.Game);
        };
        LibraryCollections.SelectionChanged += (_, _) =>
        {
            if (!_updatingSidebar && LibraryCollections.SelectedItem is SidebarCollection item) Navigate(Page.Collections, item.Collection);
        };
        LibraryGames.DoubleTapped += (_, args) =>
        {
            if ((args.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { Content: LibraryEntry item })
                Launch(item.Game);
        };
        InitializeSearch();
        InitializeSidebarSections();
        _archiveRecoveryPending = GameArchiveTransaction.HasPending(ArchiveProfile);
        RefreshManagedGameStatus();
        RestoreQbittorrentTransfers();
        AddHandler(KeyDownEvent, HandleKeys, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, HandleNavigationPointer, RoutingStrategies.Tunnel);
        Opened += async (_, _) =>
        {
            if (_verification || _ready) return;
            var acceptedBeforeStartup = _library.UsageNoticeAccepted;
            if (!await ShowFirstUsagePrompts())
            {
                _allowClose = true;
                Close();
                return;
            }
            if (_closed) return;
            _ready = true;
            await RecoverGameArchive();
            if (_closed) return;
            if (_library.Preferences.StartMinimised) WindowState = WindowState.Minimized;
            // A minimised launch skips the splash and can wait for a slow library scan.
            var updateMessage = StartsMinimised && Program.IsUpdateRestart ? Program.CompleteUpdateRestart() : null;
            if (!_startupComplete) await InitializeStartup(null);
            else if (!acceptedBeforeStartup) { StartWatcher(); Scan(); }
            if (_closed) return;
            if (ConfiguredSocialService() is { } endpoint) RestoreSocialSession(endpoint);
            Render();
            RecoverPendingModsOnStartup();
            StartModCatalogRefresh();
            if ((updateMessage ?? Program.CompleteUpdateRestart()) is { } message) Status(message);
            _missingExecutableCheckPending = true;
            TryReviewMissingExecutables();
            _localQbittorrentStartupPending = true;
            _ = TryOfferLocalQbittorrentStart();
            TryAutomaticUpdate();
            AnimateView(MainShell, fadeOnly: true);
            QueueSteamMetadata();
            UpdateArtworkOptimization();
            RestartRssTimer();
            RequestRssRefresh();
        };
        Activated += (_, _) =>
        {
            if (!_verification) ApplyMotionPreference();
            if (_ready && _library.GameFolders.Any(path => _watcher?.ContainsKey(path) != true && Directory.Exists(path)))
                RescanLibraryFolder();
            if (_ready && !_modFileOperation) _ = RefreshSelectedModStatus();
            TryReviewMissingExecutables();
            _ = TryOfferLocalQbittorrentStart();
            TryShowContributionReminder();
            UpdateThemeMusic();
        };
        PropertyChanged += (_, args) =>
        {
            if (args.Property == WindowStateProperty)
            {
                TryReviewMissingExecutables();
                _ = TryOfferLocalQbittorrentStart();
            }
        };
        Closing += HandleClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            UpdateArtworkOptimization();
            if (!_saveFailed) FlushPendingSteamGenres();
            DisposeWebTransfers();
            DisposeWebBrowser();
            DialogHost.CloseAll();
            SetSocialSession(null, remember: false);
            _socialAccounts?.Dispose();
            _searchDelay.Stop();
            _rssTimer.Stop();
            _modCatalogTimer.Stop();
            _scan?.Cancel();
            _background.Cancel();
            _background.Dispose();
            _updateInstall?.Cancel();
            _modLifetime.Cancel();
            StopWatchers();
            StopStorageWatches();
            CancelMotion();
            _tray?.Dispose();
            _windowsNotifications?.Dispose();
            StopCaptureTracking();
            _sessions.Dispose();
            StopThemeMusic();
            DisposeGameLogos();
            DisposeImages();
        };
        _sessions.Ended += (id, _) =>
        {
            var endedUtc = DateTime.UtcNow;
            Dispatcher.UIThread.Post(() => EndSession(id, endedUtc));
        };
        Render();
    }

    private static void Click(Button button, Action action) => button.Click += (_, _) => action();

    private void HandleKeys(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && _archiveQueueDragActive) return;
        if (args.Key == Key.Escape && _footerPopup.IsOpen && !_footerFlyoutClosing) { CloseFooterFlyout(); args.Handled = true; return; }
        if (_updateHandoff) { args.Handled = true; return; }
        if (DialogHost.HasModal || _stoppingWebTransfers) return;
        if (_page == Page.CommunityHub && args.Key == Key.F5 && args.KeyModifiers == KeyModifiers.None)
        {
            _refreshCommunityHub?.Invoke();
            args.Handled = true;
            return;
        }
        if (args.Key is Key.BrowserBack or Key.BrowserForward)
        {
            MoveInHistory(args.Key == Key.BrowserBack ? -1 : 1);
            args.Handled = true;
            return;
        }
        if (HandleArtworkKey(args.Key)) { args.Handled = true; return; }
        if (args.KeyModifiers == KeyModifiers.None && HandleSearchKey(args.Key)) { args.Handled = true; return; }
        if (HandleWebKey(args))
        {
            args.Handled = true;
            return;
        }
        if (args.KeyModifiers != KeyModifiers.Control) return;
        switch (args.Key)
        {
            case Key.F: (_page == Page.Appearance ? (Control?)_fontPicker : SearchBox)?.Focus(); break;
            case Key.O: AddFromFile(); break;
            default: return;
        }
        args.Handled = true;
    }

    private void Render()
    {
        RenderSidebar();
        GameCount.Text = _library.Games.Count == 1 ? "1 game in library" : _library.Games.Count + " games in library";
        RefreshDiscoveryIndicators();
        HomeNav.Classes.Set("selected", _page == Page.Home);
        CollectionsNav.Classes.Set("selected", _page == Page.Collections);
        var webPage = _page == Page.Web;
        WebNav.Classes.Set("selected", webPage);
        if (!webPage && WebWorkspaceHost.IsVisible) ClearWebFileSelection();
        WebWorkspaceHost.IsVisible = webPage;
        UpdateWebBrowserVisibility();
        var settingsPage = _page is Page.Settings or Page.Appearance or Page.Widgets or Page.Behaviour or Page.RssSettings or
            Page.Storage or Page.LibrarySettings or Page.BrowserSettings or Page.TransferSettings or Page.FileViewerSettings or
            Page.SocialSettings or Page.Mods or Page.About;
        RssNav.Classes.Set("selected", _page is Page.Rss or Page.RssArticle);
        SettingsNav.Classes.Set("selected", settingsPage);
        SearchSurface.IsVisible = !webPage && !settingsPage && !_editingArtwork && _page != Page.RssArticle && !IsCommunityPage;
        var returningToMods = _page == Page.Mods && Details.IsVisible;
        Details.IsVisible = _page == Page.Game;
        UpdateThemeMusic();
        ContentScroll.IsVisible = !Details.IsVisible && !webPage;
        RequestModButton.IsVisible = ModRequestScope.IsVisible = _page == Page.Mods;
        if (_page != Page.CommunityProfile)
        {
            ProfilePageHeader.IsVisible = false;
            PageTitle.IsVisible = true;
        }
        if (_page != Page.CommunityHub) CommunityCreateButton.IsVisible = false;
        CommunityPostBackHost.IsVisible = false;
        CommunityPostBackHost.Content = null;
        ApplyArtworkAccent();
        RefreshArtworkGlass();
        if (SearchDropdown.IsVisible) ShowSearchResults();
        if (Details.IsVisible)
        {
            _cardGrid = null;
            if (_game != null) RenderDetails(_game);
            return;
        }
        ClearSocialGameDetails();
        ClearGameLogo();
        if (webPage)
        {
            _cardGrid = null;
            PageBody.Children.Clear();
            RenderWebWorkspace();
            return;
        }
        var settingsTitle = _page switch
        {
            Page.Settings => "Settings",
            Page.Appearance => "Appearance",
            Page.Widgets => "Widget Customisation",
            Page.Behaviour => "App Behaviour",
            Page.RssSettings => "RSS settings",
            Page.BrowserSettings => "Browser",
            Page.TransferSettings => "Transfer Manager",
            Page.FileViewerSettings => "File Viewer",
            Page.SocialSettings => "Social",
            Page.Storage => "Storage",
            Page.LibrarySettings => "Library settings",
            Page.Mods => "Mods",
            Page.About => "About",
            _ => null
        };
        if (settingsTitle != null && PageTitle.Text == settingsTitle && PageBody.Children.Count > 0)
        {
            if (returningToMods) RefreshModsSettings();
            return;
        }
        PageTitle.Classes.Set("full-width", settingsPage || _page == Page.RssArticle || IsCommunityPage);
        _cardGrid = null;
        SmoothScroll.Cancel(ContentScroll);
        PageBody.Children.Clear();
        switch (_page)
        {
            case Page.Home: RenderHome(); break;
            case Page.Collections: RenderCollections(); break;
            case Page.Discoveries: RenderDiscoveries(); break;
            case Page.Rss: RenderRss(); break;
            case Page.RssArticle: RenderRssArticle(); break;
            case Page.CommunityHub:
            case Page.CommunityPost:
            case Page.CommunityProfile:
                RenderCommunityPage();
                break;
            case Page.Settings:
                PageTitle.Text = "Settings";
                PageBody.Children.Add(SettingsRow("Appearance", "LG.Icon.Palette", Page.Appearance));
                PageBody.Children.Add(SettingsRow("App Behaviour", "LG.Icon.Controls", Page.Behaviour));
                PageBody.Children.Add(SettingsRow("Library", "LG.Icon.Library", Page.LibrarySettings));
                var storageIcon = new SymbolIcon { Data = LucideIconCatalog.Find("hard-drive")?.Geometry, Width = 19, Height = 19 };
                PageBody.Children.Add(SettingsRow("Storage", storageIcon, () => Navigate(Page.Storage)));
                PageBody.Children.Add(SettingsRow("RSS", "LG.Icon.Rss", Page.RssSettings));
                var browserIcon = Symbol("LG.Icon.ExternalLink", 19);
                browserIcon.Data = LucideIconCatalog.Find("globe")?.Geometry ?? browserIcon.Data;
                PageBody.Children.Add(SettingsRow("Browser", browserIcon, () => Navigate(Page.BrowserSettings)));
                PageBody.Children.Add(SettingsRow("Transfer Manager", "LG.Icon.Download", Page.TransferSettings));
                PageBody.Children.Add(SettingsRow("File Viewer", "LG.Icon.FolderOpen", Page.FileViewerSettings));
                var socialIcon = Symbol("LG.Icon.Library", 19);
                socialIcon.Data = LucideIconCatalog.Find("users-round")?.Geometry ?? socialIcon.Data;
                PageBody.Children.Add(SettingsRow("Social", socialIcon, () => Navigate(Page.SocialSettings)));
                if (OperatingSystem.IsWindows()) PageBody.Children.Add(SettingsRow("Mods", "LG.Icon.Wrench", Page.Mods));
                PageBody.Children.Add(SettingsRow("About", "LG.Icon.Info", Page.About));
                break;
            case Page.Appearance:
                PageTitle.Text = "Appearance";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildAppearance());
                break;
            case Page.Widgets:
                PageTitle.Text = "Widget Customisation";
                PageBody.Children.Add(SettingsBack(Page.Appearance, "Appearance"));
                PageBody.Children.Add(BuildWidgetSettings());
                break;
            case Page.Behaviour:
                PageTitle.Text = "App Behaviour";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildBehaviour());
                break;
            case Page.RssSettings:
                PageTitle.Text = "RSS settings";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildRssSettings());
                break;
            case Page.SocialSettings:
                PageTitle.Text = "Social";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildSocialSettings());
                break;
            case Page.Storage:
                PageTitle.Text = "Storage";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildStorage());
                break;
            case Page.LibrarySettings:
                PageTitle.Text = "Library settings";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildLibrarySettings());
                break;
            case Page.BrowserSettings:
            case Page.TransferSettings:
            case Page.FileViewerSettings:
                PageTitle.Text = settingsTitle;
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(_page == Page.BrowserSettings ? BuildBrowserSettings() :
                    _page == Page.TransferSettings ? BuildTransferSettings() : BuildFileViewerSettings());
                break;
            case Page.Mods:
                PageTitle.Text = "Mods";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildMods());
                break;
            case Page.About:
                PageTitle.Text = "About";
                PageBody.Children.Add(SettingsBack());
                PageBody.Children.Add(BuildAbout());
                break;
        }
    }

    private sealed record SidebarCollection(GameCollection Collection, string Title, Geometry? Icon);

    private void RenderSidebar()
    {
        var rows = SortedGames(_library.Games.Where(game => game.Archive == null), _librarySort).Select(GetEntry).ToArray();
        var archived = SortedGames(_library.Games.Where(game => game.Archive != null), _archivedSort).Select(GetEntry).ToArray();
        var collections = SortedCollections()
            .Select(collection => new SidebarCollection(collection, collection.Name, CollectionSidebarIcon(collection))).ToArray();
        _updatingSidebar = true;
        if (!_shownEntries.SequenceEqual(rows)) LibraryGames.ItemsSource = _shownEntries = rows;
        if (!_shownCollections.SequenceEqual(collections)) LibraryCollections.ItemsSource = _shownCollections = collections;
        if (!_shownArchivedEntries.SequenceEqual(archived)) ArchivedGames.ItemsSource = _shownArchivedEntries = archived;
        LibraryGames.SelectedItem = _page == Page.Game ? _shownEntries.FirstOrDefault(entry => entry.Game == _game) : null;
        ArchivedGames.SelectedItem = _page == Page.Game ? _shownArchivedEntries.FirstOrDefault(entry => entry.Game == _game) : null;
        LibraryCollections.SelectedItem = _page == Page.Collections ? _shownCollections.FirstOrDefault(entry => entry.Collection == _collection) : null;
        _updatingSidebar = false;

        SettleSidebarSection(LibrarySectionClip, LibrarySection);
        SettleSidebarSection(CollectionsSectionClip, CollectionsSection);
        SettleSidebarSection(ArchivedSectionClip, ArchivedSection);
        LibraryEmpty.IsVisible = rows.Length == 0;
        CollectionsEmpty.IsVisible = collections.Length == 0;
        ArchivedEmpty.IsVisible = archived.Length == 0;
        RefreshVisibleIcons();
    }

    private void RenderCollections()
    {
        PageTitle.Text = _collection?.Name ?? "Collections";
        if (_collection == null)
        {
            RenderCollectionCards();
            return;
        }
        var current = _collection;
        var sort = BuildChoicePicker("Sort collection", GameSortChoices(), _sort,
            index => GameSortLabels[index], index => SortCollection(current, index));
        PageBody.Children.Add(Actions(ActionButton("All collections", () => Navigate(Page.Collections), "quiet"), sort,
            ActionButton(current.IsDynamic ? "Edit rules" : "Rename", () => EditCollection(current)), ActionButton("Delete", () => DeleteCollection(current), "quiet")));
        if (current.IsDynamic) PageBody.Children.Add(Label(DescribeCollectionRules(current), muted: true));
        var members = SortedGames(_library.Games.Where(current.Includes), _sort).ToArray();
        if (members.Length == 0) PageBody.Children.Add(Section("No games to show", Label(
            current.IsDynamic ? "Games appear here when they match these rules." : "Use Add to collection from a game's menu to add it here.", muted: true)));
        else RenderCards(members);
    }

    private bool SortCollection(GameCollection collection, int sort)
    {
        if (_page != Page.Collections || _collection != collection) return false;
        return ReorderCards(() => _sort = sort);
    }

    private bool ReorderCards(Action applySort)
    {
        var previousPositions = _cardGrid is { } previous && CanAnimate(previous)
            ? CaptureCardPositions(previous.Children)
            : null;
        applySort();
        _offset = 0;
        Render();
        if (previousPositions == null || _cardGrid is not { } reordered) return true;

        UpdateLayout();
        AnimateCardPositions(reordered.Children, previousPositions);
        return true;
    }

    private Dictionary<object, Point?> CaptureCardPositions(IEnumerable<Control> tiles) =>
        tiles.Where(tile => tile.Tag != null).ToDictionary(tile => tile.Tag!, tile => tile.TranslatePoint(default, PageBody));

    private void AnimateCardPositions(IEnumerable<Control> tiles, Dictionary<object, Point?> previousPositions)
    {
        foreach (var tile in tiles)
        {
            if (tile.Tag == null || previousPositions.GetValueOrDefault(tile.Tag) is not { } from ||
                tile.TranslatePoint(default, PageBody) is not { } to) continue;
            Vector offset = from - to;
            if (offset.SquaredLength > .25) AnimateMotion(tile, token => ViewMotion.Move(tile, offset, token));
        }
    }

    private IEnumerable<Game> SortedGames(IEnumerable<Game> games, int sort) => sort switch
    {
        1 => games.OrderByDescending(game => game.LastPlayedUtc).ThenBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase),
        2 when TrackPlaytime => games.OrderByDescending(game => game.PlaySeconds).ThenBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase),
        3 => games.OrderByDescending(game => game.Title, StringComparer.CurrentCultureIgnoreCase),
        4 => games.OrderByDescending(game => game.AddedUtc).ThenBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase),
        5 => games.OrderByDescending(game => game.MetadataReleaseDate).ThenBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase),
        _ => games.OrderBy(game => game.Title, StringComparer.CurrentCultureIgnoreCase)
    };

    private void RenderCards(Game[] games)
    {
        const int pageSize = 24;
        _offset = Math.Min(_offset, (games.Length - 1) / pageSize * pageSize);
        var grid = new UniformGrid { Columns = GameTileColumns, ColumnSpacing = GameTileColumnSpacing, RowSpacing = 14 };
        grid.SizeChanged += (_, args) =>
        {
            if (args.WidthChanged && args.NewSize.Width > 0) grid.Columns = FittingGameTileColumns(args.NewSize.Width);
        };
        foreach (var game in games.Skip(_offset).Take(pageSize))
        {
            // The host carries the reorder translation while the card retains its hover transform.
            var tile = new Border { Child = BuildGameCard(game), Tag = game };
            tile.DetachedFromVisualTree += (_, _) => CancelMotion(tile);
            grid.Children.Add(tile);
        }
        ShowCardGrid(grid);
        AddPagination(games.Length, pageSize);
    }

    private GameCard BuildGameCard(Game game)
    {
        var card = new GameCard
        {
            Title = game.Title,
            IsModded = game.Archive == null && game.IsModded && !_library.Preferences.HideTileModIndicator,
            IsArchived = game.Archive != null && !_library.Preferences.HideTileArchiveIndicator,
            Playtime = game.PlaySeconds >= 3600 ? $"{game.PlaySeconds / 3600d:0.#} hr" : $"{game.PlaySeconds / 60} min",
            ShowPlaytime = ShowsTilePlaytime(game),
            OpenCommand = new LauncherCommand(() => SelectGame(game)),
            ContextMenu = BuildGameMenu(game, PlacementMode.Pointer, deferActions: true)
        };
        ToolTip.SetTip(card, GameCardTooltip(game));
        if (game.Archive != null) AutomationProperties.SetHelpText(card, "Archived");
        else if (game.SetupTransferId != null)
            card.Bind(GameCard.DownloadProgressProperty, new Binding(nameof(LibraryEntry.DownloadProgress)) { Source = GetEntry(game) });
        LoadCardArtwork(card, game);
        return card;
    }

    private bool ShowsTilePlaytime(Game game) => TrackPlaytime && !_library.Preferences.HideTilePlaytime && game.PlaySeconds >= 60;

    private string GameCardTooltip(Game game)
    {
        var lastLaunched = game.LastPlayedUtc.HasValue ? "Last launched " + FormatDate(game.LastPlayedUtc) : "Never launched";
        var state = game.Archive != null ? "Archived" : game.IsModded ? "Modded" : null;
        return game.Title + Environment.NewLine + lastLaunched + (state == null ? "" : Environment.NewLine + state);
    }

    private void ShowCardGrid(UniformGrid grid)
    {
        _cardGrid = grid;
        PageBody.Children.Add(grid);
    }

    private void RenderDiscoveries()
    {
        PageTitle.Text = "Discoveries";
        if (_library.Folder == null)
        {
            PageBody.Children.Add(Section("Game library directory", ActionButton("Open Storage settings", () => Navigate(Page.Storage), "primary")));
            return;
        }
        var actions = Actions(ActionButton("Rescan", RescanLibraryFolder),
            ActionButton("Storage settings", () => Navigate(Page.Storage), "quiet"));
        if (_library.IgnoredPaths.Count > 0)
            actions.Children.Add(ActionButton("Restore ignored discoveries", RestoreIgnoredDiscoveries, "quiet"));
        PageBody.Children.Add(actions);
        if (_discoveries.Count == 0)
        {
            PageBody.Children.Add(Section("No discoveries to show", Label("New games found in the library directory appear here for review.", muted: true)));
            return;
        }
        const int pageSize = 12;
        _offset = Math.Min(_offset, (_discoveries.Count - 1) / pageSize * pageSize);
        foreach (var item in _discoveries.Skip(_offset).Take(pageSize))
        {
            var contents = new StackPanel
            {
                Spacing = 8, Children = { Label(item.Path, muted: true),
                Actions(ActionButton("Review", () => EditGame(new Game { Title = item.Title, Path = item.Path }, true), "primary"),
                    ActionButton("Ignore", () => Ignore(item), "quiet")) }
            };
            PageBody.Children.Add(Section(item.Title, contents));
        }
        AddPagination(_discoveries.Count, pageSize);
    }

    private void AddPagination(int count, int pageSize)
    {
        if (count <= pageSize) return;
        var back = ActionButton("Previous", () => Navigate(_history[_historyIndex].View, _offset - pageSize));
        var next = ActionButton("Next", () => Navigate(_history[_historyIndex].View, _offset + pageSize));
        back.IsEnabled = _offset > 0;
        next.IsEnabled = _offset + pageSize < count;
        PageBody.Children.Add(Actions(back, Label($"{_offset + 1}–{Math.Min(_offset + pageSize, count)} of {count}", muted: true), next));
    }

    private void RenderDetails(Game game)
    {
        RenderSocialGameDetails(game);
        GameTitle.Text = game.Title;
        LoadGameLogo(game);
        RefreshSteamButton.IsEnabled = game.SteamId > 0 && !_steamRefreshes.Contains(game.SteamId) && _playing.Count == 0;
        var hasSteamMatch = game.SteamId > 0;
        SteamAppId.IsVisible = hasSteamMatch;
        SteamLabel.Text = hasSteamMatch ? game.SteamId.ToString(CultureInfo.InvariantCulture) : null;
        SteamAppId.CommandParameter = hasSteamMatch ? $"https://steamdb.info/app/{SteamLabel.Text}/" : null;
        AutomationProperties.SetName(SteamAppId, hasSteamMatch ? $"Open Steam App ID {SteamLabel.Text} in SteamDB" : null);
        Playtime.Text = game.PlaySeconds >= 3600 ? $"{game.PlaySeconds / 3600} hr {game.PlaySeconds % 3600 / 60} min" : $"{game.PlaySeconds / 60} min";
        PlaytimeDetail.IsVisible = TrackPlaytime;
        LastPlayed.Text = FormatLastLaunched(game.LastPlayedUtc);
        ModdedStatus.Text = game.IsModded ? "Yes" : "No";
        RenderGenres(game);
        RenderStoreTags(game);
        var playing = _playing.Contains(game.Id);
        UpdateGamePlayAction(game, playing);
        RenderGameModAction(game);
        if (game.Archive != null) GameModsButton.IsVisible = false;
        if (!_editingArtwork) LoadDetailsArtwork(game);
    }

    private void OpenSteamDbPage(object? sender, RoutedEventArgs args)
    {
        if (SteamAppId.CommandParameter is string address)
            _ = OpenProjectPage(address, "SteamDB");
    }

    private void UpdateGamePlayAction(Game game, bool playing)
    {
        PlayActionIcon.Data = this.FindResource(game.Archive == null ? "LG.Icon.Play" : "LG.Icon.Archive") as Geometry;
        if (game.Archive != null)
        {
            PlayGame.IsEnabled = ArchiveAvailable(game);
            PlayActionLabel.Text = "Restore";
            AutomationProperties.SetName(PlayGame, PlayActionLabel.Text);
            return;
        }
        if (game.SetupTransferId != null)
        {
            PlayGame.IsEnabled = CanSetUpTransferGame(game);
            PlayActionLabel.Text = PlayGame.IsEnabled ? "Set up executable" : LinkedTransferStatus(game);
            AutomationProperties.SetName(PlayGame, PlayActionLabel.Text);
            return;
        }
        PlayGame.IsEnabled = !playing && !ArchiveOwnsGame(game) && CanPlayWithMods(game);
        PlayActionLabel.Text = playing ? "Running" : "Play";
        AutomationProperties.SetName(PlayGame, PlayActionLabel.Text);
    }

    private static string FormatDate(DateTime? utc) => utc?.ToLocalTime().ToString("d", CultureInfo.CurrentCulture) ?? "Never";

    private string FormatLastLaunched(DateTime? utc)
    {
        if (!_library.Preferences.FriendlyLaunchDates || utc == null) return FormatDate(utc);
        var date = utc.Value.ToLocalTime();
        var culture = CultureInfo.CurrentCulture;
        var month = date.ToString("MMM", culture);
        if (culture.TwoLetterISOLanguageName == "en" && month != date.ToString("MMMM", culture)) month += ".";
        var day = date.ToString("%d", culture);
        return date.Year == DateTime.Now.Year ? $"{month} {day}" : $"{month} {day}, {date.ToString("yyyy", culture)}";
    }
    private void Status(string message)
    {
        _lastStatusMessage = message;
        Trace.WriteLine(message);
    }

    private bool Save()
    {
        try { _store.Save(_library); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _saveFailed = true;
            Status("Library could not be saved. " + error.Message);
            return false;
        }
        _saveFailed = false;
        _ = _assetCleanup.Saved(_library);
        return true;
    }

    private async void HandleClosing(object? sender, WindowClosingEventArgs args)
    {
        if (_verification) return;
        if (_archiveOperation && (_allowClose || _explicitQuit || !DialogHost.HasModal))
        {
            args.Cancel = true;
            Status("Cancel or finish the archive operation before quitting.");
            OpenFooterFlyout(OpenOperations, "Operations", BuildOperations);
            return;
        }
        if (_allowClose)
        {
            DeferCloseForWebTransfers(args);
            return;
        }
        if (_updateHandoff) { args.Cancel = true; return; }
        if (_modFileOperation) { args.Cancel = true; Status("Wait for the mod file operation to finish."); return; }
        if (!_explicitQuit && args.CloseReason == WindowCloseReason.WindowClosing && DialogHost.HasModal)
        {
            args.Cancel = true;
            DialogHost.DismissTop();
            return;
        }
        if (_archiveOperation)
        {
            args.Cancel = true;
            return;
        }
        if (!_explicitQuit && args.CloseReason == WindowCloseReason.WindowClosing && _library.Preferences.CloseToTray && HideToTray())
        {
            args.Cancel = true;
            return;
        }
        _explicitQuit = false;
        if (_playing.Count == 0 && !_saveFailed)
        {
            if (DeferCloseForWebTransfers(args)) _allowClose = true;
            return;
        }
        args.Cancel = true;
        if (_confirmingClose) return;
        _confirmingClose = true;
        try
        {
            var closingMessage = TrackPlaytime ? "Close Loosey Launcher and save playtime so far? Your games will keep running."
                : "Close Loosey Launcher? Your games will keep running.";
            if (_playing.Count > 0 && !await Confirm("Games are running", closingMessage)) return;
            var snapshots = _sessions.CurrentTime();
            var recordedAt = DateTime.UtcNow;
            var previousPlaytime = _library.Games.Where(game => snapshots.ContainsKey(game.Id))
                .Select(game => (Game: game, game.PlaySeconds, game.RecentPlaySegments)).ToArray();
            foreach (var entry in previousPlaytime) entry.Game.RecordTrackedPlaytime(snapshots[entry.Game.Id], recordedAt);
            if (!Save())
            {
                foreach (var entry in previousPlaytime)
                {
                    entry.Game.PlaySeconds = entry.PlaySeconds;
                    entry.Game.RecentPlaySegments = entry.RecentPlaySegments;
                }
                if (!await Confirm("Library could not be saved", "Close Loosey Launcher and discard unsaved changes?")) return;
            }
            _allowClose = true;
            Dispatcher.UIThread.Post(Close);
        }
        finally { _confirmingClose = false; }
    }

    private void StopWatchers()
    {
        if (_watcher == null) return;
        foreach (var watcher in _watcher.Values) watcher.Dispose();
        _watcher = null;
    }

    private void StartWatcher()
    {
        StopWatchers();
        foreach (var folder in _library.GameFolders.Where(Directory.Exists))
        {
            LibraryWatcher? next = null;
            try
            {
                next = new LibraryWatcher(folder);
                next.Changed += () => Dispatcher.UIThread.Post(() =>
                {
                    if (!_closed && _watcher?.GetValueOrDefault(folder) == next) Scan();
                });
                next.Start();
                _watcher ??= new(StringComparer.OrdinalIgnoreCase);
                _watcher.Add(folder, next);
            }
            catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
            {
                next?.Dispose();
                Status("Folder watching is unavailable. " + error.Message);
            }
        }
    }

    private void RescanLibraryFolder()
    {
        StartWatcher();
        Scan();
    }

    private void Scan() => _ = ScanLibrary();

    private void RefreshDiscoveryIndicators()
    {
        ReviewCount.Text = _discoveries.Count == 1 ? "1 item for review" : $"{_discoveries.Count} items for review";
        AutomationProperties.SetName(OpenReviews, ReviewCount.Text);
    }

    private void RefreshDiscoveriesAfterScan()
    {
        if (_page == Page.Discoveries) Render();
        else RefreshDiscoveryIndicators();
    }

    private async Task ScanLibrary()
    {
        // A move always rescans after committing or rolling back both paths.
        if (_movingInstallation) return;
        var folders = _library.GameFolders.ToArray();
        if (folders.Length == 0 || _closed) return;
        var folder = folders.Length == 1 ? folders[0] : $"{folders.Length} game libraries";
        if (_playing.Count > 0)
        {
            _rescan = true;
            TrackLibraryScan(folder, paused: true);
            return;
        }
        _scan?.Cancel();
        _scan = null;
        var operation = TrackLibraryScan(folder, paused: false);
        var available = folders.Where(Directory.Exists).ToArray();
        if (available.Length == 0)
        {
            StartWatcher();
            _discoveries.Clear();
            RefreshDiscoveriesAfterScan();
            FinishFooterOperation(operation, "Library folder unavailable.");
            return;
        }
        if (_watcher?.Count != available.Length || available.Any(path => !_watcher.ContainsKey(path))) StartWatcher();
        var work = new CancellationTokenSource();
        _scan = work;
        try
        {
            var found = await Task.Run(() => available
                .SelectMany(path => Discovery.Scan(path, work.Token, IsWebDownloadIncomplete))
                .DistinctBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase).ToList(), work.Token);
            if (_scan != work || _closed || work.IsCancellationRequested) return;
            var excluded = new HashSet<string>(_library.Games.Select(game => game.Path).Concat(_library.IgnoredPaths), StringComparer.OrdinalIgnoreCase);
            var previous = _discoveries;
            _discoveries = found.Where(item => !excluded.Contains(item.Path)).ToList();
            RecordNewDiscoveries(previous);
            RefreshDiscoveriesAfterScan();
            FinishFooterOperation(operation, available.Length == folders.Length
                ? "Library scan complete." : $"Scanned {available.Length} of {folders.Length} libraries. Some folders are unavailable.", succeeded: true);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (_scan == work && !_closed) FinishFooterOperation(operation, "Could not scan this folder. " + error.Message);
        }
        finally { if (_scan == work) _scan = null; work.Dispose(); }
    }

    private void CancelLibraryScan()
    {
        _rescan = false;
        _scan?.Cancel();
        _scan = null;
        if (_libraryScanOperation is { Finished: false } operation)
            FinishFooterOperation(operation, "Library scan canceled.");
    }

    private bool SaveLibraries(List<LibraryDirectory> directories, bool startDiscovery = true)
    {
        if (_closed || _updateHandoff) return false;
        var previous = _library.Libraries;
        var rescan = startDiscovery && !_library.GameFolders.SequenceEqual(
            directories.Where(item => !item.IsArchive).Select(item => item.Path), StringComparer.OrdinalIgnoreCase);
        var saveFailed = _saveFailed;
        _library.SetLibraries(directories);
        if (!Save())
        {
            _library.SetLibraries(previous);
            _saveFailed = saveFailed;
            return false;
        }

        if (rescan)
        {
            CancelLibraryScan();
            _discoveries.Clear();
            RescanLibraryFolder();
            RefreshDiscoveriesAfterScan();
        }
        StorageChanged?.Invoke();
        Status("Libraries saved.");
        return true;
    }

    private void RestoreIgnoredDiscoveries()
    {
        var previous = _library.IgnoredPaths;
        var saveFailed = _saveFailed;
        _library.IgnoredPaths = [];
        if (!Save())
        {
            _library.IgnoredPaths = previous;
            _saveFailed = saveFailed;
            return;
        }

        Status("Ignored discoveries restored.");
        Scan();
    }

    private void Ignore(Discovery item)
    {
        _library.IgnoredPaths.Add(item.Path);
        _discoveries.Remove(item);
        if (Save()) Status("Discovery ignored.");
        Render();
    }

    private void Launch(Game? game)
    {
        if (_updateHandoff) return;
        if (game == null || ArchiveOwnsGame(game) || game.Archive != null || game.SetupTransferId != null || _playing.Contains(game.Id)) return;
        if (!string.IsNullOrEmpty(game.Path) && IsWebDownloadIncomplete(game.Path))
        {
            Status("Wait for the game executable to finish downloading.");
            return;
        }
        if (!CanPlayWithMods(game)) { Status("Finish or recover the mod file operation before launching this game."); return; }
        try
        {
            if (game.WindowsAppId is { } appId)
                _sessions.Launch(game.Id, () => WindowsDesktop.ActivateApp(appId, game.Arguments),
                    _library.Preferences.SetProcessPriority, TrackPlaytime);
            else _sessions.Launch(game.Id, game.Path, game.Arguments, _library.Preferences.SetProcessPriority, TrackPlaytime);
            _playing.Add(game.Id);
            CancelArtworkDepth();
            ResetArtworkParallax(immediate: true);
            UpdateCaptureTracking();
            SocialGameStarted(game);
            ApplyGameplayTransferPreference();
            ApplyGameplayArchivePreference();
            UpdateArtworkOptimization();
            game.LastPlayedUtc = DateTime.UtcNow;
            if (Save()) Status("Launched " + game.Title + ".");
            if (_scan != null && _library.Folder is { } folder)
            {
                _rescan = true;
                _scan.Cancel();
                _scan = null;
                TrackLibraryScan(folder, paused: true);
            }
            _background.Cancel();
            _background.Dispose();
            _background = new CancellationTokenSource();
            Render();
            if (!_library.Preferences.CloseWhenGameLaunched || !HideToTray()) WindowState = WindowState.Minimized;
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException or ArgumentException or System.Security.SecurityException)
        {
            Status("Could not launch " + game.Title + ".");
            _ = Notice("Could not launch " + game.Title, error.Message);
        }
    }

    private void EndSession(string id, DateTime endedUtc)
    {
        if (_closed || _allowClose || !_playing.Remove(id)) return;
        UpdateCaptureTracking();
        SocialGameEnded(id);
        ApplyGameplayTransferPreference();
        ApplyGameplayArchivePreference();
        var seconds = _sessions.Acknowledge(id);
        var returnedFromPlay = _playing.Count == 0;
        if (returnedFromPlay) RecordGameReturn();
        var game = _library.Games.Find(entry => entry.Id == id);
        game?.RecordTrackedPlaytime(seconds, endedUtc);
        if (game != null) QueueReviewPlaytime(game);
        var saved = (game != null || returnedFromPlay) && Save();
        if (saved && game != null && seconds > 0) QueueRecentCommunityPlay(game);
        if (saved && game != null && TrackPlaytime) Status("Saved playtime for " + game.Title + ".");
        if (returnedFromPlay)
        {
            RestoreWindow();
            if (_rescan) { _rescan = false; Scan(); }
            foreach (var pending in _pendingMatches.ToArray()) TryMatch(pending);
            QueueSteamMetadata();
            UpdateArtworkOptimization();
            if (_rssRefreshPending) RequestRssRefresh();
        }
        Render();
        if (returnedFromPlay)
        {
            _ = LoadArtworkDepth();
            TryShowContributionReminder();
        }
        TryAutomaticUpdate();
    }

    private bool CanFetch => _ready && !_closed && !_verification && _playing.Count == 0;

    private async void TryMatch(Game game)
    {
        if (!_library.Games.Contains(game) || game.SteamId > 0) { _pendingMatches.Remove(game); return; }
        if (!CanFetch) { _pendingMatches.Add(game); return; }
        if (!_matching.Add(game)) return;
        _pendingMatches.Remove(game);
        var title = game.Title;
        var token = _background.Token;
        try
        {
            var match = SteamCatalog.ExactMatch(title, await _steam.Search(title, token, allowFallback: false));
            if (token.IsCancellationRequested || !_library.Games.Contains(game) || title != game.Title || game.SteamId > 0) return;
            if (match == null) { Status("No exact Steam match. Use Edit game to select one."); return; }
            game.SteamId = match.Id;
            InvalidateEntry(game);
            if (Save())
            {
                Status("Matched " + title + " to Steam.");
                QueueSocialFriendsRefresh();
            }
            Render();
            QueueSteamMetadata();
        }
        catch (OperationCanceledException) { if (token.IsCancellationRequested && !_closed) _pendingMatches.Add(game); }
        catch (HttpRequestException) { if (!_closed) Status("Steam lookup is unavailable. Try again in Edit game."); }
        finally
        {
            _matching.Remove(game);
            if (CanFetch && _pendingMatches.Contains(game)) TryMatch(game);
            else if (game.SteamId <= 0) _ = QueueRawg();
        }
    }

    private static TextBlock Label(string value, bool muted = false)
    {
        var label = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        if (muted) label.Classes.Add("lg-muted");
        return label;
    }

    private static TextBlock Heading(string value) => new() { Text = value, Classes = { "lg-heading" }, TextWrapping = TextWrapping.Wrap };
    private static HeaderedContentControl Section(string title, Control content) => new() { Header = title, Content = content, Classes = { "lg-section" } };
    private static WrapPanel Actions(params Control[] controls)
    {
        var row = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
        foreach (var control in controls) row.Children.Add(control);
        return row;
    }

    private Button QuietIconButton(string name, string icon, Action action)
    {
        var button = ActionButton(name, action, "quiet");
        button.Content = Symbol(icon, 17);
        button.MinHeight = 32;
        button.Width = 32;
        button.Padding = new Thickness(0);
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private static Button ActionButton(string title, Action? action, string? variant = null)
    {
        var button = new Button { Content = title, Classes = { "lg" } };
        if (variant != null) button.Classes.Add(variant);
        if (action != null) Click(button, action);
        return button;
    }

    private sealed class LauncherCommand(Action execute) : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
    }
}
