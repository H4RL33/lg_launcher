using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using LGLauncher.Components;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private sealed record CommunityHubLocation(Guid? GameId = null, uint SteamAppId = 0, Game? LocalGame = null,
        Guid? PostId = null, bool Review = false, CommunityScreenshot? LegacyScreenshot = null);

    private CommunityHubLocation? _communityLocation;
    private Guid? _communityProfileId;
    private Guid? _communityRelationshipId;
    private Vector? _communityScrollToRestore;
    private Action? _refreshCommunityHub;

    private bool HasCommunitySession => !_closed && SocialEnabled && _socialAccounts != null &&
        _socialSession is { ExpiresAt: var expires } && expires > DateTimeOffset.UtcNow;

    private bool IsCommunityPage => _page is Page.CommunityHub or Page.CommunityPost or Page.CommunityProfile;

    private void OpenHub(CommunityHubLocation location) => NavigateCommunity(Page.CommunityHub, location with
    {
        PostId = null,
        Review = false,
        LegacyScreenshot = null
    });

    private void OpenCommunityPost(CommunityHubLocation location) => NavigateCommunity(Page.CommunityPost, location);

    private void OpenCommunityComposer(CommunityHubLocation location) => _ = ShowCommunityComposer(location);

    private async Task ShowCommunityComposer(CommunityHubLocation location,
        Func<bool, CancellationToken, Task<string[]>>? pickImages = null, Func<CancellationToken, Task<string?>>? detectSystemSpecs = null)
    {
        if (!HasCommunitySession || DialogHost.HasModal || _socialFriendsLifetime is not { } account) return;
        var dialog = new ModalDialog(location.PostId.HasValue && location.Review ? "Edit review" : "Create post", 760)
        {
            Width = double.NaN, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Stretch
        };
        CommunityHubLocation? published = null;
        dialog.Body.Children.Add(BuildCommunityComposer(location, dialog, result =>
        {
            published = result;
            dialog.Close(true);
        }, pickImages, detectSystemSpecs));
        using var closeOnSignOut = account.Token.Register(() => Dispatcher.UIThread.Post(() => dialog.Close()));
        if (await ShowModal(dialog) && published is { } post) OpenCommunityPost(post);
    }

    private void OpenCommunityProfile(Guid? profileId = null, Guid? relationshipId = null)
    {
        if (HasCommunitySession && !DialogHost.HasModal)
            Navigate(new ViewLocation(Page.CommunityProfile, SocialProfileId: profileId, SocialRelationshipId: relationshipId));
    }

    private void NavigateCommunity(Page page, CommunityHubLocation location)
    {
        if (HasCommunitySession && !DialogHost.HasModal) Navigate(new ViewLocation(page, Hub: location));
    }

    private void RenderCommunityPage()
    {
        PageTitle.Text = _page switch
        {
            Page.CommunityHub => "Community hub",
            Page.CommunityProfile => "Profile",
            _ => "Community post"
        };
        if (!HasCommunitySession)
        {
            PageBody.Children.Add(Label("Sign in to open the community.", muted: true));
            return;
        }
        if (_page == Page.CommunityProfile)
        {
            ProfilePageHeader.IsVisible = true;
            PageTitle.IsVisible = false;
            ProfileEditHost.Content = null;
            if (_communityProfileId == null && _communityRelationshipId == null)
            {
                var edit = CommunityGalleryArrow("Edit profile", "LG.Icon.Edit");
                edit.Classes.Add("quiet");
                Click(edit, EditCurrentCommunityProfile);
                ProfileEditHost.Content = edit;
            }
            PageBody.Children.Add(BuildCommunityProfile(_communityProfileId, _communityRelationshipId));
            return;
        }
        if (_communityLocation is not { } location) return;
        if (_page == Page.CommunityPost)
        {
            var back = IconButton("Back", "LG.Icon.Back", () => LeaveCommunityPost(location), "primary");
            back.Name = "CommunityPostBackButton";
            AutomationProperties.SetName(back, "Back");
            CommunityPostBackHost.Content = back;
            CommunityPostBackHost.IsVisible = true;
        }
        var content = _page == Page.CommunityHub ? BuildCommunityHub(location) : BuildCommunityPost(location);
        PageBody.Children.Add(content);
    }

    private void LeaveCommunityPost(CommunityHubLocation location)
    {
        var previous = _historyIndex;
        NavigateHistoryButton(-1);
        if (_historyIndex == previous && !DialogHost.HasModal) OpenHub(location);
    }

    private void RestoreCommunityScroll(Control page)
    {
        if (_communityScrollToRestore is not { } offset) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!PageBody.Children.Contains(page) || _communityScrollToRestore != offset) return;
            _communityScrollToRestore = null;
            ContentScroll.UpdateLayout();
            ContentScroll.Offset = offset;
        }, DispatcherPriority.Loaded);
    }

    private bool SaveCommunityMatch(Game game, Guid gameId)
    {
        if (gameId == Guid.Empty || !_library.Games.Contains(game)) return false;
        if (game.CurrentCommunityGameId == gameId) return true;
        var previous = (game.CommunityGameId, game.CommunityGameSteamId, game.ReviewPlaytimeSharingAccount);
        var previouslyUnsaved = _saveFailed;
        game.CommunityGameId = gameId;
        game.CommunityGameSteamId = game.SteamId;
        game.ReviewPlaytimeSharingAccount = null;
        if (Save()) return true;
        (game.CommunityGameId, game.CommunityGameSteamId, game.ReviewPlaytimeSharingAccount) = previous;
        _saveFailed = previouslyUnsaved;
        return false;
    }
}
