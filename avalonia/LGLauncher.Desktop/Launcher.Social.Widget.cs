using System.Net;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private SocialAvatarView? _socialWidgetAvatar;
    private TextBlock? _socialWidgetUsername;
    private SocialProfile? _socialProfile;
    private byte[]? _socialAvatarPixels;
    private WriteableBitmap? _socialAvatar;

    private void InitializeSocialWidget()
    {
        _socialWidgetAvatar = new SocialAvatarView(20);
        _socialWidgetUsername = new TextBlock
        {
            MaxWidth = 108,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var chevron = Symbol("LG.Icon.ChevronDown", 12);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        SocialProfileButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Children = { _socialWidgetAvatar, _socialWidgetUsername, chevron }
        };
        Click(SocialProfileButton, OpenSocialMenu);
    }

    private void OpenSocialMenu()
    {
        if (_socialSession is not { } session || DialogHost.HasModal) return;
        if (session.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            SetSocialSession(null);
            Status("Your session has ended. Sign in again from Settings.");
            return;
        }
        var menu = LauncherMenus.Create(PlacementMode.BottomEdgeAlignedRight);
        menu.AddAction("View profile", () => _ = ShowSocialTools(), "LG.Icon.Edit");
        AddSocialMenuAction(menu, "Friends", "users-round", () => _ = ShowSocialFriends());
        menu.AddSeparator();
        AddSocialMenuAction(menu, "Sign out", "log-out", () => _ = SignOutFromSocialMenu());
        SocialProfileButton.ContextMenu = menu;
        menu.Open(SocialProfileButton);
    }

    private static void AddSocialMenuAction(ContextMenu menu, string label, string icon, Action action)
    {
        var item = menu.AddAction(label, action);
        if (LucideIconCatalog.Find(icon) is { Geometry: var geometry })
            item.Icon = new SymbolIcon { Data = geometry, Width = 16, Height = 16 };
    }

    private void SetSocialSession(SocialSession? session)
    {
        _socialSession = session;
        _socialProfile = null;
        SetSocialAvatar(null);
        UpdateSocialWidget();
    }

    private void SetSocialProfile(SocialProfile profile, byte[]? pixels)
    {
        _socialProfile = profile;
        SetSocialAvatar(pixels);
        UpdateSocialWidget();
    }

    private void SetSocialAvatar(byte[]? pixels)
    {
        if (ReferenceEquals(_socialAvatarPixels, pixels)) return;
        var old = _socialAvatar;
        _socialAvatar = pixels == null ? null : SocialAvatarImage.Render(pixels);
        _socialAvatarPixels = pixels;
        _socialWidgetAvatar?.Show(_socialAvatar);
        old?.Dispose();
    }

    private void UpdateSocialWidget()
    {
        SocialProfileButton.IsVisible = _socialSession != null;
        if (_socialWidgetUsername != null)
            _socialWidgetUsername.Text = _socialProfile?.Username is { Length: > 0 } username ? username : "Account";
    }

    private async Task<bool> RevokeSocialSession(SocialSession session)
    {
        if (ReferenceEquals(_socialSession, session)) SetSocialSession(null);
        try
        {
            if (_socialAccounts is { } client) await client.SignOut(session, _background.Token);
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or SocialAccountException)
        {
            return false;
        }
    }

    private async Task SignOutFromSocialMenu()
    {
        if (_socialSession is not { } session) return;
        var revoked = await RevokeSocialSession(session);
        if (!_closed && _socialSession == null)
            Status(revoked ? "Signed out." : "Signed out here. The service could not confirm session revocation.");
    }

    private async Task ShowSocialFriends()
    {
        if (_socialSession is not { } session || _socialAccounts is not { } client) return;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_background.Token);
        var token = lifetime.Token;
        var dialog = new ModalDialog("Friends", 484);
        dialog.Closed += (_, _) => lifetime.Cancel();
        var close = ActionButton("Close", () => dialog.Close(), "quiet");
        dialog.Footer.Children.Add(close);
        dialog.InitialFocus = close;
        var status = Label("Loading your friend code…", muted: true);
        dialog.Body.Children.Add(status);
        var shown = ShowModal(dialog);
        try
        {
            var profile = _socialProfile ?? await client.GetProfile(session, token);
            if (!token.IsCancellationRequested && ReferenceEquals(_socialSession, session))
            {
                var code = ModalTextField(profile.FriendCode, "Friend code");
                code.IsReadOnly = true;
                var copy = ActionButton("Copy", () => _ = CopyFriendCode(profile.FriendCode), "quiet");
                AutomationProperties.SetName(copy, "Copy friend code");
                var row = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto"), ColumnSpacing = 6, Children = { code, copy } };
                Grid.SetColumn(copy, 1);
                dialog.Body.Children.Clear();
                dialog.Body.Children.Add(Label("Share this code with the people you want to add as friends.", muted: true));
                Field(dialog.Body, "Friend code", row);
                status.IsVisible = false;
                dialog.Body.Children.Add(status);
            }
        }
        catch (SocialAccountException error) when (error.Status == HttpStatusCode.Unauthorized)
        {
            if (ReferenceEquals(_socialSession, session)) SetSocialSession(null);
            if (!token.IsCancellationRequested) status.Text = "Your session has ended. Sign in again from Settings.";
        }
        catch (Exception error) when (error is SocialAccountException or HttpRequestException or IOException or OperationCanceledException)
        {
            if (!token.IsCancellationRequested) status.Text = "Could not load your friend code. Try again later.";
        }
        await shown;

        async Task CopyFriendCode(string code)
        {
            try
            {
                if (Clipboard is not { } clipboard) throw new InvalidOperationException("The clipboard is unavailable.");
                await clipboard.SetTextAsync(code);
                if (!token.IsCancellationRequested) SetCopyStatus("Friend code copied.");
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException or IOException)
            {
                if (!token.IsCancellationRequested) SetCopyStatus("Could not copy the friend code.");
            }
        }

        void SetCopyStatus(string message)
        {
            status.Text = message;
            status.IsVisible = true;
        }
    }
}
