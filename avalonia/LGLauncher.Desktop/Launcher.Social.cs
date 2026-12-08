using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private const string SocialServiceEnvironment = "LG_LAUNCHER_SOCIAL_URL";
    private const string SocialServiceDefault = "https://ixmedxkwhustkwcbzttc.supabase.co/functions/v1/social/";
    private const string PrivateClipboardFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private static readonly FilePickerFileType AvatarFiles = new("PNG or JPEG image") { Patterns = ["*.png", "*.jpg", "*.jpeg"] };
    private SocialAccountsClient? _socialAccounts;
    private SocialSession? _socialSession;
    private SocialSessionStore? _socialSessionStore;

    private bool SocialToolsAvailable => _socialAccounts != null || ConfiguredSocialService() != null;
    private bool SocialEnabled => !_library.Preferences.DisableSocialTools;

    private Control BuildSocialSettings() => new StackPanel
    {
        Spacing = 14,
        Children =
        {
            Section("Account", PreferenceToggle("Enable Social",
                "Use your profile, Friends, and social notifications. Turning this off signs you out and hides the account button.",
                SocialEnabled, enabled => _library.Preferences.DisableSocialTools = !enabled, ApplySocialPreference)),
            BuildCommunityProfileSettings()
        }
    };

    private void ApplySocialPreference()
    {
        if (!SocialEnabled && _socialSession is { } session)
            _ = RevokeSocialSession(session);
        else
        {
            if (!SocialEnabled) SaveSocialSession(null);
            UpdateSocialWidget();
        }
    }

    private static Uri? ConfiguredSocialService() => Program.VerificationMode == null
        ? SocialAccountsClient.ParseEndpoint(Environment.GetEnvironmentVariable(SocialServiceEnvironment) ?? SocialServiceDefault)
        : null;

    private void RestoreSocialSession(Uri endpoint)
    {
        if (!OperatingSystem.IsWindows()) return;
        _socialSessionStore = new SocialSessionStore(Program.DataDirectory, endpoint);
        if (!SocialEnabled)
        {
            SaveSocialSession(null);
            return;
        }

        try
        {
            if (_socialSessionStore.Load() is not { } session) return;
            _socialAccounts ??= new SocialAccountsClient(endpoint, rememberSessions: true);
            SetSocialSession(session, remember: false);
        }
        catch (Win32Exception error)
        {
            Trace.TraceWarning("Could not read the saved Social session (Windows error {0}).", error.NativeErrorCode);
        }
    }

    private bool SaveSocialSession(SocialSession? session)
    {
        if (!OperatingSystem.IsWindows() || _socialSessionStore == null) return true;
        try
        {
            if (session == null) _socialSessionStore.Clear();
            else _socialSessionStore.Save(session);
            return true;
        }
        catch (Win32Exception error)
        {
            Trace.TraceWarning("Could not update the saved Social session (Windows error {0}).", error.NativeErrorCode);
            if (!_closed) Status("Windows could not update your saved sign-in.");
            return false;
        }
    }

    private async Task ShowSocialTools(Func<DataTransfer, Task>? writeClipboard = null, Func<Task<string?>>? pickAvatar = null,
        bool openProfileOnSignIn = false)
    {
        if (!SocialEnabled) return;
        if (_socialAccounts == null && ConfiguredSocialService() is { } endpoint)
            _socialAccounts = new SocialAccountsClient(endpoint, rememberSessions: _socialSessionStore != null);
        if (_socialAccounts is not { } client) return;

        if (_socialSession is { ExpiresAt: var expires } && expires <= DateTimeOffset.UtcNow)
            SetSocialSession(null);
        var dialog = new ModalDialog(_socialSession != null ? "Profile" : "Sign in", 484);
        var status = Label("", muted: true);
        status.IsVisible = false;
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var proofBar = new ProgressBar { Classes = { "lg-progress" }, Maximum = SocialAccountsClient.ProofStages, IsVisible = false };
        AutomationProperties.SetName(proofBar, "Proof-of-work progress");
        using var lifetime = new CancellationTokenSource();
        var token = lifetime.Token;
        TextBox? privateNumber = null;
        TextBlock? enrollmentNumber = null;
        WriteableBitmap? avatarPreview = null;
        var busy = false;
        var proofAttempt = 0;
        dialog.Closed += (_, _) =>
        {
            lifetime.Cancel();
            privateNumber?.Clear();
            if (enrollmentNumber != null) enrollmentNumber.Text = "";
            avatarPreview?.Dispose();
        };

        if (_socialSession == null) Welcome();
        else ProfileActions();
        var shown = ShowModal(dialog);
        if (_socialSession != null) _ = Run(LoadProfile);
        await shown;

        void Reset()
        {
            ClearProofProgress();
            privateNumber?.Clear();
            if (enrollmentNumber != null) enrollmentNumber.Text = "";
            privateNumber = null;
            enrollmentNumber = null;
            dialog.Body.Children.Clear();
            avatarPreview?.Dispose();
            avatarPreview = null;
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
            dialog.Body.Children.Add(Label(
                "Your device solves any proof-of-work challenge before signing in or creating an account. This can take a moment depending on your CPU.",
                muted: true));
            var number = ModalTextField(null, "Private sign-in number");
            number.PasswordChar = '●';
            number.IsUndoEnabled = false;
            number.MaxLength = 19;
            privateNumber = number;
            dialog.InitialFocus = number;
            Field(dialog.Body, "Private sign-in number", number);
            dialog.Body.Children.Add(status);
            dialog.Body.Children.Add(proofBar);
            Action("Create account", async () =>
            {
                var offer = await client.BeginEnrollment(token, TrackProof());
                if (token.IsCancellationRequested) return;
                ClearProofProgress();
                Message("Activating your account…");
                SocialSession session;
                try { session = await client.Activate(offer, token); }
                catch (Exception error) when (!token.IsCancellationRequested && UnconfirmedResponse(error))
                {
                    // Activation can succeed even when its response is lost.
                    session = await client.SignIn(offer.Uin, token, TrackProof());
                }
                if (token.IsCancellationRequested) return;
                SetSocialSession(session);
                Enrollment(offer.Uin);
            });
            dialog.DefaultButton = Action("Sign in", async () =>
            {
                if (SocialAccountsClient.NormalizeUin(number.Text) is not { } digits)
                {
                    Message("Enter all 16 digits of your private sign-in number.", error: true);
                    return;
                }
                var session = await client.SignIn(digits, token, TrackProof());
                if (!token.IsCancellationRequested) await SignedIn(session);
            }, "primary");
        }

        IProgress<int> TrackProof()
        {
            var attempt = ++proofAttempt;
            return new Progress<int>(completed =>
            {
                if (token.IsCancellationRequested || attempt != proofAttempt) return;
                proofBar.Value = completed;
                proofBar.IsVisible = true;
                Message(completed >= SocialAccountsClient.ProofStages
                    ? "Submitting proof of work…"
                    : "Solving proof of work…");
            });
        }

        void ClearProofProgress()
        {
            proofAttempt++;
            proofBar.IsVisible = false;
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
            if (!ReferenceEquals(_socialSession, session)) SetSocialSession(session);
            if (openProfileOnSignIn)
            {
                dialog.Close();
                OpenCommunityProfile();
                return;
            }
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
            var pixels = profile.HasAvatar ? await client.GetAvatar(session, token) : null;
            if (token.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
            SetSocialProfile(profile, pixels);
            Profile(profile);
        }

        void Profile(SocialProfile profile)
        {
            Reset();
            SocialAvatarUpdate? avatarUpdate = null;
            var avatar = new SocialAvatarView(72) { Name = "SocialProfileAvatar" };
            avatar.Show(_socialAvatar);
            var removeAvatar = new Button { Classes = { "lg", "quiet" }, Content = "Remove avatar", IsEnabled = _socialAvatar != null };
            Click(removeAvatar, () =>
            {
                avatarUpdate = new SocialAvatarUpdate(null);
                PreviewAvatar(null);
                status.IsVisible = false;
            });
            var chooseAvatar = ActionButton("Choose avatar…", () => _ = Run(ChooseAvatar, "Opening avatar picker…"));
            var avatarSettings = new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    Label("Avatar"),
                    Label("PNG or JPEG under 100 KB. Square images work best.", muted: true),
                    new WrapPanel { ItemSpacing = 6, Children = { chooseAvatar, removeAvatar } }
                }
            };
            var avatarRow = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"),
                ColumnSpacing = 12,
                Children = { avatar, avatarSettings }
            };
            Grid.SetColumn(avatarSettings, 1);
            dialog.Body.Children.Add(avatarRow);
            (Control View, Action Refresh)? storage = _socialSession is { } activeSession
                ? BuildAccountStorage(client, activeSession, token) : null;
            if (storage is { } accountStorage) dialog.Body.Children.Add(accountStorage.View);
            var username = ModalTextField(profile.Username, "Username");
            username.MaxLength = 256;
            var bio = ModalTextField(profile.Bio, "Bio");
            bio.AcceptsReturn = true;
            bio.TextWrapping = TextWrapping.Wrap;
            bio.VerticalContentAlignment = VerticalAlignment.Top;
            bio.MinHeight = 78;
            bio.MaxHeight = 138;
            bio.MaxLength = 4096;
            Field(dialog.Body, "Username", username);
            Field(dialog.Body, "Bio (up to 300 characters)", bio);
            dialog.Body.Children.Add(status);
            Action("Sign out", SignOut);
            Action("Save profile", async () =>
            {
                if (_socialSession is not { } session) return;
                try
                {
                    var saved = await client.SaveProfile(session, profile.Revision, username.Text ?? "", bio.Text ?? "", token, avatarUpdate);
                    if (token.IsCancellationRequested || !ReferenceEquals(_socialSession, session)) return;
                    SetSocialProfile(saved, avatarUpdate != null ? avatarUpdate.Pixels : _socialAvatarPixels);
                    Profile(saved);
                    Message("Profile saved.");
                }
                catch (SocialAccountException error) when (error.Status == HttpStatusCode.PreconditionFailed && !token.IsCancellationRequested)
                {
                    await LoadProfile();
                    if (!token.IsCancellationRequested) Message("Your profile changed elsewhere. Review the latest values and try again.", error: true);
                }
                catch (SocialAccountException error) when (error.IsStorageQuotaExceeded && !token.IsCancellationRequested)
                {
                    storage?.Refresh();
                    Message("This profile change would exceed your 1 GB account storage allowance.", error: true);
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

            async Task ChooseAvatar()
            {
                try
                {
                    var path = pickAvatar != null ? await pickAvatar() : await PickLocalPath("Choose avatar", null, AvatarFiles);
                    if (path == null)
                    {
                        if (!token.IsCancellationRequested) status.IsVisible = false;
                        return;
                    }
                    var pixels = await SocialAvatarImage.Import(path, token);
                    if (token.IsCancellationRequested) return;
                    avatarUpdate = new SocialAvatarUpdate(pixels);
                    PreviewAvatar(pixels);
                    Message("Avatar ready to save.");
                }
                catch (InvalidDataException error)
                {
                    if (!token.IsCancellationRequested) Message(error.Message, error: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    if (!token.IsCancellationRequested) Message("Could not open that image.", error: true);
                }
                catch (OutOfMemoryException)
                {
                    if (!token.IsCancellationRequested) Message("The image could not be processed.", error: true);
                }
            }

            void PreviewAvatar(byte[]? pixels)
            {
                var old = avatarPreview;
                avatarPreview = pixels == null ? null : SocialAvatarImage.Render(pixels);
                avatar.Show(avatarPreview);
                removeAvatar.IsEnabled = pixels != null;
                old?.Dispose();
            }
        }

        async Task SignOut()
        {
            if (_socialSession is not { } session) return;
            var revoked = RevokeSocialSession(session);
            Welcome();
            var succeeded = await revoked;
            if (!token.IsCancellationRequested)
                Message(succeeded ? "Signed out." : "Signed out here. The service could not confirm session revocation.", error: !succeeded);
        }

        Button Action(string title, Func<Task> operation, string? style = null)
        {
            var button = ActionButton(title, () => _ = Run(operation), style);
            button.IsEnabled = !busy;
            dialog.Footer.Children.Add(button);
            return button;
        }

        async Task Run(Func<Task> operation, string progressMessage = "Contacting Social Tools…")
        {
            if (busy || token.IsCancellationRequested) return;
            busy = true;
            var inputs = dialog.Body.GetVisualDescendants().OfType<TextBox>().Cast<Control>()
                .Concat(dialog.Body.GetVisualDescendants().OfType<Button>())
                .Concat(dialog.Footer.Children.Skip(1)).Where(control => control.IsEnabled).ToArray();
            foreach (var input in inputs) input.IsEnabled = false;
            Message(progressMessage);
            try
            {
                await operation();
            }
            catch (SocialAccountException error)
            {
                if (token.IsCancellationRequested) return;
                if (error.Status == HttpStatusCode.Unauthorized && _socialSession != null)
                {
                    SetSocialSession(null);
                    Welcome();
                    Message("Your session has ended. Sign in again.", error: true);
                    return;
                }
                Message(error.Status switch
                {
                    HttpStatusCode.Unauthorized => "The service could not verify that number or enrollment. Check the number or start again.",
                    HttpStatusCode.Conflict when error.IsSessionLimitReached =>
                        "This account has eight active sign-ins. Sign out on another device and try again.",
                    HttpStatusCode.Conflict => "The proof of work expired or was rejected. Try again.",
                    HttpStatusCode.TooManyRequests when error.RetryAfter is { TotalSeconds: > 0 } delay =>
                        $"Too many attempts. Try again in {Math.Ceiling(delay.TotalSeconds):0} seconds.",
                    HttpStatusCode.TooManyRequests => "Too many attempts. Try again later.",
                    HttpStatusCode.UnprocessableEntity when privateNumber != null =>
                        "The service could not start verification. Try again.",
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
                ClearProofProgress();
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
