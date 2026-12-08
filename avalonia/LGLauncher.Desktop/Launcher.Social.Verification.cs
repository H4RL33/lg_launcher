using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LGLauncher.Components;
using SkiaSharp;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifySocialTools(string preview)
    {
        var profile = Path.Combine(Program.DataDirectory, "library.json");
        var originalProfile = await File.ReadAllTextAsync(profile);
        var captures = Path.GetDirectoryName(preview)!;
        Require(!SocialProfileButton.IsVisible, "The titlebar profile widget was visible without a service endpoint.");
        var sourceAvatar = Path.Combine(captures, "avatar-source.png");
        var largeAvatar = Path.Combine(captures, "avatar-too-large.png");
        using (var image = new SKBitmap(4608, 96))
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint { Color = new SKColor(250, 206, 121), IsAntialias = true })
        {
            canvas.Clear(new SKColor(102, 49, 199));
            canvas.DrawCircle(image.Width / 2f, image.Height / 2f, 33, paint);
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            await File.WriteAllBytesAsync(sourceAvatar, encoded.ToArray());
        }
        await File.WriteAllBytesAsync(largeAvatar, new byte[SocialAccountsClient.AvatarFileLimit]);
        var avatarPaths = new Queue<string>([largeAvatar, sourceAvatar]);
        Navigate(Page.Settings);
        UpdateLayout();
        Require(SocialSettingsRow() != null, "Social settings were unavailable without a service endpoint.");
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var workArea = screen?.WorkingArea.Size.ToSize(screen.Scaling);
        var sizes = new[] { (730, 510), (1230, 805), (1600, 900) }
            .Select(size => (Math.Min(size.Item1, (int)(workArea?.Width ?? 1616) - 16),
                Math.Min(size.Item2, (int)(workArea?.Height ?? 916) - 16)))
            .Distinct().ToArray();
        foreach (var (width, height) in sizes)
        {
            await ResizeWindow(width, height);
            Capture(Path.Combine(captures, $"settings-index-{width}.png"));
        }

        var numbers = new Queue<string>(["0027418300495310", "0030123456789102", "0093154802115732"]);
        using var fixture = new SocialAccountsFixture(null, numbers.Dequeue);
        var endpoint = new Uri("https://social.fixture/");
        _socialAccounts = new SocialAccountsClient(endpoint, fixture);
        RestoreSocialSession(endpoint);
        UpdateSocialWidget();
        Press(SocialSettingsRow()!);
        UpdateLayout();
        Require(_page == Page.SocialSettings && ActiveModDialog == null && SocialToggle().IsChecked == true,
            "The Social settings row did not open its preference page.");
        Require(PageBody.GetVisualDescendants().OfType<HeaderedContentControl>().Any(panel =>
                Equals(panel.Header, "Account") && panel.Classes.Contains("lg-section") &&
                panel.GetVisualDescendants().Contains(SocialToggle())),
            "The Social switch was outside the shared settings panel.");
        Require(SocialProfileButton.IsVisible && _socialWidgetUsername?.Text == "Sign in" &&
            _socialWidgetChevron?.IsVisible == false && fixture.RequestCount == 0,
            "The signed-out widget did not offer sign-in without contacting the service.");
        foreach (var (width, height) in sizes)
        {
            await ResizeWindow(width, height);
            Require(SocialToggle().IsEffectivelyVisible && SocialProfileButton.IsEffectivelyVisible,
                "Social settings or titlebar sign-in was unavailable after resizing.");
            Capture(Path.Combine(captures, $"social-settings-{width}.png"));
        }
        Press(SocialProfileButton);
        await WaitFor(() => ActiveModDialog is { } signIn && signIn.GetVisualDescendants().OfType<TextBox>().Any(input =>
            AutomationProperties.GetName(input) == "Private sign-in number"),
            "Titlebar sign-in did not open the account form.");
        Require(fixture.RequestCount == 0, "Opening the account form made a service request.");
        ActiveModDialog!.Close();
        DataTransfer? copied = null;
        var opened = ShowSocialTools(data =>
        {
            copied = data;
            return Task.CompletedTask;
        }, () => Task.FromResult<string?>(avatarPaths.Dequeue()));
        UpdateLayout();
        Require(ActiveModDialog is { } && fixture.RequestCount == 0, "Opening Social Tools contacted the service.");
        var dialog = ActiveModDialog!;
        Require(FieldNamed("Private sign-in number") is { PasswordChar: not '\0', IsUndoEnabled: false },
            "The private sign-in input was not masked.");
        Capture(Path.Combine(captures, "social-sign-in.png"));
        Press(ActionNamed("Create account"));
        await WaitFor(() => EnrollmentNumber()?.Text == "0027-4183-0049-5310" && fixture.RequestCount == 2,
            "Social Tools did not activate automatically and show the grouped number.");
        var copy = dialog.GetVisualDescendants().OfType<Button>()
            .Single(button => AutomationProperties.GetName(button) == "Copy private sign-in number");
        Press(copy);
        await WaitFor(() => VisibleStatus("Number copied."), "Social Tools did not confirm the copy.");
        var item = copied?.Items.Single();
        var copiedNumber = item?.TryGetRaw(DataFormat.Text) as string;
        Require(copiedNumber == "0027-4183-0049-5310" && fixture.RequestCount == 2,
            "Copy did not publish the exact sign-in number without a service request.");
        if (OperatingSystem.IsWindows())
            Require(item!.TryGetRaw(DataFormat.CreateBytesPlatformFormat(PrivateClipboardFormat)) is byte[],
                "Copy did not mark the sign-in number for exclusion from Windows clipboard history.");
        foreach (var (width, height) in sizes)
        {
            await Resize(width, height);
            Require(copy.IsEffectivelyVisible && ActionNamed("Continue to profile").IsEffectivelyVisible,
                "The copy or profile action was unavailable after resizing.");
            Capture(Path.Combine(captures, $"social-enrollment-{width}.png"));
        }
        Press(ActionNamed("Continue to profile"));
        await WaitFor(() => FieldNamed("Username") != null && _socialProfile?.FriendCode is { Length: > 0 },
            "Social Tools did not display the activated profile.");
        var code = _socialProfile!.FriendCode;
        Require(code is { Length: 9 } && code.All(char.IsAsciiDigit) && EnrollmentNumber() == null,
            "The profile must use a nine-digit friend code and keep the private number hidden.");
        FieldNamed("Username")!.Text = "Fixture Player";
        FieldNamed("Bio")!.Text = "A local Social Tools fixture.";
        Press(AvatarAction("Choose avatar…"));
        await WaitFor(() => VisibleStatus("Choose an image under 100 KB."), "The exact size limit was accepted.");
        Press(AvatarAction("Choose avatar…"));
        await WaitFor(() => VisibleStatus("Avatar ready to save."), "A small PNG with a wide source was rejected.");
        Press(ActionNamed("Save profile"));
        await WaitFor(() => VisibleStatus("Profile saved."), "Social Tools did not report the profile save.");
        var profileBytes = SocialAccountsClient.AvatarPixelBytes + "Fixture PlayerA local Social Tools fixture.".Length;
        await WaitFor(() => dialog.GetVisualDescendants().OfType<ProgressBar>().Any(bar =>
            bar.Value == profileBytes && bar.Maximum == 1_000_000_000 &&
            AutomationProperties.GetName(bar) == "Account storage usage"),
            "Profile storage did not include the saved avatar and profile text in the 1 GB allowance.");
        Require(SocialProfileButton.IsVisible && _socialWidgetUsername?.Text == "Fixture Player" &&
            _socialAvatar != null && AvatarAction("Remove avatar").IsEnabled, "The saved profile did not update the titlebar widget.");
        Resources["LG.ControlRadius"] = new CornerRadius(4);
        UpdateLayout();
        Require(_socialWidgetAvatar?.CornerRadius.TopLeft == 4 &&
            dialog.GetVisualDescendants().OfType<SocialAvatarView>().Single().CornerRadius.TopLeft == 4,
            "The titlebar and profile avatars did not adopt the widget corner radius.");
        ApplyWidgetTheme();
        foreach (var (width, height) in sizes)
        {
            await Resize(width, height);
            Require(ActionNamed("Save profile").IsEffectivelyVisible, "The save action was unavailable after resizing.");
            Capture(Path.Combine(captures, $"social-profile-{width}.png"));
        }
        fixture.DropNextProfileResponse();
        FieldNamed("Bio")!.Text = "The service received this edit.";
        Press(ActionNamed("Save profile"));
        await WaitFor(() => VisibleStatus("The save response was interrupted. Review the latest values.") &&
            FieldNamed("Bio")?.Text == "The service received this edit.",
            "Social Tools did not refetch a profile after a lost save response.");
        Press(ActionNamed("Sign out"));
        await WaitFor(() => VisibleStatus("Signed out."), "Social Tools did not report sign-out.");
        if (OperatingSystem.IsWindows())
            Require(new SocialSessionStore(Program.DataDirectory, endpoint).Load() == null,
                "Signing out kept a saved credential.");
        FieldNamed("Private sign-in number")!.Text = copiedNumber;
        Press(ActionNamed("Sign in"));
        await WaitFor(() => FieldNamed("Username")?.Text == "Fixture Player" && _socialProfile?.FriendCode == code,
            "Signing in did not restore the same profile.");
        Require(_socialAvatar != null, "Signing in did not reload the saved avatar.");
        dialog.Close();
        await opened;
        var client = _socialAccounts!;
        if (OperatingSystem.IsWindows())
        {
            var signedIn = _socialSession!;
            var store = new SocialSessionStore(Program.DataDirectory, endpoint);
            Require(store.Load()?.AccessToken == signedIn.AccessToken &&
                new SocialSessionStore(Program.DataDirectory, new Uri("https://other.fixture/")).Load() == null,
                "Sign-in was not saved for the current profile and endpoint only.");
            SetSocialSession(null, remember: false);
            RestoreSocialSession(endpoint);
            Require(_socialSession?.AccessToken == signedIn.AccessToken && _socialWidgetUsername?.Text == "Account",
                "Reopening the launcher did not restore the Windows session.");
            await RefreshSocialFriends(CancellationToken.None);
            await WaitFor(() => _socialWidgetUsername?.Text == "Fixture Player" && _socialAvatar != null,
                "The restored session did not load the account name and avatar.");
        }
        var peerOffer = await client.BeginEnrollment(CancellationToken.None);
        var peer = await client.Activate(peerOffer, CancellationToken.None);
        var peerProfile = await client.GetProfile(peer, CancellationToken.None);
        var peerPixels = await SocialAvatarImage.Import(sourceAvatar, CancellationToken.None);
        await client.SaveProfile(peer, peerProfile.Revision, "Fixture Friend", "", CancellationToken.None, new(peerPixels));
        foreach (var (width, height) in sizes)
        {
            await ResizeWindow(width, height);
            var menu = OpenMenu();
            Require(menu.Items.Count == 4 && menu.Items[2] is Separator, "Sign out was not separated from the profile links.");
            await WaitFor(() => menu is FrostedContextMenu { RevealProgress: 1 }, "The account menu did not finish opening.");
            CaptureControl(menu, Path.Combine(captures, $"social-menu-{width}.png"));
            menu.Close();
            await WaitFor(() => !menu.IsOpen, "The account menu did not close.");
            Capture(Path.Combine(captures, $"social-widget-{width}.png"));
        }
        SelectMenu(OpenMenu(), "Friends");
        await WaitFor(() => ActiveModDialog is { } friends &&
            friends.GetVisualDescendants().OfType<TextBox>().Any(field => field.Text == code),
            "The Friends menu did not open the shareable code view.");
        Require(ActiveModDialog!.GetVisualDescendants().OfType<TextBox>().Any(field =>
            AutomationProperties.GetName(field) == "Friend code to add"), "Friends did not provide a request field.");
        await VerifyFriends(ActiveModDialog!, client, peer, peerProfile.FriendCode, code);
        ActiveModDialog!.Close();
        Press(OpenNotifications);
        await WaitFor(() => IsFooterFlyoutOpen(OpenNotifications) && StatusFlyout.Content is Control history &&
            history.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                label.IsEffectivelyVisible && label.Text == "Fixture Friend started playing"),
            "The friend's game alert did not appear in the notification flyout.");
        CaptureControl(StatusFlyout, Path.Combine(captures, "social-notification-history.png"));
        CloseFooterFlyout();
        Navigate(Page.SocialSettings);
        SelectMenu(OpenMenu(), "View profile");
        await WaitFor(() => _page == Page.CommunityProfile && ActiveModDialog == null &&
            PageBody.GetVisualDescendants().OfType<SocialAvatarView>().Any(),
            "The titlebar menu did not open a full profile page.");
        Capture(Path.Combine(captures, "social-profile-from-menu.png"));
        Require(ProfileEditHost.Content is Button edit && AutomationProperties.GetName(edit) == "Edit profile",
            "The own Profile header should offer the symbolic profile editor");
        Press((Button)ProfileEditHost.Content!);
        await WaitFor(() => ActiveModDialog is { } shown &&
            shown.GetVisualDescendants().OfType<SocialAvatarView>().Any(),
            "The profile page did not open editing.");
        dialog = ActiveModDialog!;
        Press(AvatarAction("Remove avatar"));
        Press(ActionNamed("Save profile"));
        await WaitFor(() => VisibleStatus("Profile saved.") && _socialAvatar == null,
            "Removing the avatar did not update the profile and titlebar.");
        Press(ActionNamed("Sign out"));
        await WaitFor(() => VisibleStatus("Signed out."), "Social Tools did not report sign-out.");
        fixture.DropNextActivationResponse();
        var beforeRecovery = fixture.RequestCount;
        Press(ActionNamed("Create account"));
        await WaitFor(() => EnrollmentNumber()?.Text == "0093-1548-0211-5732" && fixture.RequestCount == beforeRecovery + 3,
            "Social Tools did not recover an activated number after the response was lost.");
        dialog.Close();
        SelectMenu(OpenMenu(), "Sign out");
        await WaitFor(() => SocialProfileButton.IsVisible && _socialSession == null && _socialWidgetUsername?.Text == "Sign in",
            "Titlebar sign-out did not restore the sign-in action.");
        var requests = fixture.RequestCount;
        SetSocialSession(new SocialSession { AccessToken = "expired fixture", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Press(SocialProfileButton);
        Require(SocialProfileButton.IsVisible && _socialSession == null && fixture.RequestCount == requests &&
            SocialProfileButton.ContextMenu == null && ActiveModDialog is { },
            "An expired session could still open the account menu.");
        Require(await File.ReadAllTextAsync(profile) == originalProfile,
            "Social Tools changed the local library while working with the fixture.");
        dialog = ActiveModDialog!;
        await WaitFor(() => FieldNamed("Private sign-in number") != null, "The expired account did not reopen sign-in.");
        FieldNamed("Private sign-in number")!.Text = copiedNumber;
        Press(ActionNamed("Sign in"));
        await WaitFor(() => _socialSession != null && _page == Page.CommunityProfile && !DialogHost.HasModal,
            "Could not restore an active session and return to the full profile.");
        Navigate(Page.SocialSettings);
        UpdateLayout();
        var toggle = SocialToggle();
        toggle.IsChecked = false;
        Require(!SocialEnabled && !SocialProfileButton.IsVisible && _socialSession == null &&
            _socialFriends == null && _socialNotificationRecipient == null,
            "Disabling Social left the account widget, session, friends, or notifications active.");
        if (OperatingSystem.IsWindows())
            Require(new SocialSessionStore(Program.DataDirectory, endpoint).Load() == null,
                "Disabling Social kept a saved credential.");
        Require((await File.ReadAllTextAsync(profile)).Contains("\"DisableSocialTools\"", StringComparison.Ordinal),
            "Disabling Social did not save the preference.");
        Press(SocialProfileButton);
        Require(ActiveModDialog == null, "The hidden account button could still open the sign-in modal.");
        foreach (var (width, height) in sizes)
        {
            await ResizeWindow(width, height);
            Require(toggle.IsEffectivelyVisible && toggle.IsChecked == false,
                "The disabled Social switch was unavailable after resizing.");
            Capture(Path.Combine(captures, $"social-settings-disabled-{width}.png"));
        }
        toggle.IsChecked = true;
        Require(SocialEnabled && SocialProfileButton.IsVisible && _socialSession == null,
            "Re-enabling Social did not restore titlebar sign-in.");
        var previousClient = _socialAccounts;
        using var proofFixture = new SocialAccountsFixture(null, () => "8174002084329140") { RequireProofOfWork = true };
        using var proofClient = new SocialAccountsClient(new Uri("https://social.fixture/"), proofFixture);
        _socialAccounts = proofClient;
        var proofDialog = ShowSocialTools();
        await WaitFor(() => ActiveModDialog is { } form && form.Body.Children.OfType<TextBlock>().Any(label =>
            label.Text?.Contains("proof-of-work challenge", StringComparison.Ordinal) == true &&
            label.Text.Contains("CPU", StringComparison.Ordinal)), "The sign-in prompt did not explain proof of work.");
        dialog = ActiveModDialog!;
        foreach (var (width, height) in sizes)
        {
            await Resize(width, height);
            Require(ActionNamed("Create account").IsEffectivelyVisible && ActionNamed("Sign in").IsEffectivelyVisible,
                "The proof-of-work explanation overflowed the sign-in form.");
            Capture(Path.Combine(captures, $"social-proof-explanation-{width}.png"));
        }
        var reserveProof = proofFixture.HoldNextProofSubmission();
        Press(ActionNamed("Create account"));
        try
        {
            await WaitFor(ProofIsSubmitting, "The UIN enrollment did not solve and display proof progress.");
            Require(EnrollmentNumber() == null && ActionNamed("Close").IsEnabled && !ActionNamed("Create account").IsEnabled,
                "Enrollment exposed a number early or blocked cancellation while proving.");
            foreach (var (width, height) in sizes)
            {
                await Resize(width, height);
                Require(ProofIsSubmitting(), "Proof progress disappeared during resizing.");
                Capture(Path.Combine(captures, $"social-proof-enrollment-{width}.png"));
            }
        }
        finally { reserveProof.TrySetResult(); }
        await WaitFor(() => EnrollmentNumber()?.Text == "8174-0020-8432-9140" && _socialSession != null,
            "Enrollment did not issue and activate a UIN after verification.");
        Press(ActionNamed("Continue to profile"));
        await WaitFor(() => FieldNamed("Username") != null, "The proof-backed account did not open its profile.");
        Press(ActionNamed("Sign out"));
        await WaitFor(() => VisibleStatus("Signed out."), "The proof-backed account did not sign out.");
        FieldNamed("Private sign-in number")!.Text = "8174-0020-8432-9140";
        var signInProof = proofFixture.HoldNextProofSubmission();
        Press(ActionNamed("Sign in"));
        try
        {
            await WaitFor(ProofIsSubmitting, "Sign-in did not solve and display proof progress.");
            Require(_socialSession == null, "Sign-in completed before the service accepted proof.");
            Capture(Path.Combine(captures, "social-proof-sign-in-progress.png"));
        }
        finally { signInProof.TrySetResult(); }
        await WaitFor(() => FieldNamed("Username") != null && _socialSession != null,
            "Valid proof did not complete sign-in.");
        Press(ActionNamed("Sign out"));
        await WaitFor(() => VisibleStatus("Signed out."), "The second proof-backed session did not sign out.");
        dialog.Close();
        await proofDialog;
        _socialAccounts = previousClient;
        await VerifySocialGameDetails(captures, sizes);
        await VerifyCommunityHub(captures, sizes);
        Capture(preview);

        Button? SocialSettingsRow() => PageBody.Children.OfType<Button>()
            .SingleOrDefault(button => AutomationProperties.GetName(button) == "Social");
        ToggleSwitch SocialToggle() => PageBody.GetVisualDescendants().OfType<ToggleSwitch>()
            .Single(toggle => AutomationProperties.GetName(toggle) == "Enable Social");
        TextBox? FieldNamed(string name) => dialog.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(field => AutomationProperties.GetName(field) == name);
        TextBlock? EnrollmentNumber() => dialog.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(label => label.Name == "SocialEnrollmentNumber");
        Button ActionNamed(string text) => dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, text));
        Button AvatarAction(string text) => dialog.Body.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, text));
        bool VisibleStatus(string text) => dialog.Body.Children.OfType<TextBlock>()
            .Any(label => label.Text == text && label.IsEffectivelyVisible);
        bool ProofIsSubmitting() => VisibleStatus("Submitting proof of work…") &&
            dialog.Body.Children.OfType<ProgressBar>().Any(bar => bar.IsEffectivelyVisible && bar.Value == bar.Maximum);
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        ContextMenu OpenMenu()
        {
            Press(SocialProfileButton);
            Require(SocialProfileButton.ContextMenu is { IsOpen: true }, "The account dropdown did not open.");
            return SocialProfileButton.ContextMenu!;
        }

        static void SelectMenu(ContextMenu menu, string label)
        {
            var item = menu.Items.OfType<MenuItem>().Single(action => Equals(action.Header, label));
            menu.Close();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        }

        async Task Resize(int width, int height)
        {
            await ResizeWindow(width, height);
            Require(dialog.Bounds.Width <= ClientSize.Width && dialog.Bounds.Height <= ClientSize.Height,
                "The Social Tools dialog overflowed the window.");
        }

        async Task ResizeWindow(int width, int height)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Social Tools window did not resize.");
            UpdateLayout();
        }

        async Task VerifyFriends(ModalDialog view, SocialAccountsClient accounts, SocialSession friend, string friendCode, string ownCode)
        {
            var field = view.GetVisualDescendants().OfType<TextBox>().Single(input =>
                AutomationProperties.GetName(input) == "Friend code to add");
            field.Text = friendCode;
            Press(FindAction("Send request"));
            await WaitFor(() => ContainsText("Sent requests"), "Sending a friend request did not update Friends.");
            await WaitFor(HasAvatar, "The pending recipient's avatar did not display.");
            Capture(Path.Combine(captures, "social-friends-outgoing.png"));
            Require(!_notifications.Items.Any(item => item.Kind == LauncherNotificationKind.FriendRequestReceived),
                "Sending a request alerted its sender.");
            var pending = await accounts.SyncFriends(friend, new SocialPresence("online"), CancellationToken.None);
            var id = pending.Incoming.Single().Id;
            Require(pending.Friends.Length == 0, "A pending request appeared as an accepted friend.");
            await accounts.RemoveFriend(friend, id, CancellationToken.None);
            await accounts.SendFriendRequest(friend, ownCode, CancellationToken.None);
            await RefreshSocialFriends(CancellationToken.None);
            await WaitFor(() => ContainsText("Incoming requests") && ContainsText("Fixture Friend") && HasAvatar(),
                "The incoming friend request was not shown.");
            Require(_notifications.Items.Count(item => item.Kind == LauncherNotificationKind.FriendRequestReceived) == 1,
                "Receiving a request did not publish one alert.");
            foreach (var (width, height) in sizes)
            {
                await ResizeWindow(width, height);
                Require(FindAction("Accept").IsEffectivelyVisible && FindAction("Decline").IsEffectivelyVisible,
                    "The incoming request actions overflowed the Friends modal.");
                Capture(Path.Combine(captures, $"social-friends-incoming-{width}.png"));
            }
            Press(FindAction("Accept"));
            await WaitFor(() => ContainsText("Online"), "Accepting the request did not show the online friend.");
            Capture(Path.Combine(captures, "social-friends-online.png"));
            var shortGame = _library.Games[0];
            SocialGameStarted(shortGame);
            SocialGameEnded(shortGame.Id);
            Require(PeekSocialGameStart()?.Game == shortGame.Title && CurrentSocialPresence().Status != "playing",
                "A short game session lost its start before publication.");
            await RefreshSocialFriends(CancellationToken.None);
            var observed = await accounts.SyncFriends(friend, new SocialPresence("online"), CancellationToken.None);
            Require(observed.Events.Any(activity => activity.Game == shortGame.Title), "A short launch did not reach its accepted friend.");
            await RefreshSocialFriends(CancellationToken.None);
            observed = await accounts.SyncFriends(friend, new SocialPresence("online"), CancellationToken.None);
            Require(observed.Friends.Single().Status != "playing", "Presence stayed Playing after the game exited.");
            await accounts.SyncFriends(friend, new SocialPresence("away"), CancellationToken.None);
            await RefreshSocialFriends(CancellationToken.None);
            await WaitFor(() => ContainsText("Away (Inactive)"), "The friend did not become away.");
            Capture(Path.Combine(captures, "social-friends-away.png"));
            var play = new SocialPresence("playing", shortGame.Title, Guid.NewGuid());
            var beforeAlerts = _notifications.Items.Count(item => item.Kind == LauncherNotificationKind.FriendGameStarted);
            await accounts.SyncFriends(friend, play, CancellationToken.None);
            await RefreshSocialFriends(CancellationToken.None);
            await WaitFor(() => ContainsText($"Playing: {shortGame.Title}"), "The friend's game was not displayed.");
            Require(_notifications.Items.Count(item => item.Kind == LauncherNotificationKind.FriendGameStarted) == beforeAlerts + 1 &&
                _notifications.Items.Any(item => item.Kind == LauncherNotificationKind.FriendGameStarted &&
                    item.Title == "Fixture Friend started playing" && item.Detail == shortGame.Title),
                "A friend's game start did not reach notification history.");
            await accounts.SyncFriends(friend, play, CancellationToken.None);
            await RefreshSocialFriends(CancellationToken.None);
            Require(_notifications.Items.Count(item => item.Kind == LauncherNotificationKind.FriendGameStarted) == beforeAlerts + 1,
                "A repeated presence update created a duplicate notification.");
            foreach (var (width, height) in sizes)
            {
                await ResizeWindow(width, height);
                Require(view.Bounds.Width <= ClientSize.Width && view.Bounds.Height <= ClientSize.Height &&
                    FindAction("Remove").IsEffectivelyVisible, "The Friends list overflowed the window.");
                Capture(Path.Combine(captures, $"social-friends-{width}.png"));
            }
            await accounts.SyncFriends(friend, new SocialPresence("offline"), CancellationToken.None);
            await RefreshSocialFriends(CancellationToken.None);
            await WaitFor(() => ContainsText("Offline"), "The friend did not become offline.");
            Capture(Path.Combine(captures, "social-friends-offline.png"));
            Press(FindAction("Remove"));
            await WaitFor(() => ActiveModDialog != null && !ReferenceEquals(ActiveModDialog, view),
                "Removing a friend did not open confirmation.");
            Capture(Path.Combine(captures, "social-friends-remove-confirmation.png"));
            Press(ActiveModDialog!.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, "Remove")));
            await WaitFor(() => ContainsText("No friends yet."), "Removing a friend did not clear the roster.");
            Capture(Path.Combine(captures, "social-friends-removed.png"));
            await accounts.SignOut(friend, CancellationToken.None);

            bool ContainsText(string text) => view.GetVisualDescendants().OfType<TextBlock>()
                .Any(label => label.IsEffectivelyVisible && label.Text == text);
            bool HasAvatar() => view.GetVisualDescendants().OfType<SocialAvatarView>()
                .Any(avatar => avatar.GetVisualDescendants().OfType<Image>().Any(image => image.IsEffectivelyVisible));
            Button FindAction(string text) => view.GetVisualDescendants().OfType<Button>()
                .Single(button => Equals(button.Content, text));
        }
    }
}
