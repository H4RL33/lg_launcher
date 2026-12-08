using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace LGLauncher;

internal sealed partial class Launcher
{
    private sealed record CommunityHubLocation(Guid? GameId = null, uint SteamAppId = 0, Game? LocalGame = null,
        Guid? PostId = null, bool Review = false, CommunityScreenshot? LegacyScreenshot = null);

    private CommunityHubLocation? _communityLocation;
    private Guid? _communityProfileId;
    private Guid? _communityRelationshipId;
    private Vector? _communityScrollToRestore;

    private bool HasCommunitySession => !_closed && SocialEnabled && _socialAccounts != null &&
        _socialSession is { ExpiresAt: var expires } && expires > DateTimeOffset.UtcNow;

    private bool IsCommunityPage => _page is Page.CommunityHub or Page.CommunityPost or Page.CommunityComposer or Page.CommunityProfile;

    private void OpenHub(CommunityHubLocation location) => NavigateCommunity(Page.CommunityHub, location with
    {
        PostId = null,
        Review = false,
        LegacyScreenshot = null
    });

    private void OpenCommunityPost(CommunityHubLocation location) => NavigateCommunity(Page.CommunityPost, location);

    private void OpenCommunityComposer(CommunityHubLocation location) => NavigateCommunity(Page.CommunityComposer, location);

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
            Page.CommunityComposer => "Create post",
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
            PageBody.Children.Add(BuildCommunityProfile(_communityProfileId, _communityRelationshipId));
            return;
        }
        if (_communityLocation is not { } location) return;
        Control content = _page switch
        {
            Page.CommunityHub => BuildCommunityHub(location),
            Page.CommunityPost => BuildCommunityPost(location),
            _ => BuildCommunityComposer(location)
        };
        PageBody.Children.Add(content);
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
