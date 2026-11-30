using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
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
        Require(!SocialProfileButton.IsVisible, "The titlebar profile widget was visible while signed out.");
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
        Require(SocialToolsRow() == null, "An unconfigured profile showed the Social Tools action.");

        var numbers = new Queue<string>(["0027418300495310", "0093154802115732"]);
        using var fixture = new SocialAccountsFixture(null, numbers.Dequeue);
        _socialAccounts = new SocialAccountsClient(new Uri("https://social.fixture/"), fixture);
        Navigate(Page.Home);
        Navigate(Page.Settings);
        UpdateLayout();
        var entry = SocialToolsRow();
        Require(entry != null, "The configured Settings page did not show Social Tools.");
        Require(fixture.RequestCount == 0, "Social Tools contacted the service before opt-in.");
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
        var sizes = new[] { (730, 510), (1230, 805), (1600, 900) };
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
        Require(code != "0027-4183-0049-5310" && EnrollmentNumber() == null,
            "The profile revealed the private number or used it as the friend code.");
        FieldNamed("Username")!.Text = "Fixture Player";
        FieldNamed("Bio")!.Text = "A local Social Tools fixture.";
        Press(AvatarAction("Choose avatar…"));
        await WaitFor(() => VisibleStatus("Choose an image under 100 KB."), "The exact size limit was accepted.");
        Press(AvatarAction("Choose avatar…"));
        await WaitFor(() => VisibleStatus("Avatar ready to save."), "A small PNG with a wide source was rejected.");
        Press(ActionNamed("Save profile"));
        await WaitFor(() => VisibleStatus("Profile saved."), "Social Tools did not report the profile save.");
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
        FieldNamed("Private sign-in number")!.Text = copiedNumber;
        Press(ActionNamed("Sign in"));
        await WaitFor(() => FieldNamed("Username")?.Text == "Fixture Player" && _socialProfile?.FriendCode == code,
            "Signing in did not restore the same profile.");
        Require(_socialAvatar != null, "Signing in did not reload the saved avatar.");
        dialog.Close();
        await opened;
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
        Capture(Path.Combine(captures, "social-friends.png"));
        ActiveModDialog!.Close();
        SelectMenu(OpenMenu(), "View profile");
        await WaitFor(() => ActiveModDialog is { } shown &&
            shown.GetVisualDescendants().OfType<SocialAvatarView>().Any(),
            "The titlebar menu did not open an editable profile.");
        dialog = ActiveModDialog!;
        Capture(Path.Combine(captures, "social-profile-from-menu.png"));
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
        await WaitFor(() => !SocialProfileButton.IsVisible && _socialSession == null, "Titlebar sign-out left the widget visible.");
        var requests = fixture.RequestCount;
        SetSocialSession(new SocialSession { AccessToken = "expired fixture", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Press(SocialProfileButton);
        Require(!SocialProfileButton.IsVisible && _socialSession == null && fixture.RequestCount == requests,
            "An expired session could still open the account menu.");
        Require(await File.ReadAllTextAsync(profile) == originalProfile,
            "Social Tools changed the local library while working with the fixture.");
        Capture(preview);

        Button? SocialToolsRow() => PageBody.Children.OfType<Button>()
            .SingleOrDefault(button => AutomationProperties.GetName(button) == "Social Tools");
        TextBox? FieldNamed(string name) => dialog.GetVisualDescendants().OfType<TextBox>()
            .SingleOrDefault(field => AutomationProperties.GetName(field) == name);
        TextBlock? EnrollmentNumber() => dialog.GetVisualDescendants().OfType<TextBlock>()
            .SingleOrDefault(label => label.Name == "SocialEnrollmentNumber");
        Button ActionNamed(string text) => dialog.Footer.Children.OfType<Button>().Single(button => Equals(button.Content, text));
        Button AvatarAction(string text) => dialog.Body.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, text));
        bool VisibleStatus(string text) => dialog.Body.Children.OfType<TextBlock>()
            .Any(label => label.Text == text && label.IsEffectivelyVisible);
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
    }
}
