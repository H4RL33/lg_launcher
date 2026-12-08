using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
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
                    new { action = "profile", profileId, relationshipId }, token);
                if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
                var profile = response.Profile ?? throw new InvalidDataException("The community profile was missing.");
                await ShowProfile(profile);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (SocialAccountException error) when (error.Status == HttpStatusCode.NotFound && profileId == null && relationshipId == null &&
                ReferenceEquals(session, _socialSession))
            {
                if (token.IsCancellationRequested) return;
                await ShowLegacyProfile();
            }
            catch (Exception error) when (IsCommunityError(error) || error is FormatException)
            {
                if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not load this profile.");
            }
        }

        async Task ShowLegacyProfile()
        {
            try
            {
                var original = await client.GetProfile(session, token);
                var pixels = original.HasAvatar ? await client.GetAvatar(session, token) : null;
                if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
                var avatar = pixels == null ? null : new CommunityMedia("application/octet-stream", Convert.ToBase64String(pixels));
                await ShowProfile(new CommunityProfile(Guid.Empty, original.Username, original.Bio, avatar, null,
                    true, null, null, null, null, null, null));
                if (!token.IsCancellationRequested) content.Children.Add(Label("Community profile sharing is unavailable on this service.", muted: true));
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not load your profile.");
            }
        }

        async Task ShowProfile(CommunityProfile profile)
        {
            byte[]? banner = null;
            if (profile.Banner is { MediaType: SocialAccountsClient.AvifMediaType } source && source.Data.Length <= 1_335_000)
            {
                try
                {
                    banner = await Task.Run(() => CommunityScreenshotImage.AvifPreview(Convert.FromBase64String(source.Data)), token);
                }
                catch (Exception error) when (IsCommunityError(error) || error is FormatException) { }
            }
            if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession)) return;
            if (profile.Own) _communityPlayedAudience = profile.PlayedAudience ?? "private";
            content.Children.Clear();
            DisposePictures();
            var identity = new StackPanel { Spacing = 8 };
            if (banner != null)
            {
                using var bytes = new MemoryStream(banner, writable: false);
                var bitmap = new Bitmap(bytes);
                pictures.Add(bitmap);
                var bannerFrame = new Border
                {
                    ClipToBounds = true, Height = 174,
                    Child = new Image { Source = bitmap, Stretch = Stretch.UniformToFill }
                };
                bannerFrame.Bind(Border.CornerRadiusProperty, this.GetResourceObservable("LG.PanelRadius"));
                identity.Children.Add(bannerFrame);
            }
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
            if (profile.Own)
            {
                var actions = new WrapPanel { ItemSpacing = 8, LineSpacing = 6 };
                actions.Children.Add(ActionButton("Edit profile", async () =>
                {
                    await ShowSocialTools();
                    if (!token.IsCancellationRequested) await Load();
                }));
                actions.Children.Add(ActionButton("Manage friends", () => _ = ShowSocialFriends(), "quiet"));
                actions.Children.Add(ActionButton("Social settings", () => Navigate(Page.SocialSettings), "quiet"));
                identity.Children.Add(actions);
            }
            content.Children.Add(identity);
            var primary = new StackPanel { Spacing = 12 };
            var social = new StackPanel { Spacing = 12 };
            AddRecentlyPlayed(profile, primary);
            AddCommunityActivity(profile, primary);
            AddProfileFriends(profile, social);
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
            var rows = new StackPanel { Spacing = 5 };
            if (profile.Own)
            {
                foreach (var game in _library.Games.Where(item => item.LastPlayedUtc.HasValue)
                    .OrderByDescending(item => item.LastPlayedUtc).Take(12))
                {
                    rows.Children.Add(ProfileLink(game.Title, () => SelectGame(game)));
                }
            }
            else
            {
                foreach (var recent in profile.RecentlyPlayed ?? [])
                    rows.Children.Add(ProfileLink(recent.Title, () => OpenHub(new CommunityHubLocation(recent.GameId))));
            }
            if (rows.Children.Count > 0 || profile.Own)
            {
                if (rows.Children.Count == 0) rows.Children.Add(Label("No recently played games.", muted: true));
                destination.Children.Add(Section("Recently played", rows));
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

        void AddProfileFriends(CommunityProfile profile, StackPanel destination)
        {
            var friends = new StackPanel { Spacing = 5 };
            foreach (var person in profile.Friends ?? [])
            {
                var name = String.IsNullOrWhiteSpace(person.Username) ? "Loosey player" : person.Username;
                friends.Children.Add(ProfileLink(name, () => OpenCommunityProfile(person.Id)));
            }
            if (friends.Children.Count > 0 || profile.Own)
            {
                if (friends.Children.Count == 0) friends.Children.Add(Label("No friends to show.", muted: true));
                destination.Children.Add(Section("Friends", friends));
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
                var response = await client.CommunityCommand<CommunityProfileResult>(session, "posts", new { action = "profile" }, token);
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
            var bannerName = Label(profile.Banner == null ? "No profile banner" : "Profile banner saved", muted: true);
            CommunityMedia? banner = null;
            var bannerChanged = false;
            var remove = ActionButton("Remove banner", null, "quiet");
            remove.IsEnabled = profile.Banner != null;
            remove.Click += (_, _) =>
            {
                bannerChanged = true;
                banner = null;
                remove.IsEnabled = false;
                bannerName.Text = "Banner will be removed when saved.";
            };
            var choose = ActionButton("Choose banner…", async () =>
            {
                rows.IsEnabled = false;
                try
                {
                    var path = await PickLocalPath("Choose a profile banner", null, AvatarFiles);
                    if (path == null || token.IsCancellationRequested) return;
                    var prepared = await Task.Run(() => EncodeCommunityAttachment(path, token), token);
                    if (token.IsCancellationRequested) return;
                    if (prepared.MediaType != SocialAccountsClient.AvifMediaType)
                        throw new InvalidDataException("Choose an SDR banner.");
                    banner = prepared;
                    bannerChanged = true;
                    remove.IsEnabled = true;
                    bannerName.Text = Path.GetFileName(path);
                    status.Text = "";
                }
                catch (Exception error) when (IsCommunityError(error) || IsArtworkError(error))
                {
                    if (!token.IsCancellationRequested) status.Text = "Could not prepare the banner. Choose a smaller PNG or JPEG.";
                }
                finally
                {
                    if (!token.IsCancellationRequested) rows.IsEnabled = true;
                }
            });
            rows.Children.Add(SettingsActionRow(bannerName, Actions(choose, remove)));
            var save = ActionButton("Save profile sharing", null, "primary");
            save.Click += async (_, _) =>
            {
                rows.IsEnabled = false;
                status.Text = "Saving profile sharing…";
                try
                {
                    var command = new Dictionary<string, object?>
                    {
                        ["action"] = "profile_settings", ["playedAudience"] = played, ["activityAudience"] = activity,
                        ["friendsAudience"] = friends
                    };
                    if (bannerChanged) command["banner"] = banner;
                    await client.CommunityCommand<CommunityAcknowledgement>(session, "posts", command, token);
                    if (token.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
                    _communityPlayedAudience = played;
                    bannerChanged = false;
                    bannerName.Text = remove.IsEnabled ? "Profile banner saved" : "No profile banner";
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
