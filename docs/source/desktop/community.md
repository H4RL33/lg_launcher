# Community Hub and captures

[Desktop source index](README.md) · [Loosey Overlay](capture.md) · [Hosted screenshot service](../social-service.md#supabasefunctionssocialscreenshotsts)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Navigation.cs`

Opens hubs, posts, and player profiles as normal launcher destinations. The hub header opens a composer modal with Create. Editing a review also opens the composer modal. The launcher opens the published post after the modal closes. A confirmed catalogue match is stored locally against the game's current Steam identity. Changing that identity invalidates the old match. Failed saves restore the previous link and review-sharing state.

[Community navigation source](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Navigation.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.cs`

Opens the per-game **Community Hub** from Game Details for signed-in players. The legacy modal remains available to the screenshot fixture. The original screenshot API lists posts with its own cursor. Owners can change visibility or delete their screenshots. The image viewer and legacy modal cancel requests when closed or when the account session ends. Public posts are visible to signed-in hub members. Friends-only posts require a current accepted relationship.

When a player requests a friend notification, accepted friends receive it in launcher history and through the configured Windows notification delivery. The notification opens the game's hub. The notification poll runs at most once per two minutes alongside the session's Friends refresh and uses the existing account-scoped deduplication.

[Community Hub](../../../avalonia/LGLauncher.Desktop/Launcher.Community.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Captures.cs`

**My captures** opens the latest images in a game's local capture folder. Windows players can open originals while signed out or for a game without a Steam match. A signed-in player with a match can prepare a derivative with quality, longest edge, and HDR-to-SDR controls, then publish it to the game's hub. Friends only is the default. Friend notifications are opt-in per post. The dialog shows output format and size before allowing an upload of up to 6 MB. The original is read only.

[Capture manager](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Captures.cs)

The upload dialog shows the same 1 GB account storage allowance as Profile. The prepared image size remains next to the post action and uses bytes, KB, or MB according to its size. Remote quota errors report the account limit, and temporary service errors report that storage is unavailable. [Account storage view](social.md#avalonialglauncherdesktoplaunchersocialstoragecs)

## `avalonia/LGLauncher.Desktop/CommunityScreenshotImage.cs`

Encodes SDR derivatives as AVIF with the pinned Magick.NET codec. It bounds decoded dimensions, resizes without upscaling, strips metadata, and renders AVIF previews. The caller selects the SDR decoder format, with PNG as the default for captures. HDR derivatives use floating-point scRGB JPEG XR when the player preserves HDR. The native Windows encoder preserves full precision at quality 100. Choosing HDR-to-SDR tone maps the capture before the AVIF encode. Hub image previews display SDR and allow a player to save the published HDR derivative.

[Screenshot encoder](../../../avalonia/LGLauncher.Desktop/CommunityScreenshotImage.cs) · [Magick.NET](https://github.com/dlemstra/Magick.NET/releases/tag/15.1.1)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Verification.cs`

The Social-only smoke check starts from disposable PNG and synthetic HDR originals and an in-memory community transport. It verifies derivative formats, resizing, tone mapping, publishing while preserving the source, image viewing, visibility changes and deletion. The fixture captures the hub and manager at narrow, typical and wide sizes using the available monitor.

Review images follow the empty hub, local capture selection, prepared preview, quota rejection, published post, updated storage usage, visibility change, and deletion. The fixture shows both keeping HDR in JPEG XR and preparing a tone-mapped SDR AVIF. Pass `-SocialOnly -CaptureOriginal <PNG>` to `tests/Verify-AvaloniaMigration.ps1` to publish a copy of the game fixture's real capture through the mock transport instead of using the bundled sample image.

The full-page fixture opens the Hub from Game Details and checks F5 refresh. It captures the responsive Hub, composer modal, and a linked profile at each available fixture width. It opens a gallery, advances its image, checks its comment, and follows the author link. It votes in a poll and checks the resulting totals. The composer fixture exercises all four post types, rejects the first publish, retains the draft, and opens the published post after a retry with the same request ID.

The catalogue fixture opens a request for an unmatched game with two disposable managed images. It captures the independent offer switches at the same widths and verifies that submitting the selected banner sends an AVIF derivative and preserves both local originals.

[Community verification](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Verification.cs) · [Build and test guide](../build-and-tests.md)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Pages.cs`

Builds the full-page hub in the launcher shell. Press F5 to refresh the feed. It combines regular posts, latest reviews and legacy screenshots. Each stream retains its own pagination cursor. The page displays one feed column at narrow widths and uses a two- or three-column mosaic as space permits. The shortest available column receives the next item. The children stay in feed order for keyboard navigation. The game panel stacks above the feed at narrow widths and sits at the right otherwise. While matching a title, the search and game panels start on the same row. My captures stays in Game Details.

Opening a Steam match resolves or creates its canonical hub automatically when the updated service verifies the App ID. The game panel loads approved catalogue artwork or the available local and Steam artwork. This artwork and the available local release date remain visible when the hosted community routes are unavailable. Steam's public summary is loaded on demand. The Loosey review total comes from the service's latest public verdicts. Network work tracks the active Social session and the page's visual lifetime.

[Hub pages](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Pages.cs) · [Steam catalogue](../core.md#srcsteamcatalogcs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Catalogue.cs`

Offers title and alias search when a local game has no canonical match. Search results show platform, release year and aliases when available. Confirming a match saves the canonical ID with the local game's current Steam assignment. The request form submits unmatched games for review. Players can check the returned submission reference and confirm a link after approval.

The form offers separate switches for the local game's managed banner and enabled logo when the corresponding file exists. Each switch starts off. Selected PNG, JPEG, or WebP files are transcoded to metadata-stripped AVIF derivatives up to 1 MB each. The form keeps the local source files as they were. Offered images stay private while the request is reviewed and can appear on the shared hub after an operator approves them.

[Catalogue matching](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Catalogue.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Posts.cs`

Shows full post text, comments and links to authors' profiles. Signed-in viewers select one poll answer and see counts and percentages once they vote. A gallery thumbnail loads its first image while detail requests images as the viewer advances. Legacy screenshots use the existing authenticated media route and HDR viewer. Owners can change ordinary post visibility, delete posts, edit reviews, and withdraw selected optional fields from review history. Review detail shows fixed revision snapshots and the live playtime value with its update time when shared.

[Post detail and image navigation](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Posts.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Composer.cs`

Creates text, gallery, poll and review posts. Text posts can attach a thumbnail. Galleries provide three ordered image slots. Polls use at least two distinct options. Reviews use a verdict, optional editable specs and source, separate tracked playtime sharing switches, and the last loaded revision ID for a conditional edit. A stale edit keeps the open draft and offers a reload before another save.

The composer opens selected files read-only, bounds their decoded dimensions, and encodes SDR images as AVIF at quality 80. Derivatives must fit the 1 MB per-image limit. Windows tone maps JPEG XR captures to SDR by default and lets the player preserve HDR in JPEG XR. The request ID survives a retry of the same post content, including the same attachments. A failed publish leaves the current draft visible.

[Post composer](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Composer.cs)
