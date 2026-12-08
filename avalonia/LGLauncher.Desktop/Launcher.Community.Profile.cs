using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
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
                var response = await client.CommunityCommand<CommunityProfileResult>(session, "posts",
                    new { action = "profile", profileId, relationshipId, includeBanner = false }, token);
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
            if (profile.Avatar is { MediaType: "application/octet-stream" } avatarMedia &&
                avatarMedia.Data.Length == ((SocialAccountsClient.AvatarPixelBytes + 2) / 3) * 4)
            {
                var pixels = Convert.FromBase64String(avatarMedia.Data);
                if (pixels.Length == SocialAccountsClient.AvatarPixelBytes)
                {
                    var image = SocialAvatarImage.Render(pixels);
                    avatar.Show(image);
                    pictures.Add(image);
                }
            }
            var username = String.IsNullOrWhiteSpace(profile.Username) ? "Loosey player" : profile.Username;
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { Heading(username) } };
            if (!String.IsNullOrWhiteSpace(profile.Bio)) labels.Children.Add(Label(profile.Bio, muted: true));
            var title = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 12, Children = { avatar, labels } };
            Grid.SetColumn(labels, 1);
            identity.Children.Add(title);
            content.Children.Add(identity);
            var primary = new StackPanel { Spacing = 12 };
            var social = new StackPanel { Spacing = 12 };
            AddRecentlyPlayed(profile, primary);
            AddCommunityActivity(profile, primary);
            AddProfileFriends(profile, social, legacyFriends);
            var sections = new Grid { ColumnSpacing = 12, RowSpacing = 12, Children = { primary, social } };
            content.Children.Add(sections);
            sections.SizeChanged += (_, args) => PositionSections(args.NewSize.Width);
            PositionSections(content.Bounds.Width);
            RestoreCommunityScroll(content);

            void PositionSections(double width)
            {
                var hasBothColumns = width >= 740 && primary.Children.Count > 0 && social.Children.Count > 0;
                var columns = hasBothColumns ? 2 : 1;
                if (sections.ColumnDefinitions.Count == columns && sections.RowDefinitions.Count != 0) return;
                sections.ColumnDefinitions = ColumnDefinitions.Parse(hasBothColumns ? "*,260" : "*");
                sections.RowDefinitions = RowDefinitions.Parse(hasBothColumns ? "Auto" : "Auto,Auto");
                Grid.SetColumn(social, hasBothColumns ? 1 : 0);
                Grid.SetRow(social, hasBothColumns ? 0 : 1);
                sections.RowSpacing = primary.Children.Count > 0 && social.Children.Count > 0 ? 12 : 0;
            }
        }

        void AddRecentlyPlayed(CommunityProfile profile, StackPanel destination)
        {
            var rows = new StackPanel { Spacing = 9 };
            var nowUtc = DateTime.UtcNow;
            if (profile.Own)
            {
                foreach (var game in _library.Games.Where(item => item.LastPlayedUtc <= nowUtc)
                    .OrderByDescending(item => item.LastPlayedUtc).Take(3))
                {
                    var published = profile.RecentlyPlayed?.FirstOrDefault(item =>
                        item.GameId == game.CurrentCommunityGameId || (game.SteamId > 0 && item.SteamAppId == (uint)game.SteamId));
                    var gameId = published?.GameId ?? game.CurrentCommunityGameId;
                    var activityReview = profile.Activity?.FirstOrDefault(item => item.GameId == gameId &&
                        (item.ActivityKind ?? item.Kind) == "review");
                    rows.Children.Add(RecentGameRow(game.Title, game.SteamId, game.CustomArtworkId, game.Archive != null,
                        game.RecentPlaySeconds(nowUtc), () => SelectGame(game), gameId,
                        published?.ReviewId ?? activityReview?.PostId, profile.Id != Guid.Empty ? game : null));
                }
            }
            else
            {
                foreach (var recent in (profile.RecentlyPlayed ?? []).Take(3))
                {
                    var local = _library.Games.FirstOrDefault(game => game.CurrentCommunityGameId == recent.GameId ||
                        (game.SteamId > 0 && recent.SteamAppId == (uint)game.SteamId));
                    var steamId = local?.SteamId ?? (recent.SteamAppId is > 0 and <= Int32.MaxValue ? (int)recent.SteamAppId.Value : 0);
                    rows.Children.Add(RecentGameRow(recent.Title, steamId, local?.CustomArtworkId, local?.Archive != null,
                        recent.TwoWeekPlaySeconds, () => OpenHub(new CommunityHubLocation(recent.GameId)), recent.GameId, recent.ReviewId));
                }
            }
            if (rows.Children.Count > 0 || profile.Own)
            {
                if (rows.Children.Count == 0) rows.Children.Add(Label("No recently played games.", muted: true));
                destination.Children.Add(Section("Recently played", rows));
            }
        }

        Control RecentGameRow(string title, int steamId, string? artworkId, bool archived, long? seconds, Action navigate,
            Guid? gameId, Guid? reviewId, Game? ownGame = null)
        {
            var image = new Image { Stretch = Stretch.UniformToFill, IsVisible = false };
            var placeholder = Symbol("LG.Icon.Game", 24);
            var picture = new Border
            {
                Width = 96, Height = 54, ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top,
                Child = new Grid { Children = { placeholder, image } }
            };
            picture.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.ArtworkInsetRadius"));
            picture.Bind(Border.BackgroundProperty, this.GetResourceObservable("LG.SurfaceRaised"));
            var titleButton = ProfileLink(title, navigate);
            titleButton.Padding = new Thickness(0, 3);
            var duration = seconds switch
            {
                null => "Unavailable",
                > 0 and < 60 => "Less than 1 min",
                _ => CommunityPlaytime(seconds.Value)
            };
            var labels = new StackPanel
            {
                Spacing = 2,
                Children = { titleButton, Label("Playtime last two weeks: " + duration, muted: true) }
            };
            if (gameId is { } id && reviewId is { } review)
                AddReviewLink(id, review);
            else if (ownGame != null)
                _ = FindOwnReview(ownGame, gameId);
            var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"), ColumnSpacing = 10, Children = { picture, labels } };
            Grid.SetColumn(labels, 1);
            _ = LoadArtwork();
            return row;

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

            async Task LoadArtwork()
            {
                try
                {
                    var bitmap = await LoadRecentlyPlayedArtwork(steamId, artworkId, archived, 288, 162, token);
                    if (bitmap == null) return;
                    if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession))
                    {
                        bitmap.Dispose();
                        return;
                    }
                    pictures.Add(bitmap);
                    image.Source = bitmap;
                    image.IsVisible = true;
                    placeholder.IsVisible = false;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
        }

        void AddCommunityActivity(CommunityProfile profile, StackPanel destination)
        {
            var rows = new StackPanel { Spacing = 5 };
            foreach (var item in profile.Activity ?? [])
            {
                var action = item.ActivityKind ?? item.Kind;
                var label = action switch
                {
                    "review" => "Reviewed",
                    "comment" or "review_comment" => "Commented on",
                    "poll_vote" => "Voted in",
                    _ => "Posted"
                };
                rows.Children.Add(ProfileLink($"{label} · {item.Title}", () => OpenCommunityPost(new CommunityHubLocation(
                    item.GameId, PostId: item.PostId, Review: item.Kind == "review"))));
            }
            if (rows.Children.Count > 0 || profile.Own)
            {
                if (rows.Children.Count == 0) rows.Children.Add(Label("No community activity.", muted: true));
                destination.Children.Add(Section("Community activity", rows));
            }
        }

        void AddProfileFriends(CommunityProfile profile, StackPanel destination, SocialFriend[]? legacyFriends)
        {
            var friends = new StackPanel { Spacing = 5 };
            if (legacyFriends != null)
            {
                foreach (var person in legacyFriends)
                    friends.Children.Add(Label(DisplayName(person.Username)));
            }
            foreach (var person in profile.Friends ?? [])
                friends.Children.Add(ProfileLink(DisplayName(person.Username), () => OpenCommunityProfile(person.Id)));
            if (friends.Children.Count > 0 || profile.Own)
            {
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
                destination.Children.Add(section);
            }

            static string DisplayName(string username) => String.IsNullOrWhiteSpace(username) ? "Loosey player" : username;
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
