using System.Globalization;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private Control BuildCommunityHub(CommunityHubLocation location)
    {
        var title = Heading(location.LocalGame?.Title ?? "Community Hub");
        var status = CommunityStatus("Loading Community Hub…");
        var details = new StackPanel { Spacing = 12, Children = { title } };
        var bodyInset = new Border { Child = details };
        bodyInset.Bind(Border.PaddingProperty, this.GetResourceObservable("LG.PanelPadding"));
        var gameInfo = new StackPanel { Children = { bodyInset } };
        var feed = new CommunityFeedPanel { Name = "CommunityHubFeed" };
        var more = ActionButton("Load more", null, "quiet");
        CommunityCreateButton.IsVisible = more.IsVisible = false;
        var feedContent = new StackPanel { Spacing = 12, Children = { status, feed, more } };
        var sidebar = CommunitySurface(gameInfo, inset: false);
        sidebar.Name = "CommunityGameInformation";
        var responsive = new Grid { Name = "CommunityHubLayout" };
        responsive.Children.Add(feedContent);
        responsive.Children.Add(sidebar);
        Layout(0);
        responsive.SizeChanged += (_, args) => Layout(args.NewSize.Width);

        var page = new StackPanel
        {
            Name = "CommunityHubPage", Spacing = 16,
            Children = { responsive }
        };

        WithCommunityPage(page, status, async (client, session, token) =>
        {
            var authorAvatar = CreateCommunityAuthorAvatars(client, session, token);
            string? postCursor = null;
            string? reviewCursor = null;
            string? legacyCursor = null;
            var busy = false;
            CommunityGame? game = null;
            Guid? detailsGameId = null;
            var hasDetails = false;
            var summary = Label("", muted: true);
            var cards = new List<(DateTimeOffset Date, Control Card)>();
            Control? catalogueMatch = null;

            Action refresh = () => _ = Load();
            _refreshCommunityHub = refresh;
            EventHandler<RoutedEventArgs> create = (_, _) => OpenCommunityComposer(ResolvedLocation());
            CommunityCreateButton.Click += create;
            page.DetachedFromVisualTree += (_, _) =>
            {
                CommunityCreateButton.Click -= create;
                if (ReferenceEquals(_refreshCommunityHub, refresh))
                {
                    _refreshCommunityHub = null;
                    CommunityCreateButton.IsVisible = false;
                }
            };
            Click(more, () => _ = Load(append: true));
            await Load();

            CommunityHubLocation ResolvedLocation() => location with
            {
                GameId = game?.Id ?? location.GameId,
                SteamAppId = game?.SteamAppId ?? location.SteamAppId,
                PostId = null,
                Review = false
            };

            async Task Load(bool append = false)
            {
                if (busy || token.IsCancellationRequested) return;
                busy = true;
                more.IsEnabled = false;
                status.IsVisible = true;
                status.Text = append ? "Loading more posts…" : "Loading Community Hub…";
                try
                {
                    if (!append)
                    {
                        postCursor = reviewCursor = legacyCursor = null;
                        CommunityCreateButton.IsVisible = false;
                        cards.Clear();
                        feed.Children.Clear();
                        if (catalogueMatch != null) feedContent.Children.Remove(catalogueMatch);
                        catalogueMatch = null;
                        game = await ResolveCommunityGame(client, session, location, token);
                        token.ThrowIfCancellationRequested();
                        ShowDetails();
                    }

                    if (game == null)
                    {
                        status.IsVisible = false;
                        if (catalogueMatch == null && location.LocalGame is { } local)
                        {
                            catalogueMatch = BuildCommunityCatalogueMatch(location, local, client, session, token);
                            feedContent.Children.Insert(1, catalogueMatch);
                        }
                        await LoadLegacy(append);
                        return;
                    }

                    var gameId = game.Id;
                    var resolved = ResolvedLocation();
                    CommunityCreateButton.IsVisible = true;
                    if (!append || postCursor != null)
                    {
                        var posts = await client.CommunityCommand<CommunityPostList>(session, "posts",
                            new { action = "list", gameId, before = append ? postCursor : null }, token);
                        token.ThrowIfCancellationRequested();
                        foreach (var entry in posts.Posts)
                        {
                            var target = resolved with { PostId = entry.Id };
                            var typeLabel = entry.Kind switch
                            {
                                "gallery" => Label("Gallery", muted: true),
                                "poll" => Label("Poll", muted: true),
                                _ => null
                            };
                            cards.Add((entry.CreatedAt, CommunityFeedCard(entry.Title, entry.Body, entry.Username, entry.CreatedAt,
                                typeLabel, () => OpenCommunityPost(target), authorAvatar(entry.AuthorId, entry.Username),
                                entry.ImageCount > 0 ? BuildCommunityGallery(client, session, entry, token, thumbnailOnly: true) : null)));
                        }
                        postCursor = posts.NextBefore;
                    }

                    if (!append || reviewCursor != null)
                    {
                        var entries = await client.CommunityCommand<CommunityReviewList>(session, "reviews",
                            new { action = "list", gameId, before = append ? reviewCursor : null }, token);
                        token.ThrowIfCancellationRequested();
                        var counts = entries.Summary;
                        var total = counts.Recommended + counts.Mixed + counts.NotRecommended;
                        summary.Text = total == 0 ? "No public reviews yet." :
                            $"{total:N0} public {(total == 1 ? "review" : "reviews")}\n{counts.Recommended:N0} Recommended\n{counts.Mixed:N0} Mixed\n{counts.NotRecommended:N0} Not Recommended";
                        foreach (var entry in entries.Reviews)
                        {
                            var revision = entry.Revision;
                            var target = resolved with { PostId = entry.Id, Review = true };
                            cards.Add((revision.CreatedAt, CommunityFeedCard(revision.Title, revision.Body, entry.Username, revision.CreatedAt,
                                CommunityVerdictBadge(revision.Verdict), () => OpenCommunityPost(target),
                                authorAvatar(entry.AuthorId, entry.Username))));
                        }
                        reviewCursor = entries.NextBefore;
                    }
                    await LoadLegacy(append);
                    status.IsVisible = cards.Count == 0;
                    status.Text = "No posts have been shared here yet.";
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    if (token.IsCancellationRequested) return;
                    ShowDetails();
                    status.Text = CommunityPageError(error, "Could not load the Community Hub.");
                    try { await LoadLegacy(append); }
                    catch (Exception legacyError) when (IsCommunityError(legacyError)) { }
                }
                finally
                {
                    if (!token.IsCancellationRequested)
                    {
                        busy = false;
                        more.IsVisible = postCursor != null || reviewCursor != null || legacyCursor != null;
                        more.IsEnabled = true;
                        ReorderCards();
                    }
                }
            }

            void ShowDetails()
            {
                title.Text = game?.Title ?? location.LocalGame?.Title ?? "Community Hub";
                if (hasDetails && detailsGameId == game?.Id) return;
                hasDetails = true;
                detailsGameId = game?.Id;
                details.Children.Clear();
                details.Children.Add(title);
                var steamReviews = new StackPanel { Spacing = 6, IsVisible = false };
                var appId = game?.SteamAppId ?? location.SteamAppId;
                if (gameInfo.Children.Count > 1) gameInfo.Children.RemoveAt(0);
                gameInfo.Children.Insert(0, CommunityGameArtwork(appId <= int.MaxValue ? (int)appId : 0,
                    location.LocalGame, title.Text ?? "", token, client, session, game));
                if (appId is > 0 and <= int.MaxValue && !_verification && CanFetch)
                    _ = LoadSteamReviews((int)appId, steamReviews, token);
                var release = game?.ReleaseDate ?? (location.LocalGame?.MetadataReleaseDate is { } date ? DateOnly.FromDateTime(date) : null);
                if (release is { } released) details.Children.Add(Label(released.ToString("D", CultureInfo.CurrentCulture), muted: true));
                if (game?.ReleaseDate == null && release != null && location.LocalGame is { UsesRawg: true, SteamId: <= 0 })
                    details.Children.Add(RawgLink());
                if (!string.IsNullOrWhiteSpace(game?.Description)) details.Children.Add(Label(game.Description));
                details.Children.Add(steamReviews);
                if (game != null) details.Children.Add(CommunityReviewSummaryView("Loosey reviews", summary));
            }

            void ReorderCards()
            {
                var ordered = cards.OrderByDescending(item => item.Date).Select(item => item.Card).ToArray();
                for (var index = 0; index < ordered.Length; index++)
                {
                    var card = ordered[index];
                    var existing = feed.Children.IndexOf(card);
                    if (existing < 0) feed.Children.Insert(index, card);
                    else if (existing != index) feed.Children.Move(existing, index);
                }
            }

            async Task LoadLegacy(bool append)
            {
                var appId = ResolvedLocation().SteamAppId;
                if (appId == 0 || (append && legacyCursor == null)) return;
                var legacy = await client.GetCommunityScreenshots(session, appId, append ? legacyCursor : null, token);
                token.ThrowIfCancellationRequested();
                legacyCursor = legacy.NextBefore;
                foreach (var item in legacy.Screenshots)
                {
                    var target = ResolvedLocation() with { PostId = item.Id, LegacyScreenshot = item };
                    cards.Add((item.CreatedAt, CommunityFeedCard("Screenshot", "", item.Username, item.CreatedAt, Label("Gallery", muted: true),
                        () => OpenCommunityPost(target))));
                }
            }
        });
        return page;

        void Layout(double width)
        {
            var sideBySide = width >= 740;
            if (sideBySide == (responsive.ColumnDefinitions.Count == 2) && responsive.RowDefinitions.Count != 0) return;
            responsive.ColumnDefinitions = ColumnDefinitions.Parse(sideBySide ? "*,300" : "*");
            responsive.RowDefinitions = RowDefinitions.Parse(sideBySide ? "Auto" : "Auto,Auto");
            Grid.SetColumn(sidebar, sideBySide ? 1 : 0);
            Grid.SetRow(feedContent, sideBySide ? 0 : 1);
            sidebar.Margin = sideBySide ? new Thickness(18, 0, 0, 0) : new Thickness(0, 0, 0, 16);
            sidebar.VerticalAlignment = VerticalAlignment.Top;
        }
    }

    private static async Task<CommunityGame?> ResolveCommunityGame(SocialAccountsClient client, SocialSession session,
        CommunityHubLocation location, CancellationToken token)
    {
        var gameId = location.GameId ?? location.LocalGame?.CurrentCommunityGameId;
        if (gameId.HasValue)
        {
            var linked = await client.CommunityCommand<CommunityGameResult>(session, "catalogue",
                new { action = "resolve", gameId }, token);
            if (linked.Game != null) return linked.Game;
        }
        if (location.SteamAppId == 0) return null;
        var resolved = await client.CommunityCommand<CommunityGameResult>(session, "catalogue",
            new { action = "resolve", steamAppId = location.SteamAppId, title = location.LocalGame?.Title }, token);
        return resolved.Game;
    }

    private Button CommunityFeedCard(string title, string body, string username, DateTimeOffset date, Control? typeLabel,
        Action open, SocialAvatarView? avatar = null, Control? artwork = null)
    {
        var card = new StackPanel { Spacing = 8 };
        card.Children.Add(Heading(title));
        if (typeLabel != null) card.Children.Add(typeLabel);
        if (!string.IsNullOrWhiteSpace(body))
        {
            var excerpt = Label(body);
            excerpt.MaxLines = 4;
            excerpt.TextTrimming = TextTrimming.CharacterEllipsis;
            card.Children.Add(excerpt);
        }
        var byline = Label(CommunityByline(username, date), muted: true);
        if (avatar == null)
        {
            card.Children.Add(byline);
        }
        else
        {
            byline.VerticalAlignment = VerticalAlignment.Center;
            avatar.VerticalAlignment = VerticalAlignment.Center;
            avatar.Margin = new Thickness(0, 0, 8, 0);
            card.Children.Add(new DockPanel { Children = { avatar, byline } });
        }

        var bodyInset = new Border { Child = card };
        bodyInset.Bind(Border.PaddingProperty, this.GetResourceObservable("LG.PanelPadding"));
        var button = new Button
        {
            Classes = { "lg" },
            Content = artwork == null ? bodyInset : new StackPanel { Children = { artwork, bodyInset } },
            FontWeight = FontWeight.Normal,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0)
        };
        button.Bind(Button.BackgroundProperty, this.GetResourceObservable("LG.Surface"));
        button.Bind(Button.CornerRadiusProperty, this.GetResourceObservable("LG.PanelRadius"));
        if (artwork != null) ClipCommunitySurface(button, Button.CornerRadiusProperty);
        AutomationProperties.SetName(button, $"Open {title}");
        Click(button, open);
        return button;
    }

    private Control CommunityVerdictBadge(string verdict)
    {
        (string? glyph, string color) = verdict switch
        {
            "recommended" => ("thumbs-up", "LG.Modified"),
            "mixed" => ("audio-waveform", "LG.Warning"),
            "not_recommended" => ("thumbs-down", "LG.Error"),
            _ => (null, "LG.Muted")
        };
        var label = Label(ReviewVerdictLabel(verdict));
        label.FontWeight = FontWeight.SemiBold;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Bind(TextBlock.FontSizeProperty, this.GetResourceObservable("LG.Font.12"));
        label.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable(color));

        var contents = new DockPanel();
        if (glyph != null)
        {
            var icon = new SymbolIcon
            {
                Data = LucideIconCatalog.Find(glyph)?.Geometry,
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            icon.Bind(SymbolIcon.ForegroundProperty, this.GetResourceObservable(color));
            contents.Children.Add(icon);
        }
        contents.Children.Add(label);

        var badge = new Border
        {
            Name = "CommunityReviewVerdictBadge",
            Child = contents,
            HorizontalAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 4),
            BorderThickness = new Thickness(1)
        };
        if (glyph != null && this.FindResource(color) is ISolidColorBrush tint)
        {
            badge.Background = new SolidColorBrush(tint.Color, .13);
            badge.BorderBrush = new SolidColorBrush(tint.Color, .55);
        }
        else
        {
            badge.Bind(Border.BackgroundProperty, this.GetResourceObservable("LG.SurfaceRaised"));
            badge.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Line"));
        }
        badge.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ControlRadius"));
        return badge;
    }

    private Border CommunitySurface(Control content, bool inset = true)
    {
        var panel = new Border { Child = content, BorderThickness = new Thickness(1) };
        panel.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Line"));
        panel.Bind(Border.BackgroundProperty, this.GetResourceObservable("LG.Surface"));
        panel.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.PanelRadius"));
        if (inset)
        {
            panel.Bind(Border.PaddingProperty, this.GetResourceObservable("LG.PanelPadding"));
        }
        else ClipCommunitySurface(panel, Border.CornerRadiusProperty);
        return panel;
    }

    private static void ClipCommunitySurface(Control surface, StyledProperty<CornerRadius> cornerRadius)
    {
        surface.SizeChanged += (_, args) => UpdateClip(args.NewSize);
        surface.PropertyChanged += (_, args) =>
        {
            if (args.Property == cornerRadius) UpdateClip(surface.Bounds.Size);
        };

        void UpdateClip(Size size)
        {
            var radius = surface.GetValue(cornerRadius).TopLeft;
            surface.Clip = new RectangleGeometry(new Rect(size), radius, radius);
        }
    }

    private Control CommunityGameArtwork(int appId, Game? local, string title, CancellationToken pageToken,
        SocialAccountsClient client, SocialSession session, CommunityGame? game)
    {
        var banner = appId > 0
            ? new Image { Height = 142, Stretch = Stretch.UniformToFill, ClipToBounds = true }
            : new CommunityThumbnail { Stretch = Stretch.UniformToFill };
        AutomationProperties.SetName(banner, $"{title} artwork");
        var frame = new Border
        {
            Name = "CommunityGameBanner", IsVisible = false, BorderThickness = new Thickness(0, 0, 0, 1)
        };
        frame.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LG.Line"));
        Image? logo = null;
        if (appId > 0)
        {
            frame.Child = banner;
            frame.SizeChanged += (_, args) =>
            {
                if (args.WidthChanged && args.NewSize.Width > 0)
                    banner.Height = args.NewSize.Width * 215 / 460;
            };
        }
        else
        {
            logo = new Image
            {
                Name = "CommunityGameBannerLogo", Stretch = Stretch.Uniform, MaxHeight = 76,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
            };
            var logoSlot = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("3*,2*"), Margin = new Thickness(16, 0), Children = { logo }
            };
            frame.Child = new Grid { Children = { banner, logoSlot } };
        }
        Bitmap? ownedBanner = null;
        Bitmap? ownedLogo = null;
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(pageToken);
        var token = lifetime.Token;
        frame.AttachedToVisualTree += (_, _) => _ = Load();
        frame.DetachedFromVisualTree += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            banner.Source = null;
            ownedBanner?.Dispose();
            ownedBanner = null;
            if (logo != null) logo.Source = null;
            ownedLogo?.Dispose();
            ownedLogo = null;
        };
        return frame;

        async Task Load()
        {
            try
            {
                if (game is { HasBanner: true })
                    ownedBanner = await ReadCommunityArtwork(client, session, game.Id, "banner", token);
                // Steam's store header usually includes the title, unlike the library hero.
                var steamHeader = ownedBanner == null && appId > 0 ? await EnsureHeader(appId, token) : null;
                if (ownedBanner == null && steamHeader == null && local?.CustomArtworkId is { } custom &&
                    _store.CustomArtworkPath(custom) is { } path)
                {
                    ownedBanner = await Task.Run(() => TryReadBitmap(path, 800), token);
                }
                if (token.IsCancellationRequested)
                {
                    ownedBanner?.Dispose();
                    ownedBanner = null;
                    return;
                }
                banner.Source = ownedBanner ?? steamHeader;
                frame.IsVisible = banner.Source != null;
                if (logo == null || !frame.IsVisible) return;
                var picture = game is { HasLogo: true }
                    ? await ReadCommunityArtwork(client, session, game.Id, "logo", token) : null;
                picture ??= await DecodeRecentlyPlayedBitmap(_store.CustomArtworkPath(local?.CustomLogoId), 500, 150, false, token);
                if (token.IsCancellationRequested)
                {
                    picture?.Dispose();
                    return;
                }
                logo.Source = ownedLogo = picture;
            }
            catch (Exception error) when (IsCommunityError(error) || IsArtworkError(error)) { }
        }
    }

    private static async Task<Bitmap?> ReadCommunityArtwork(SocialAccountsClient client, SocialSession session, Guid id,
        string kind, CancellationToken token)
    {
        try
        {
            var media = await client.CommunityCommand<CommunityMedia>(session, "catalogue", new { action = "artwork", gameId = id, kind }, token);
            if (media.MediaType != SocialAccountsClient.AvifMediaType || media.Data.Length > 1_335_000) return null;
            return await Task.Run(() =>
            {
                using var png = new MemoryStream(CommunityScreenshotImage.AvifPreview(Convert.FromBase64String(media.Data)));
                return new Bitmap(png);
            }, token);
        }
        catch (Exception error) when (IsCommunityError(error) || IsArtworkError(error) || error is FormatException)
        {
            return null;
        }
    }

    private async Task LoadSteamReviews(int appId, StackPanel panel, CancellationToken token)
    {
        try
        {
            var summary = await _steam.GetReviewSummary(appId, token);
            if (token.IsCancellationRequested || summary == null || summary.Total == 0) return;
            var stats = $"{summary.Positive / (double)summary.Total:P0} positive · {summary.Total:N0} reviews";
            var caption = string.IsNullOrWhiteSpace(summary.Description) ? stats : $"{summary.Description}\n{stats}";
            panel.Children.Add(CommunityReviewSummaryView("Steam reviews", Label(caption, muted: true)));
            panel.IsVisible = true;
        }
        catch (Exception error) when (IsCommunityError(error)) { }
    }

    private static StackPanel CommunityReviewSummaryView(string name, TextBlock summary)
    {
        var heading = Label(name);
        heading.FontWeight = FontWeight.SemiBold;
        return new StackPanel { Spacing = 5, Children = { heading, summary } };
    }

    private void WithCommunityPage(Control page, TextBlock status,
        Func<SocialAccountsClient, SocialSession, CancellationToken, Task> load)
    {
        if (!SocialEnabled || _socialSession is not { } session || _socialAccounts is not { } client ||
            _socialFriendsLifetime is not { } accountLifetime)
        {
            status.Text = "Sign in to use the Community Hub.";
            return;
        }

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(accountLifetime.Token);
        page.AttachedToVisualTree += OnAttached;
        page.DetachedFromVisualTree += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };

        async void OnAttached(object? sender, VisualTreeAttachmentEventArgs args)
        {
            page.AttachedToVisualTree -= OnAttached;
            var token = lifetime.Token;
            try
            {
                await load(client, session, token);
                if (!token.IsCancellationRequested) RestoreCommunityScroll(page);
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!token.IsCancellationRequested) status.Text = CommunityPageError(error, "Could not load this Community page.");
            }
        }
    }

    private static TextBlock CommunityStatus(string text)
    {
        var status = Label(text, muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        return status;
    }

    private static string CommunityByline(string author, DateTimeOffset date) =>
        $"{(string.IsNullOrWhiteSpace(author) ? "Loosey player" : author)} · {date.ToLocalTime():g}";

    private static string CommunityPageError(Exception error, string fallback) => error switch
    {
        SocialAccountException { IsUnknownRoute: true } => "The connected Social service has not enabled this Community feature yet.",
        SocialAccountException { Status: HttpStatusCode.NotFound } => "This Community page is unavailable.",
        SocialAccountException { IsStorageQuotaExceeded: true } => "These images would exceed your 1 GB account storage allowance.",
        SocialAccountException { Status: HttpStatusCode.RequestEntityTooLarge } => "These images exceed the upload limit.",
        SocialAccountException { Status: HttpStatusCode.ServiceUnavailable or HttpStatusCode.InsufficientStorage } =>
            "The Community service is temporarily unavailable.",
        _ => CommunityErrorMessage(error, fallback)
    };

    private sealed class CommunityFeedPanel : Panel
    {
        private const double Gap = 12;
        private const double MaxCardWidth = 500;

        protected override Size MeasureOverride(Size availableSize) => LayoutCards(availableSize.Width, arrange: false);

        protected override Size ArrangeOverride(Size finalSize)
        {
            LayoutCards(finalSize.Width, arrange: true);
            return finalSize;
        }

        private Size LayoutCards(double width, bool arrange)
        {
            if (!double.IsFinite(width)) width = 320;
            var supportedColumns = width >= 870 ? 3 : width >= 520 ? 2 : 1;
            var columns = Math.Clamp(Children.Count, 1, supportedColumns);
            var columnWidth = Math.Clamp((width - Gap * (columns - 1)) / columns, 0, MaxCardWidth);
            var offsets = new double[columns];
            foreach (var card in Children)
            {
                var column = Array.IndexOf(offsets, offsets.Min());
                if (arrange) card.Arrange(new Rect(column * (columnWidth + Gap), offsets[column], columnWidth, card.DesiredSize.Height));
                else card.Measure(new Size(columnWidth, double.PositiveInfinity));
                offsets[column] += card.DesiredSize.Height + Gap;
            }
            return new Size(width, Math.Max(0, offsets.Max() - Gap));
        }
    }
}
