using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private SocialAvatarView? _socialWidgetAvatar;
    private TextBlock? _socialWidgetUsername;
    private SymbolIcon? _socialWidgetChevron;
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
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransform = new TranslateTransform(0, 1.5)
        };
        _socialWidgetChevron = Symbol("LG.Icon.ChevronDown", 12);
        _socialWidgetChevron.VerticalAlignment = VerticalAlignment.Center;
        SocialProfileButton.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { _socialWidgetAvatar, _socialWidgetUsername, _socialWidgetChevron }
        };
        Click(SocialProfileButton, OpenSocialMenu);
        UpdateSocialWidget();
    }

    private void OpenSocialMenu()
    {
        if (!SocialProfileButton.IsVisible || DialogHost.HasModal) return;
        if (_socialSession is not { } session)
        {
            _ = ShowSocialTools(openProfileOnSignIn: true);
            return;
        }
        if (session.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            SetSocialSession(null);
            _ = ShowSocialTools(openProfileOnSignIn: true);
            return;
        }
        var menu = LauncherMenus.Create(PlacementMode.BottomEdgeAlignedRight);
        menu.AddAction("View profile", () => OpenCommunityProfile(), "LG.Icon.Edit");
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

    private void SetSocialSession(SocialSession? session, bool remember = true)
    {
        if (remember) SaveSocialSession(session);
        _socialSession = session;
        _socialProfile = null;
        SetSocialAvatar(null);
        UpdateSocialWidget();
        OnSocialSessionChanged();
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
        var signedIn = _socialSession != null;
        var label = signedIn
            ? _socialProfile?.Username is { Length: > 0 } username ? username : "Account"
            : "Sign in";
        SocialProfileButton.IsVisible = SocialEnabled && SocialToolsAvailable;
        if (_socialWidgetUsername != null)
            _socialWidgetUsername.Text = label;
        if (_socialWidgetChevron != null) _socialWidgetChevron.IsVisible = signedIn;
        AutomationProperties.SetName(SocialProfileButton, signedIn ? "Account menu for " + label : label);
        ToolTip.SetTip(SocialProfileButton, signedIn ? "Account" : label);
        if (!signedIn && SocialProfileButton.ContextMenu is { } menu)
        {
            menu.Close();
            SocialProfileButton.ContextMenu = null;
        }
    }

    private async Task<bool> RevokeSocialSession(SocialSession session)
    {
        var cleared = true;
        if (ReferenceEquals(_socialSession, session))
        {
            cleared = SaveSocialSession(null);
            SetSocialSession(null, remember: false);
        }
        try
        {
            if (_socialAccounts is { } client) await client.SignOut(session, _background.Token);
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or SocialAccountException)
        {
            if (!cleared && !_closed)
                Status("Windows could not remove the saved sign-in. The service could not confirm sign-out.");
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

}
