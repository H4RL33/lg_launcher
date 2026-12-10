using System.Globalization;
using System.Net;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private SocialSession? _communityNoticeSession;
    private DateTimeOffset _communityNoticePollAt;

    partial void OpenGameCommunityHub(Game game)
    {
        OpenHub(new CommunityHubLocation(game.CurrentCommunityGameId, (uint)Math.Max(0, game.SteamId), game));
    }

    private async Task ShowCommunityHub(uint appId, Game? game, string? fixtureCaptureFolder = null)
    {
        if (appId == 0 || !SocialEnabled || DialogHost.HasModal ||
            _socialSession is not { } session || _socialAccounts is not { } client ||
            _socialFriendsLifetime is not { } accountLifetime)
        {
            return;
        }

        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(accountLifetime.Token);
        var token = lifetime.Token;
        var dialog = new ModalDialog("Community hub", 680);
        var title = game?.Title ?? $"Steam App {appId.ToString(CultureInfo.InvariantCulture)}";
        var status = Label("Loading screenshots…", muted: true);
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var posts = new StackPanel { Spacing = 10 };
        string? cursor = null;
        var busy = false;
        var refresh = ActionButton("Refresh", null, "quiet");
        var manage = ActionButton("My captures", null, "primary");
        manage.IsVisible = game != null && OperatingSystem.IsWindows();
        var more = ActionButton("Load more", null, "quiet");
        Click(refresh, () => _ = Load());
        Click(manage, () => _ = ManageCaptures());
        Click(more, () => _ = Load(append: true));
        more.IsVisible = false;
        posts.Children.Add(status);
        dialog.Body.Children.Add(Heading(title));
        dialog.Body.Children.Add(Actions(manage, refresh));
        dialog.Body.Children.Add(Section("Screenshots", posts));
        dialog.Body.Children.Add(more);
        var close = ActionButton("Close", () => dialog.Close(), "quiet");
        dialog.Footer.Children.Add(close);
        dialog.InitialFocus = close;
        dialog.Closed += (_, _) => lifetime.Cancel();
        using var closeOnSignOut = accountLifetime.Token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            dialog.Close();
        }));
        var shown = ShowModal(dialog);
        _ = Load();
        await shown;

        bool IsCurrent() => !token.IsCancellationRequested && ReferenceEquals(session, _socialSession);

        void SetBusy(bool value)
        {
            busy = value;
            refresh.IsEnabled = manage.IsEnabled = more.IsEnabled = !value;
        }

        async Task Load(bool append = false)
        {
            if (busy || !IsCurrent() || (append && cursor == null)) return;
            SetBusy(true);
            status.IsVisible = true;
            status.Text = "Loading screenshots…";
            try
            {
                var page = await client.GetCommunityScreenshots(session, appId, append ? cursor : null, token);
                if (!IsCurrent()) return;
                if (!append)
                {
                    posts.Children.Clear();
                    posts.Children.Add(status);
                }
                foreach (var screenshot in page.Screenshots)
                {
                    var author = String.IsNullOrWhiteSpace(screenshot.Username) ? "Loosey player" : screenshot.Username;
                    var visibility = screenshot.Visibility == "public" ? "Public" : "Friends only";
                    var date = screenshot.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
                    var view = ActionButton("View screenshot", () => _ = ViewScreenshot(client, session, screenshot, token), "quiet");
                    var actions = Actions(view);
                    if (screenshot.CanManage)
                    {
                        var change = screenshot.Visibility == "public" ? "Make friends only" : "Make public";
                        actions.Children.Add(ActionButton(change, () => _ = Change(screenshot, remove: false), "quiet"));
                        actions.Children.Add(ActionButton("Delete post", () => _ = Change(screenshot, remove: true), "quiet"));
                    }
                    posts.Children.Add(new StackPanel
                    {
                        Spacing = 4,
                        Children = { Label(author), Label($"{visibility} · {date}", muted: true), actions }
                    });
                }
                cursor = page.NextBefore;
                more.IsVisible = cursor != null;
                status.IsVisible = posts.Children.Count == 1;
                status.Text = "No screenshots have been shared here yet.";
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (IsCurrent()) status.Text = CommunityErrorMessage(error, "Could not load the screenshots.");
            }
            finally
            {
                if (IsCurrent()) SetBusy(false);
            }
        }

        async Task ManageCaptures()
        {
            if (busy || !IsCurrent() || game == null) return;
            SetBusy(true);
            var posted = await ShowCaptureManager(client, session, game, token, fixtureCaptureFolder);
            if (!IsCurrent()) return;
            SetBusy(false);
            if (posted) await Load();
        }

        async Task Change(CommunityScreenshot screenshot, bool remove)
        {
            if (busy || !IsCurrent()) return;
            SetBusy(true);
            try
            {
                if (remove && !await Confirm("Delete screenshot post", "The shared post will be removed from the hub.", "Delete", destructive: true))
                    return;
                if (!IsCurrent()) return;
                if (remove)
                    await client.DeleteCommunityScreenshot(session, screenshot, token);
                else
                    await client.SetCommunityScreenshotVisibility(session, screenshot,
                        screenshot.Visibility == "public" ? "friends" : "public", token);
                SetBusy(false);
                await Load();
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                if (!IsCurrent()) return;
                status.IsVisible = true;
                status.Text = CommunityErrorMessage(error, "Could not update the post.");
            }
            finally
            {
                if (IsCurrent()) SetBusy(false);
            }
        }
    }

    private async Task ViewScreenshot(SocialAccountsClient client, SocialSession session, CommunityScreenshot item,
        CancellationToken hubToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hubToken);
        var token = lifetime.Token;
        var dialog = new ModalDialog("Screenshot", 900);
        var status = Label("Loading screenshot…", muted: true);
        var view = new Image { Stretch = Stretch.Uniform, MaxHeight = 580 };
        AutomationProperties.SetName(view, "Shared screenshot");
        var close = ActionButton("Close", () => dialog.Close(), "quiet");
        dialog.Footer.Children.Add(close);
        dialog.InitialFocus = close;
        dialog.Body.Children.Add(status);
        dialog.Body.Children.Add(view);
        dialog.Closed += (_, _) => lifetime.Cancel();
        using var closeOnSignOut = hubToken.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => dialog.Close()));
        var shown = ShowModal(dialog);
        Bitmap? image = null;
        try
        {
            var encoded = await client.GetCommunityScreenshotImage(session, item, token);
            token.ThrowIfCancellationRequested();
            var hdr = item.MediaType == SocialAccountsClient.JpegXrMediaType;
            if (hdr)
            {
                dialog.Body.Children.Add(ActionButton("Save HDR image", () => _ = SaveSharedHdr(encoded, token), "quiet"));
            }
            if (hdr && !OperatingSystem.IsWindows())
            {
                status.Text = "Save this HDR image to view it in an app that supports JPEG XR.";
            }
            else
            {
                var png = await Task.Run(() => hdr
                    ? WindowsCaptureEncoder.CreateSdrPreview(encoded, 1440, token)
                    : CommunityScreenshotImage.AvifPreview(encoded), token);
                token.ThrowIfCancellationRequested();
                using var stream = new MemoryStream(png, writable: false);
                view.Source = image = new Bitmap(stream);
                status.Text = "HDR screenshot shown as an SDR preview.";
                status.IsVisible = hdr;
            }
        }
        catch (Exception error) when (IsCommunityError(error))
        {
            if (!token.IsCancellationRequested) status.Text = CommunityErrorMessage(error, "Could not load the screenshot.");
        }
        await shown;
        view.Source = null;
        image?.Dispose();
    }

    private async Task SaveSharedHdr(byte[] encoded, CancellationToken token)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Save HDR screenshot",
                SuggestedFileName = "Loosey Screenshot",
                DefaultExtension = "jxr",
                FileTypeChoices = [new FilePickerFileType("JPEG XR") { Patterns = ["*.jxr"] }]
            });
            if (file == null || token.IsCancellationRequested) return;
            if (file.Path.IsFile && Path.GetDirectoryName(file.Path.LocalPath) is { } directory)
            {
                var staging = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    await File.WriteAllBytesAsync(staging, encoded, token);
                    token.ThrowIfCancellationRequested();
                    File.Move(staging, file.Path.LocalPath, overwrite: true);
                }
                finally
                {
                    try { File.Delete(staging); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }
            else
            {
                // Let a confirmed save to a nonlocal storage provider finish after modal closure.
                await using var stream = await file.OpenWriteAsync();
                stream.SetLength(0);
                await stream.WriteAsync(encoded);
            }
        }
        catch (Exception error) when (IsCommunityError(error))
        {
            if (!token.IsCancellationRequested) Status("Could not save the HDR screenshot.");
        }
    }

    private void PollCommunityNotices(SocialAccountsClient client, SocialSession session, CancellationToken token)
    {
        if (ReferenceEquals(session, _communityNoticeSession) && DateTimeOffset.UtcNow < _communityNoticePollAt) return;
        _communityNoticeSession = session;
        _communityNoticePollAt = DateTimeOffset.UtcNow.AddMinutes(2);
        if (_verification)
            return;
        _ = ReadScreenshotNotices();
        _ = ReadCommunityShareNotices(client, session, token);

        async Task ReadScreenshotNotices()
        {
            try
            {
                var notices = await client.GetCommunityScreenshotNotices(session, token);
                if (token.IsCancellationRequested || !ReferenceEquals(session, _socialSession) ||
                    SocialNotificationRecipient is not { } recipient)
                {
                    return;
                }
                const LauncherNotificationKind kind = LauncherNotificationKind.FriendScreenshotShared;
                RecordNotifications(notices.Select(notice =>
                {
                    var game = _library.Games.FirstOrDefault(item => item.SteamId == notice.SteamAppId);
                    var username = String.IsNullOrWhiteSpace(notice.Username) ? "A friend" : notice.Username;
                    return new LauncherNotification(kind, LauncherNotifications.Key(kind, recipient, notice.Id.ToString("N")),
                        username + " shared a screenshot", game?.Title ?? "Community hub",
                        notice.SteamAppId.ToString(CultureInfo.InvariantCulture), SocialRecipient: recipient);
                }));
            }
            catch (Exception error) when (IsCommunityError(error))
            {
                // Retry independently of friends and presence.
            }
        }
    }

    private static bool IsCommunityError(Exception error) => IsFriendsError(error) ||
        error is ImageMagick.MagickException or UnauthorizedAccessException or NotSupportedException or
            System.Runtime.InteropServices.COMException;

    private static string CommunityErrorMessage(Exception error, string fallback) => error switch
    {
        SocialAccountException { Status: HttpStatusCode.Unauthorized } => "Sign in again to use the Community Hub.",
        SocialAccountException { Status: HttpStatusCode.TooManyRequests } => "The service is busy. Try again in a moment.",
        SocialAccountException { Status: HttpStatusCode.NotFound } => "The Community Hub or this screenshot is unavailable.",
        SocialAccountException { Status: HttpStatusCode.RequestEntityTooLarge } => "This screenshot is larger than 6 MB.",
        SocialAccountException { IsStorageQuotaExceeded: true } => "This screenshot would exceed your 1 GB account storage allowance.",
        SocialAccountException { Status: HttpStatusCode.InsufficientStorage or HttpStatusCode.ServiceUnavailable } =>
            "Screenshot storage is temporarily unavailable.",
        SocialAccountException { Status: HttpStatusCode.Conflict, RetryAfter: not null } => "The upload is still being confirmed. Try again in a moment.",
        _ => fallback
    };
}
