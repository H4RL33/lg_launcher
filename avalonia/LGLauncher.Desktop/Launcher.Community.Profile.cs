using System.Globalization;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private void EditCurrentCommunityProfile() => _ = ShowCommunityProfileEditor();

    private async Task ShowCommunityProfileEditor()
    {
        await ShowSocialTools();
        if (_page == Page.CommunityProfile && _communityProfileId == null && _communityRelationshipId == null)
            Render();
    }

    private Control BuildCommunityProfile(Guid? profileId, Guid? relationshipId)
    {
        var status = Label("Loading profile…", muted: true);
        var content = new StackPanel { Name = "CommunityProfilePage", Spacing = 14, Children = { status } };
        if (_socialAccounts is not { } client || _socialSession is not { } session || _socialFriendsLifetime is not { } account)
            return content;

        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(account.Token);
        var token = lifetime.Token;
        var pictures = new List<IDisposable>();
        content.DetachedFromVisualTree += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
            DisposePictures();
        };
        _ = Load();
        return content;

        async Task Load()
        {
            try
            {
                var command = new Dictionary<string, object> { ["action"] = "profile", ["includeBanner"] = false };
                if (profileId is { } targetProfile) command["profileId"] = targetProfile;
                if (relationshipId is { } relationship) command["relationshipId"] = relationship;
                var response = await client.CommunityCommand<CommunityProfileResult>(session, "posts", command, token);
                if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
                var profile = response.Profile ?? throw new InvalidDataException("The community profile was missing.");
                ShowProfile(profile);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SocialAccountException error) when (error.Status == HttpStatusCode.NotFound && profileId == null && relationshipId == null &&
                ReferenceEquals(session, _socialSession))
            {
                if (token.IsCancellationRequested) return;
                await ShowLegacyProfile(error.IsUnknownRoute);
            }
            catch (Exception error) when (IsCommunityError(error) || error is FormatException)
            {
                if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not load this profile.");
            }
        }

        async Task ShowLegacyProfile(bool oldService)
        {
            try
            {
                var original = await client.GetProfile(session, token);
                var pixels = original.HasAvatar ? await client.GetAvatar(session, token) : null;
                if (_socialFriends == null)
                {
                    try { await RefreshSocialFriends(token); }
                    catch (Exception error) when (IsCommunityError(error)) { }
                }
                if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
                var avatar = pixels == null ? null : new CommunityMedia("application/octet-stream", Convert.ToBase64String(pixels));
                ShowProfile(new CommunityProfile(Guid.Empty, original.Username, original.Bio, avatar,
                    true, null, null, null, null, null, null), _socialFriends?.Friends);
                if (!token.IsCancellationRequested)
                    content.Children.Add(Label(oldService
                        ? "This service version does not support profile sharing or review links."
                        : "Profile sharing and review links are unavailable from this service.", muted: true));
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not load your profile.");
            }
        }

        void ShowProfile(CommunityProfile profile, SocialFriend[]? legacyFriends = null)
        {
            if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
            if (profile.Own) _communityPlayedAudience = profile.PlayedAudience ?? "private";
            content.Children.Clear();
            DisposePictures();
            var identity = new StackPanel { Spacing = 8 };
            var avatar = new SocialAvatarView(72);
            if (DecodeProfileAvatar(profile.Avatar) is { } pixels)
            {
                var image = SocialAvatarImage.Render(pixels);
                avatar.Show(image);
                pictures.Add(image);
            }
            var username = ProfileUsername(profile);
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { Heading(username) } };
            if (!String.IsNullOrWhiteSpace(profile.Bio)) labels.Children.Add(Label(profile.Bio, muted: true));
            var title = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 12, Children = { avatar, labels } };
            Grid.SetColumn(labels, 1);
            identity.Children.Add(title);
            content.Children.Add(identity);
            var recentlyPlayed = BuildRecentlyPlayed(profile);
            var friends = BuildProfileFriends(profile, legacyFriends);
            var communities = BuildActiveCommunities(profile);
            var primary = new StackPanel { Spacing = 12, Children = { recentlyPlayed } };
            var sections = new Grid { ColumnSpacing = 12, RowSpacing = 12, Children = { primary, friends, communities } };
            foreach (var section in sections.Children) section.VerticalAlignment = VerticalAlignment.Top;
            content.Children.Add(sections);
            sections.SizeChanged += (_, args) => PositionSections(args.NewSize.Width);
            PositionSections(content.Bounds.Width);
            RestoreCommunityScroll(content);

            void PositionSections(double width)
            {
                var useColumns = width >= 740;
                if (sections.ColumnDefinitions.Count == (useColumns ? 2 : 1)) return;
                if (useColumns)
                {
                    sections.Children.Remove(communities);
                    primary.Children.Add(communities);
                }
                else if (primary.Children.Remove(communities))
                {
                    sections.Children.Add(communities);
                }
                sections.ColumnDefinitions = ColumnDefinitions.Parse(useColumns ? "*,260" : "*");
                sections.RowDefinitions = RowDefinitions.Parse(useColumns ? "Auto" : "Auto,Auto,Auto");
                Grid.SetColumn(friends, useColumns ? 1 : 0);
                Grid.SetRow(friends, useColumns ? 0 : 1);
                Grid.SetRow(communities, 2);
            }
        }

        static string ProfileUsername(CommunityProfile profile) =>
            String.IsNullOrWhiteSpace(profile.Username) ? "Loosey player" : profile.Username;

        string? ProfileSharingMessage(CommunityProfile profile, bool? canView, string? audience, bool hasEntries, string section)
        {
            if (profile.Own || canView == true) return null;
            if (canView == false || audience == "private")
                return $"{ProfileUsername(profile)} prefers not to share {section}.";

            // Earlier services return the same empty array for an empty or withheld section.
            if (hasEntries || audience == "public" || audience == "friends" && relationshipId != null) return null;
            return audience == "friends" ? "Shared with friends only." : "Sharing information is unavailable.";
        }

        Control BuildRecentlyPlayed(CommunityProfile profile)
        {
            if (ProfileSharingMessage(profile, profile.CanViewRecentlyPlayed, profile.PlayedAudience,
                    profile.RecentlyPlayed is { Length: > 0 }, "recently played games") is { } message)
                return Section("Recently played", Label(message, muted: true));
            var rows = new StackPanel { Spacing = 9 };
            var nowUtc = DateTime.UtcNow;
            if (profile.Own)
            {
                var currentSessions = _sessions.CurrentTime();
                foreach (var game in _library.Games.Where(item => item.LastPlayedUtc <= nowUtc)
                    .OrderByDescending(item => item.LastPlayedUtc).Take(3))
                {
                    var published = profile.RecentlyPlayed?.FirstOrDefault(item =>
                        item.GameId == game.CurrentCommunityGameId || (game.SteamId > 0 && item.SteamAppId == (uint)game.SteamId));
                    var gameId = published?.GameId ?? game.CurrentCommunityGameId;
                    var activityReview = profile.Activity?.FirstOrDefault(item => item.GameId == gameId &&
                        (item.ActivityKind ?? item.Kind) == "review");
                    var seconds = game.RecentPlaySeconds(nowUtc, currentSessions.GetValueOrDefault(game.Id)) ??
                        published?.TwoWeekPlaySeconds;
                    rows.Children.Add(RecentGameRow(game.Title, game.SteamId, game, seconds, () => SelectGame(game), gameId,
                        published?.ReviewId ?? activityReview?.PostId, profile.Id != Guid.Empty ? game : null, ownProfile: true));
                }
            }
            else
            {
                foreach (var recent in (profile.RecentlyPlayed ?? []).Take(3))
                {
                    var local = _library.Games.FirstOrDefault(game => game.CurrentCommunityGameId == recent.GameId ||
                        (game.SteamId > 0 && recent.SteamAppId == (uint)game.SteamId));
                    var steamId = local?.SteamId ?? (recent.SteamAppId is > 0 and <= Int32.MaxValue ? (int)recent.SteamAppId.Value : 0);
                    rows.Children.Add(RecentGameRow(recent.Title, steamId, local,
                        recent.TwoWeekPlaySeconds, () => OpenHub(new CommunityHubLocation(recent.GameId)), recent.GameId, recent.ReviewId));
                }
            }
            if (rows.Children.Count == 0) rows.Children.Add(Label("No recently played games.", muted: true));
            return Section("Recently played", rows);
        }

        Control RecentGameRow(string title, int steamId, Game? local, long? seconds, Action navigate,
            Guid? gameId, Guid? reviewId, Game? ownGame = null, bool ownProfile = false)
        {
            var picture = new LandscapeGameCard
            {
                Width = 176,
                Title = title,
                LogoVerticalPosition = local?.EffectiveRecentLogoPosition ?? Game.CenteredLogoPosition,
                VerticalAlignment = VerticalAlignment.Top
            };
            AutomationProperties.SetName(picture, title);
            Click(picture, navigate);
            picture.DetachedFromVisualTree += (_, _) => ReleaseRecentlyPlayedMedia(picture);
            _ = LoadProfileArtwork();
            var gameTitle = Label(title);
            gameTitle.FontWeight = FontWeight.SemiBold;
            var duration = seconds switch
            {
                null when ownProfile => "No session history yet",
                null => "Unavailable",
                > 0 and < 60 => "Less than 1 min",
                _ => CommunityPlaytime(seconds.Value)
            };
            var labels = new StackPanel
            {
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { gameTitle, Label("Playtime last two weeks: " + duration, muted: true) }
            };
            if (gameId is { } id && reviewId is { } review)
                AddReviewLink(id, review);
            else if (ownGame != null)
                _ = FindOwnReview(ownGame, gameId);
            var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 10, Children = { picture, labels } };
            Grid.SetColumn(labels, 1);
            return row;

            async Task LoadProfileArtwork()
            {
                await LoadRecentlyPlayedMedia(picture, steamId, local?.CustomArtworkId, local?.CustomLogoId, token, profileLogos: true);
                if (steamId > 0 || gameId is not { } id || token.IsCancellationRequested ||
                    (picture.Artwork != null && picture.Logo != null)) return;
                try
                {
                    var result = await client.CommunityCommand<CommunityGameResult>(session, "catalogue",
                        new { action = "resolve", gameId = id }, token);
                    if (result.Game is not { SteamAppId: null } game || token.IsCancellationRequested) return;
                    var hero = LoadLayer(picture.Artwork == null && game.HasBanner, "banner");
                    var logo = LoadLayer(picture.Logo == null && game.HasLogo, "logo");
                    await Task.WhenAll(hero, logo);
                    var heroImage = await hero;
                    var logoImage = await logo;
                    if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession))
                    {
                        heroImage?.Dispose();
                        logoImage?.Dispose();
                        return;
                    }
                    if (heroImage != null) picture.Artwork = heroImage;
                    if (logoImage != null) picture.Logo = logoImage;

                    Task<Bitmap?> LoadLayer(bool missing, string kind) => missing
                        ? ReadCommunityArtwork(client, session, id, kind, token) : Task.FromResult<Bitmap?>(null);
                }
                catch (Exception error) when (IsCommunityError(error)) { }
            }

            void AddReviewLink(Guid targetGameId, Guid postId)
            {
                var link = ProfileLink("View review", () => OpenCommunityPost(new CommunityHubLocation(targetGameId, PostId: postId, Review: true)));
                link.Padding = new Thickness(0, 3);
                labels.Children.Add(link);
            }

            async Task FindOwnReview(Game game, Guid? knownGameId)
            {
                try
                {
                    var resolved = knownGameId ?? (game.SteamId > 0
                        ? (await client.CommunityCommand<CommunityGameResult>(session, "catalogue",
                            new { action = "resolve", steamAppId = game.SteamId, title = game.Title }, token)).Game?.Id
                        : null);
                    if (resolved is not { } canonicalId || token.IsCancellationRequested) return;
                    var response = await client.CommunityCommand<CommunityReviewResult>(session, "reviews",
                        new { action = "own", gameId = canonicalId }, token);
                    if (!token.IsCancellationRequested && ReferenceEquals(session, _socialSession) && response.Review is { } review)
                        AddReviewLink(canonicalId, review.Id);
                }
                catch (Exception error) when (IsCommunityError(error)) { }
            }

        }

        Control BuildActiveCommunities(CommunityProfile profile)
        {
            const string title = "Active in these communities";
            var entries = profile.ActiveCommunities;
            if (ProfileSharingMessage(profile, profile.CanViewActivity, profile.ActivityAudience,
                    entries is { Length: > 0 } || profile.Activity is { Length: > 0 }, "their community activity") is { } message)
                return Section(title, Label(message, muted: true));
            if (entries == null)
                return Section(title, Label("Active communities are unavailable from this service.", muted: true));
            var rows = new StackPanel { Spacing = 5 };
            foreach (var item in entries.Where(entry => entry != null && entry.GameId != Guid.Empty &&
                !String.IsNullOrWhiteSpace(entry.Title)).Take(6))
                rows.Children.Add(ActiveCommunityLink(item));
            if (rows.Children.Count == 0) rows.Children.Add(Label("No active communities in the last 90 days.", muted: true));
            return Section(title, rows);
        }

        Button ActiveCommunityLink(CommunityProfileCommunity community)
        {
            var image = new Image { Stretch = Stretch.Uniform };
            var fallback = Symbol("LG.Icon.Game", 19);
            image.PropertyChanged += (_, args) =>
            {
                if (args.Property == Image.SourceProperty) fallback.IsVisible = image.Source == null;
            };
            var icon = new Border
            {
                Classes = { "lg-game-icon" },
                Width = 26,
                Height = 26,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new Panel { Children = { fallback, image } }
            };
            icon.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ControlRadius"));
            var caption = Label(community.Title);
            caption.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(caption, 1);
            var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 8, Children = { icon, caption } };
            var link = ProfileLink(community.Title, () => OpenHub(new CommunityHubLocation(community.GameId)));
            link.Padding = new Thickness(0, 4);
            link.BorderThickness = new Thickness(0);
            caption.Bind(TextBlock.ForegroundProperty, this.GetResourceObservable("LG.Text"));
            AutomationProperties.SetName(link, community.Title);
            link.Content = row;

            var local = _library.Games.FirstOrDefault(game => game.CurrentCommunityGameId == community.GameId ||
                (game.SteamId > 0 && community.SteamAppId == (uint)game.SteamId));
            if (local != null)
            {
                image.Bind(Image.SourceProperty, new Binding(nameof(LibraryEntry.SidebarIcon)) { Source = GetEntry(local) });
            }
            else if (community.SteamAppId is > 0 and <= Int32.MaxValue)
            {
                _ = LoadSteamIcon((int)community.SteamAppId.Value);
            }
            return link;

            async Task LoadSteamIcon(int steamId)
            {
                try
                {
                    var cached = Path.Combine(_store.ArtworkDirectory, "icons", steamId.ToString(CultureInfo.InvariantCulture) + ".jpg");
                    var path = File.Exists(cached) ? cached : CanFetch ? await _steam.GetIcon(steamId, token) : null;
                    if (path == null) return;
                    var bitmap = await Task.Run(() => TryReadBitmap(path, 40), token);
                    if (bitmap == null) return;
                    if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession))
                    {
                        bitmap.Dispose();
                        return;
                    }
                    pictures.Add(bitmap);
                    image.Source = bitmap;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) when (IsArtworkError(error)) { }
            }
        }

        Control BuildProfileFriends(CommunityProfile profile, SocialFriend[]? legacyFriends)
        {
            if (ProfileSharingMessage(profile, profile.CanViewFriends, profile.FriendsAudience,
                    profile.Friends is { Length: > 0 }, "their friends list") is { } message)
                return Section("Friends", Label(message, muted: true));
            const double minimumColumnWidth = 180;
            var friends = new Grid { Name = "CommunityProfileFriends", ColumnSpacing = 12, RowSpacing = 5 };
            var visibleAvatars = new Queue<(SocialAvatarView View, Guid Id, bool Legacy)>();
            var loadingAvatars = false;
            var loadingPaused = false;
            if (legacyFriends != null)
            {
                foreach (var person in legacyFriends)
                    friends.Children.Add(FriendProfileRow(person.Username, person.Id, legacy: true, requestAvatar: person.HasAvatar));
            }
            foreach (var person in profile.Friends ?? [])
                friends.Children.Add(FriendProfileRow(person.Username, person.Id, legacy: false, requestAvatar: true));
            if (friends.Children.Count == 0) friends.Children.Add(Label("No friends to show.", muted: true));
            var section = Section("Friends", friends);
            if (profile.Own)
            {
                var manage = CommunityGalleryArrow("Manage friends", "LG.Icon.Settings");
                manage.Classes.Add("quiet");
                if (manage.Content is SymbolIcon icon && LucideIconCatalog.Find("users-round") is { } people)
                    icon.Data = people.Geometry;
                manage.Click += (_, _) => _ = ShowSocialFriends();
                var caption = new TextBlock { Text = "Friends", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                caption.Bind(TextBlock.FontSizeProperty, this.GetResourceObservable("LG.Font.17"));
                var header = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), Children = { caption, manage } };
                Grid.SetColumn(manage, 1);
                section.Header = header;
            }
            friends.SizeChanged += (_, args) => PositionFriends(args.NewSize.Width);
            PositionFriends(friends.Bounds.Width);
            return section;

            void PositionFriends(double width)
            {
                var columns = Math.Clamp((int)((width + friends.ColumnSpacing) / (minimumColumnWidth + friends.ColumnSpacing)),
                    1, friends.Children.Count);
                if (friends.ColumnDefinitions.Count == columns) return;
                friends.ColumnDefinitions = new ColumnDefinitions();
                for (var index = 0; index < columns; index++)
                    friends.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
                friends.RowDefinitions = new RowDefinitions();
                for (var index = 0; index < friends.Children.Count; index++)
                {
                    if (index % columns == 0) friends.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                    Grid.SetRow(friends.Children[index], index / columns);
                    Grid.SetColumn(friends.Children[index], index % columns);
                }
            }

            Control FriendProfileRow(string username, Guid id, bool legacy, bool requestAvatar)
            {
                var name = String.IsNullOrWhiteSpace(username) ? "Loosey player" : username;
                var avatar = new SocialAvatarView(34);
                AutomationProperties.SetName(avatar, name + " avatar");
                var caption = Label(name);
                caption.VerticalAlignment = VerticalAlignment.Center;
                var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 8, Children = { avatar, caption } };
                Grid.SetColumn(caption, 1);
                if (requestAvatar)
                    avatar.EffectiveViewportChanged += RequestVisibleAvatar;
                if (legacy) return row;

                var link = ProfileLink(name, () => OpenCommunityProfile(id));
                link.Padding = new Thickness(0, 4);
                AutomationProperties.SetName(link, name);
                link.Content = row;
                return link;

                void RequestVisibleAvatar(object? sender, EffectiveViewportChangedEventArgs args)
                {
                    if (loadingPaused || token.IsCancellationRequested ||
                        !args.EffectiveViewport.Intersects(new Rect(avatar.Bounds.Size))) return;
                    avatar.EffectiveViewportChanged -= RequestVisibleAvatar;
                    visibleAvatars.Enqueue((avatar, id, legacy));
                    if (!loadingAvatars) _ = LoadVisibleAvatars();
                }
            }

            async Task LoadVisibleAvatars()
            {
                loadingAvatars = true;
                try
                {
                    while (!token.IsCancellationRequested && visibleAvatars.TryDequeue(out var request))
                    {
                        try
                        {
                            var pixels = request.Legacy
                                ? await client.GetFriendAvatar(session, request.Id, token)
                                : DecodeProfileAvatar((await client.CommunityCommand<CommunityProfileResult>(session, "posts",
                                    new { action = "profile", profileId = request.Id, includeBanner = false }, token)).Profile?.Avatar);
                            if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
                            if (pixels == null) continue;
                            var image = SocialAvatarImage.Render(pixels);
                            pictures.Add(image);
                            request.View.Show(image);
                        }
                        catch (SocialAccountException error) when (error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
                        {
                            loadingPaused = true;
                            visibleAvatars.Clear();
                            return;
                        }
                        catch (Exception error) when (IsCommunityError(error) || error is FormatException) { }
                    }
                }
                finally
                {
                    loadingAvatars = false;
                }
            }
        }

        void DisposePictures()
        {
            foreach (var picture in pictures) picture.Dispose();
            pictures.Clear();
        }

        static Button ProfileLink(string title, Action navigate)
        {
            var link = ActionButton(title, navigate, "quiet");
            link.HorizontalContentAlignment = HorizontalAlignment.Left;
            return link;
        }
    }

    private Func<Guid, string, SocialAvatarView> CreateCommunityAuthorAvatars(
        SocialAccountsClient client, SocialSession session, CancellationToken token)
    {
        var avatars = new Dictionary<Guid, Task<byte[]?>>();
        var gate = new SemaphoreSlim(1);
        var loadingPaused = false;
        return Create;

        SocialAvatarView Create(Guid id, string name)
        {
            var view = new SocialAvatarView(24);
            AutomationProperties.SetName(view, name + " avatar");
            if (id == Guid.Empty) return view;

            WriteableBitmap? picture = null;
            view.EffectiveViewportChanged += LoadVisibleAvatar;
            view.DetachedFromVisualTree += (_, _) =>
            {
                view.Show(null);
                picture?.Dispose();
                picture = null;
            };
            return view;

            async void LoadVisibleAvatar(object? sender, EffectiveViewportChangedEventArgs args)
            {
                if (token.IsCancellationRequested || !args.EffectiveViewport.Intersects(new Rect(view.Bounds.Size))) return;
                view.EffectiveViewportChanged -= LoadVisibleAvatar;
                if (!avatars.TryGetValue(id, out var load))
                {
                    load = LoadAvatar(id);
                    if (avatars.Count < 64) avatars.Add(id, load);
                }
                if (await load is { } pixels && !token.IsCancellationRequested &&
                    view.IsAttachedToVisualTree() && ReferenceEquals(session, _socialSession))
                {
                    picture = SocialAvatarImage.Render(pixels);
                    view.Show(picture);
                }
            }
        }

        async Task<byte[]?> LoadAvatar(Guid id)
        {
            try
            {
                await gate.WaitAsync(token);
                try
                {
                    if (loadingPaused || !ReferenceEquals(session, _socialSession)) return null;
                    var result = await client.CommunityCommand<CommunityProfileResult>(session, "posts",
                        new { action = "profile", profileId = id, includeBanner = false }, token);
                    return DecodeProfileAvatar(result.Profile?.Avatar);
                }
                finally { gate.Release(); }
            }
            catch (SocialAccountException error) when (error.Status is HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests)
            {
                loadingPaused = true;
                return null;
            }
            catch (Exception error) when (IsCommunityError(error) || error is FormatException or OperationCanceledException)
            {
                return null;
            }
        }
    }

    private static byte[]? DecodeProfileAvatar(CommunityMedia? avatar)
    {
        if (avatar is not { MediaType: "application/octet-stream" } ||
            avatar.Data.Length != ((SocialAccountsClient.AvatarPixelBytes + 2) / 3) * 4) return null;
        var pixels = Convert.FromBase64String(avatar.Data);
        return pixels.Length == SocialAccountsClient.AvatarPixelBytes ? pixels : null;
    }

    private Control BuildCommunityProfileSettings()
    {
        var content = new StackPanel { Spacing = 10 };
        var status = Label("Loading profile sharing…", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        content.Children.Add(status);
        if (_socialAccounts is not { } client || _socialSession is not { } session || _socialFriendsLifetime is not { } account)
        {
            status.Text = "Sign in to edit your profile sharing.";
            return Section("Profile sharing", content);
        }
        var lifetime = CancellationTokenSource.CreateLinkedTokenSource(account.Token);
        var token = lifetime.Token;
        content.DetachedFromVisualTree += (_, _) =>
        {
            lifetime.Cancel();
            lifetime.Dispose();
        };
        _ = Load();
        return Section("Profile sharing", content);

        async Task Load()
        {
            try
            {
                var response = await client.CommunityCommand<CommunityProfileResult>(session, "posts",
                    new { action = "profile", includeBanner = false }, token);
                if (token.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
                ShowControls(response.Profile);
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not load your sharing preferences.");
            }
        }

        void ShowControls(CommunityProfile profile)
        {
            var played = profile.PlayedAudience ?? "private";
            var activity = profile.ActivityAudience ?? "private";
            var friends = profile.FriendsAudience ?? "private";
            _communityPlayedAudience = played;
            var rows = new StackPanel { Spacing = 10 };
            rows.Children.Add(Audience("Recently played", played, value => played = value));
            rows.Children.Add(Audience("Community activity", activity, value => activity = value));
            rows.Children.Add(Audience("Friends list", friends, value => friends = value));
            var save = ActionButton("Save profile sharing", null, "primary");
            save.Click += async (_, _) =>
            {
                rows.IsEnabled = false;
                status.Text = "Saving profile sharing…";
                try
                {
                    await client.CommunityCommand<CommunityAcknowledgement>(session, "posts", new
                    {
                        action = "profile_settings", playedAudience = played, activityAudience = activity, friendsAudience = friends
                    }, token);
                    if (token.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
                    _communityPlayedAudience = played;
                    status.Text = "Profile sharing saved.";
                }
                catch (Exception error) when (IsCommunityError(error))
                {
                    if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not save your sharing preferences.");
                }
                finally
                {
                    if (!token.IsCancellationRequested) rows.IsEnabled = true;
                }
            };
            rows.Children.Add(save);
            content.Children.Insert(0, rows);
            status.Text = "";
        }

        Control Audience(string label, string current, Action<string> choose) => PreferenceRow(label,
            BuildChoicePicker(label, new[] { "private", "friends", "public" }, current, value => value switch
            {
                "friends" => "Friends only",
                "public" => "Signed-in players",
                _ => "Only me"
            }, value =>
            {
                choose(value);
                return true;
            }));
    }
}
