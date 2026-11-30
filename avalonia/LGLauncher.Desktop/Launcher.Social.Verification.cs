using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    internal async Task VerifySocialTools(string preview)
    {
        var profile = Path.Combine(Program.DataDirectory, "library.json");
        var originalProfile = await File.ReadAllTextAsync(profile);
        var captures = Path.GetDirectoryName(preview)!;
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
        });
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
        await WaitFor(() => FieldNamed("Friend code") is { Text.Length: > 0 },
            "Social Tools did not display the activated profile.");
        var code = FieldNamed("Friend code")!.Text;
        Require(code != "0027-4183-0049-5310" && EnrollmentNumber() == null,
            "The profile revealed the private number or used it as the friend code.");
        FieldNamed("Username")!.Text = "Fixture Player";
        FieldNamed("Bio")!.Text = "A local Social Tools fixture.";
        Press(ActionNamed("Save profile"));
        await WaitFor(() => VisibleStatus("Profile saved."), "Social Tools did not report the profile save.");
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
        await WaitFor(() => FieldNamed("Username")?.Text == "Fixture Player" && FieldNamed("Friend code")?.Text == code,
            "Signing in did not restore the same profile.");
        Press(ActionNamed("Sign out"));
        await WaitFor(() => VisibleStatus("Signed out."), "Social Tools did not report sign-out.");
        fixture.DropNextActivationResponse();
        var beforeRecovery = fixture.RequestCount;
        Press(ActionNamed("Create account"));
        await WaitFor(() => EnrollmentNumber()?.Text == "0093-1548-0211-5732" && fixture.RequestCount == beforeRecovery + 3,
            "Social Tools did not recover an activated number after the response was lost.");
        dialog.Close();
        await opened;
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
        bool VisibleStatus(string text) => dialog.Body.Children.OfType<TextBlock>()
            .Any(label => label.Text == text && label.IsEffectivelyVisible);
        static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        async Task Resize(int width, int height)
        {
            (Width, Height) = (width, height);
            await WaitFor(() => Math.Abs(ClientSize.Width - width) < 2, "The Social Tools window did not resize.");
            UpdateLayout();
            Require(dialog.Bounds.Width <= ClientSize.Width && dialog.Bounds.Height <= ClientSize.Height,
                "The Social Tools dialog overflowed the window.");
        }
    }
}
