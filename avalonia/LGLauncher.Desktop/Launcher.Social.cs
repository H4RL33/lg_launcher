using System.Net;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const string SocialServiceEnvironment = "LG_LAUNCHER_SOCIAL_URL";
    private const string SocialServiceDefault = "https://ixmedxkwhustkwcbzttc.supabase.co/functions/v1/social/";
    private const string PrivateClipboardFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private SocialAccountsClient? _socialAccounts;
    private SocialSession? _socialSession;

    private bool SocialToolsAvailable => _socialAccounts != null || ConfiguredSocialService() != null;

    private static Uri? ConfiguredSocialService() => Program.VerificationMode == null
        ? SocialAccountsClient.ParseEndpoint(Environment.GetEnvironmentVariable(SocialServiceEnvironment) ?? SocialServiceDefault)
        : null;

    private async Task ShowSocialTools(Func<DataTransfer, Task>? writeClipboard = null)
    {
        if (_socialAccounts == null && ConfiguredSocialService() is { } endpoint)
            _socialAccounts = new SocialAccountsClient(endpoint);
        if (_socialAccounts is not { } client) return;

        var dialog = new ModalDialog("Social Tools", 484);
        var status = Label("", muted: true);
        status.IsVisible = false;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        TextBox? privateNumber = null;
        TextBlock? enrollmentNumber = null;
        var busy = false;
        dialog.Closed += (_, _) =>
        {
            lifetime.Cancel();
            privateNumber?.Clear();
            if (enrollmentNumber != null) enrollmentNumber.Text = "";
        };

        if (_socialSession is { ExpiresAt: var expires } && expires <= DateTimeOffset.UtcNow)
            _socialSession = null;
        if (_socialSession == null) Welcome();
        else ProfileActions();
        var shown = ShowModal(dialog);
        if (_socialSession != null) _ = Run(LoadProfile);
        await shown;

        void Reset()
        {
            privateNumber?.Clear();
            if (enrollmentNumber != null) enrollmentNumber.Text = "";
            privateNumber = null;
            enrollmentNumber = null;
            dialog.Body.Children.Clear();
            dialog.Footer.Children.Clear();
            var close = ActionButton("Close", () => dialog.Close(), "quiet");
            dialog.Footer.Children.Add(close);
            dialog.InitialFocus = close;
            dialog.DefaultButton = null;
            status.IsVisible = false;
        }

        void Welcome()
        {
            Reset();
            dialog.Body.Children.Add(Label("Create an account or sign in with your private 16-digit number.", muted: true));
            var number = ModalTextField(null, "Private sign-in number");
            number.PasswordChar = '●';
            number.IsUndoEnabled = false;
            number.MaxLength = 19;
            privateNumber = number;
            dialog.InitialFocus = number;
            Field(dialog.Body, "Private sign-in number", number);
            dialog.Body.Children.Add(status);
            Action("Create account", async () =>
            {
                var offer = await client.BeginEnrollment(token);
                if (token.IsCancellationRequested) return;
                SocialSession session;
                try { session = await client.Activate(offer, token); }
                catch (Exception error) when (!token.IsCancellationRequested && UnconfirmedResponse(error))
                {
                    // Activation can succeed even when its response is lost.
                    session = await client.SignIn(offer.Uin, token);
                }
                if (token.IsCancellationRequested) return;
                _socialSession = session;
                Enrollment(offer.Uin);
            });
            dialog.DefaultButton = Action("Sign in", async () =>
            {
                if (SocialAccountsClient.NormalizeUin(number.Text) is not { } digits)
                {
                    Message("Enter all 16 digits of your private sign-in number.", error: true);
                    return;
                }
                var session = await client.SignIn(digits, token);
                if (!token.IsCancellationRequested) await SignedIn(session);
            }, "primary");
        }

        void Enrollment(string uin)
        {
            Reset();
            dialog.Body.Children.Add(Label("Your account is ready. Save this private number somewhere safe. You’ll need it to sign in again.", muted: true));
            enrollmentNumber = Heading(uin);
            enrollmentNumber.Name = "SocialEnrollmentNumber";
            enrollmentNumber.VerticalAlignment = VerticalAlignment.Center;
            var copy = ActionButton("Copy", () => _ = CopyNumber(uin), "quiet");
            AutomationProperties.SetName(copy, "Copy private sign-in number");
            var numberRow = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,Auto"),
                ColumnSpacing = 8,
                Children = { enrollmentNumber, copy }
            };
            Grid.SetColumn(copy, 1);
            Field(dialog.Body, "Private sign-in number", numberRow);
            dialog.Body.Children.Add(status);
            Action("Continue to profile", async () =>
            {
                if (_socialSession is { } session) await SignedIn(session);
            }, "primary");
            copy.Focus();
        }

        async Task CopyNumber(string uin)
        {
            if (busy || token.IsCancellationRequested) return;
            try
            {
                var item = DataTransferItem.CreateText(uin);
                if (OperatingSystem.IsWindows())
                    item.Set(DataFormat.CreateBytesPlatformFormat(PrivateClipboardFormat), [0]);
                var data = new DataTransfer();
                data.Add(item);
                if (writeClipboard != null) await writeClipboard(data);
                else if (Clipboard is { } clipboard) await clipboard.SetDataAsync(data);
                else throw new InvalidOperationException("The clipboard is unavailable.");
                if (!token.IsCancellationRequested && enrollmentNumber != null) Message("Number copied.");
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException or IOException)
            {
                if (!token.IsCancellationRequested && enrollmentNumber != null)
                    Message("Could not copy the number. Try again or record it manually.", error: true);
            }
        }

        async Task SignedIn(SocialSession session)
        {
            _socialSession = session;
            ProfileActions();
            await LoadProfile();
        }

        void ProfileActions()
        {
            Reset();
            dialog.Body.Children.Add(Label("You’re signed in. Load your profile to edit it.", muted: true));
            dialog.Body.Children.Add(status);
            Action("Sign out", SignOut);
            dialog.DefaultButton = Action("Load profile", LoadProfile, "primary");
        }

        async Task LoadProfile()
        {
            if (_socialSession is not { } session) return;
            var profile = await client.GetProfile(session, token);
            if (!token.IsCancellationRequested) Profile(profile);
        }

        void Profile(SocialProfile profile)
        {
            Reset();
            var username = ModalTextField(profile.Username, "Username");
            username.MaxLength = 256;
            var bio = ModalTextField(profile.Bio, "Bio");
            bio.AcceptsReturn = true;
            bio.TextWrapping = TextWrapping.Wrap;
            bio.VerticalContentAlignment = VerticalAlignment.Top;
            bio.MinHeight = 78;
            bio.MaxHeight = 138;
            bio.MaxLength = 4096;
            var friendCode = ModalTextField(profile.FriendCode, "Friend code");
            friendCode.IsReadOnly = true;
            Field(dialog.Body, "Username", username);
            Field(dialog.Body, "Bio (up to 300 characters)", bio);
            Field(dialog.Body, "Friend code", friendCode);
            dialog.Body.Children.Add(status);
            Action("Sign out", SignOut);
            Action("Save profile", async () =>
            {
                if (_socialSession is not { } session) return;
                try
                {
                    var saved = await client.SaveProfile(session, profile.Revision, username.Text ?? "", bio.Text ?? "", token);
                    if (token.IsCancellationRequested) return;
                    Profile(saved);
                    Message("Profile saved.");
                }
                catch (SocialAccountException error) when (error.Status == HttpStatusCode.PreconditionFailed && !token.IsCancellationRequested)
                {
                    await LoadProfile();
                    if (!token.IsCancellationRequested) Message("Your profile changed elsewhere. Review the latest values and try again.", error: true);
                }
                catch (Exception error) when (!token.IsCancellationRequested && UnconfirmedResponse(error))
                {
                    try
                    {
                        await LoadProfile();
                        if (!token.IsCancellationRequested) Message("The save response was interrupted. Review the latest values.");
                    }
                    catch (Exception refreshError) when (!token.IsCancellationRequested && UnconfirmedResponse(refreshError))
                    {
                        Message("Could not confirm the save. Reopen Social Tools to check the current profile.", error: true);
                    }
                }
            }, "primary");
        }

        async Task SignOut()
        {
            if (_socialSession is not { } session) return;
            _socialSession = null;
            Welcome();
            try
            {
                await client.SignOut(session, _background.Token);
                if (!token.IsCancellationRequested) Message("Signed out.");
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or OperationCanceledException or SocialAccountException)
            {
                Message("Signed out here. The service could not confirm session revocation.", error: true);
            }
        }

        Button Action(string title, Func<Task> operation, string? style = null)
        {
            var button = ActionButton(title, () => _ = Run(operation), style);
            button.IsEnabled = !busy;
            dialog.Footer.Children.Add(button);
            return button;
        }

        async Task Run(Func<Task> operation)
        {
            if (busy || token.IsCancellationRequested) return;
            busy = true;
            var inputs = dialog.Body.GetVisualDescendants().OfType<TextBox>().Cast<Control>()
                .Concat(dialog.Body.GetVisualDescendants().OfType<Button>())
                .Concat(dialog.Footer.Children.Skip(1)).ToArray();
            foreach (var input in inputs) input.IsEnabled = false;
            Message("Contacting Social Tools…");
            try
            {
                await operation();
            }
            catch (SocialAccountException error)
            {
                if (token.IsCancellationRequested) return;
                if (error.Status == HttpStatusCode.Unauthorized && _socialSession != null)
                {
                    _socialSession = null;
                    Welcome();
                    Message("Your session has ended. Sign in again.", error: true);
                    return;
                }
                Message(error.Status switch
                {
                    HttpStatusCode.Unauthorized => "The service could not verify that number or enrollment. Check the number or start again.",
                    HttpStatusCode.TooManyRequests when error.RetryAfter is { TotalSeconds: > 0 } delay =>
                        $"Too many attempts. Try again in {Math.Ceiling(delay.TotalSeconds):0} seconds.",
                    HttpStatusCode.TooManyRequests => "Too many attempts. Try again later.",
                    HttpStatusCode.UnprocessableEntity => "Check the username and bio limits and try again.",
                    _ => "The service could not complete the request. Try again later."
                }, error: true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (InvalidDataException)
            {
                if (!token.IsCancellationRequested) Message("The Social Tools service returned an invalid response.", error: true);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
            {
                if (!token.IsCancellationRequested) Message("Could not reach Social Tools. Try again later.", error: true);
            }
            finally
            {
                busy = false;
                foreach (var input in inputs) input.IsEnabled = true;
                foreach (var action in dialog.Footer.Children.OfType<Button>()) action.IsEnabled = true;
            }
        }

        void Message(string text, bool error = false)
        {
            status.Text = text;
            status.Foreground = this.FindResource(error ? "LG.Error" : "LG.Muted") as IBrush;
            status.IsVisible = true;
        }

        static bool UnconfirmedResponse(Exception error) =>
            error is HttpRequestException or OperationCanceledException or InvalidDataException or IOException;
    }
}
