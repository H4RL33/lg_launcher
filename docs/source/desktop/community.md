# Community Hub and captures

[Desktop source index](README.md) · [Loosey Overlay](capture.md) · [Hosted screenshot service](../social-service.md#supabasefunctionssocialscreenshotsts)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Navigation.cs`

Opens hubs, posts, and player profiles as normal launcher destinations. The post header shows an accent Back button with the shared arrow. Back restores the previous launcher destination and its scroll position. If there is no previous destination, it opens the game's hub. The hub header opens a composer modal with Create. Editing a review also opens the composer modal. The launcher opens the published post after the modal closes. A confirmed catalogue match is stored locally against the game's current Steam identity. Changing that identity invalidates the old match. Failed saves restore the previous link and review-sharing state.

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

`-ProfileLinksOnly` checks the community icon inset and caption foreground against the profile heading at stacked and two-column widths.

The Social-only smoke check starts from disposable PNG and synthetic HDR originals and an in-memory community transport. It verifies derivative formats, resizing, tone mapping, publishing while preserving the source, image viewing, visibility changes and deletion. The fixture captures the hub and manager at narrow, typical and wide sizes using the available monitor.

Review images follow the empty hub, local capture selection, prepared preview, quota rejection, published post, updated storage usage, visibility change, and deletion. The fixture shows both keeping HDR in JPEG XR and preparing a tone-mapped SDR AVIF. Pass `-SocialOnly -CaptureOriginal <PNG>` to `tests/Verify-AvaloniaMigration.ps1` to publish a copy of the game fixture's real capture through the mock transport instead of using the bundled sample image.

The full-page fixture opens the Hub from Game Details and checks F5 refresh, the full-width banner, and the inline review summary. It captures the responsive Hub, composer modal, and a linked profile at each available fixture width. It opens a gallery from its full-card button, checks avatars in the feed and detail, advances the image, and follows the author link to a profile with full-colour Recently played cards and a fixture friend avatar. It uses the post header Back button and checks that review details and collapsed history stack at narrow widths and occupy a side column when there is room. Expanding an older revision shows the original text, verdict and specs. It votes in a poll and checks the resulting totals. The composer fixture exercises all four post types, including gallery attachment selection and removal, field validation, and an opt-in review specs preview. It rejects the first publish, retains the draft, and opens the published post after a retry with the same request ID.

The owner profile fixture captures a matching service playtime total for a legacy title, a title with no recorded session history, and a title whose recorded sessions have expired. It checks each presentation independently.

The peer profile fixture checks the ranked community links, their game icons and corner radii, the public empty state, and navigation to a linked hub. It captures the community panel at each fixture width.

The catalogue fixture opens a request for an unmatched game with two disposable managed images. It captures the independent offer switches at the same widths and verifies that submitting the selected banner sends an AVIF derivative and preserves both local originals. It checks the approved hero and logo in a peer profile and hub, and the local layers in Home and the owner's profile.

[Community verification](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Verification.cs) · [Build and test guide](../build-and-tests.md)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Pages.cs`

The game panel links to RAWG when its release date comes from a local RAWG match.

Builds the full-page hub in the launcher shell. Press F5 to refresh the feed. It combines regular posts, latest reviews and legacy screenshots. Each stream retains its own pagination cursor. The feed uses up to three columns according to the available width and number of posts. Columns share the available width up to 500 DIPs per card. The shortest available column receives the next item. Each card opens its post from anywhere on the card and provides a single tab stop in feed order. Post text retains the panel inset while image previews extend to the card edges. Post and review cards show the author's avatar next to the byline. Review cards use the same verdict badges as the review page, with a blue thumbs-up for Recommended, an amber wave for Mixed, and a red thumbs-down for Not Recommended. The badge fill and border use the same colour as the verdict icon and label. The game panel stacks above the feed at narrow widths and sits at the right otherwise. While matching a title, the search and game panels start on the same row. My captures stays in Game Details.

Opening a Steam match resolves or creates its canonical hub automatically when the updated service verifies the App ID. The banner spans the game information panel and has a single divider below it. The panel prefers approved artwork, then the Steam store header, which usually includes the game's title, and then a local backdrop. For a non-Steam title, the 16:9 banner layers the approved logo over the approved hero, with the local game's saved artwork available as a fallback. This artwork and the available local release date remain visible when the hosted community routes are unavailable. The Steam and Loosey review summaries sit directly in the information panel. Steam's public summary is loaded on demand. The Loosey review total comes from the service's latest public verdicts. Network work tracks the active Social session and the page's visual lifetime. Visible authors load their avatar through the existing profile route, with repeated authors sharing a per-page lookup. If an avatar is unavailable the byline shows the standard avatar placeholder.

[Hub pages](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Pages.cs) · [Steam catalogue](../core.md#srcsteamcatalogcs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Catalogue.cs`

Offers title and alias search when a local game has no canonical match. Search results show platform, release year and aliases when available. Confirming a match saves the canonical ID with the local game's current Steam assignment. The request form submits unmatched games for review. Players can check the returned submission reference and confirm a link after approval.

The form offers separate switches for the local game's managed banner and enabled logo when the corresponding file exists. Each switch starts off. Selected PNG, JPEG, or WebP files are transcoded to metadata-stripped AVIF derivatives up to 1 MB each. The form keeps the local source files as they were. Offered images stay private while the request is reviewed and can appear on the shared hub after an operator approves them.

[Catalogue matching](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Catalogue.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Posts.cs`

Shows the loaded post or review title in the launcher heading, followed by the full post text, comments and profile links. The main author link shows the author avatar or the standard placeholder. Signed-in viewers select one poll answer and see counts and percentages once they vote. The feed uses a full-width 16:9 preview for an attached thumbnail or the first gallery image. Gallery detail fits the whole image and requests subsequent images as the viewer advances. The Share action opens the friend picker for posts and reviews. Legacy screenshots use the existing authenticated media route and HDR viewer.

At 740 DIPs of available content width, the review shows the author, verdict and text in the main panel. The right column holds the optional specs, source and tracked playtime above a compact history panel. At narrower widths, the review, details and history stack in that order. Current playtime shows its update time when shared. The history loads on demand, and each title and date row opens its full revision snapshot. Older pages use the service cursor. Owners can change ordinary post visibility, delete posts, edit reviews, and withdraw selected optional fields from review history.

[Post detail and image navigation](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Posts.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Sharing.cs`

Uses the standard modal and choice picker to share a post or review with one accepted friend. Send becomes available after the player picks a friend. Duplicate names include their friend codes in the picker. The recipient receives a notification that opens the original post or review under the current signed-in account. The selected friend needs access to the original content. The Friends refresh checks for shares at most once every two minutes alongside screenshot alerts, and notification history deduplicates each event per account.

[Share dialog and poller](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Sharing.cs) · [Notifications](notifications.md)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Composer.cs`

Creates text, gallery, poll and review posts. Text posts can attach an optional thumbnail. Galleries start empty and let players add up to three images in one or more file selections. The selected files appear in their upload order and can be removed individually. The order of the remaining files stays the same, and later selections are appended. Polls use at least two distinct options. On submission, missing required inputs get an outline in the theme error colour and an inline message. The first invalid input receives focus.

Reviews use a verdict, optional game source, separate tracked playtime sharing switches, and the last loaded revision ID for a conditional edit. Turning on **Share system specs** detects and previews the platform and hardware details available on the device. Editing a review keeps its published specs unless the player turns sharing off or detects a replacement. An unavailable detector leaves the review publishable without a new specs value. A stale edit keeps the open draft and offers a reload before another save.

The composer opens selected files read-only, bounds their decoded dimensions, and encodes SDR images as AVIF at quality 80. Derivatives must fit the 1 MB per-image limit. Windows tone maps JPEG XR captures to SDR by default and lets the player preserve HDR in JPEG XR. The request ID survives a retry of the same post content, including the same attachments. A failed publish leaves the current draft visible.

[Post composer](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Composer.cs)

## `avalonia/LGLauncher.Desktop/ReviewSystemSpecs.cs`

Builds the review composer's local system-spec preview. The detector runs off the UI thread with a six-second deadline and observes composer cancellation. Reports use consistent OS, CPU, GPU, and RAM labels, plus a kernel label on Linux. A missing named GPU displays as unavailable. Device model names are deduplicated and sorted. The preview contains model names and system versions. The launcher sends it only when the player includes it in the review.

Windows reads the product version and build, uses Windows PowerShell CIM to query the CPU and display-controller names, and reads installed physical memory through the Windows API. The runtime OS description covers missing product data. Linux reads the distribution display name and version from `/etc/os-release` or `/usr/lib/os-release`, then reads the kernel release, CPU model, and operating system's physical RAM total from `/proc`. For the running kernel, the preview uses its installed modules' `pkgbase` when present. Otherwise it reports a recognized flavour from the release string or marks the package flavour unavailable. If installed at `/usr/bin/lspci`, PCI utilities can supply named Linux graphics controllers. [Review specs detector](../../../avalonia/LGLauncher.Desktop/ReviewSystemSpecs.cs) · [Windows physical memory API](https://learn.microsoft.com/en-us/windows/win32/api/sysinfoapi/nf-sysinfoapi-getphysicallyinstalledsystemmemory) · [Linux OS release format](https://www.freedesktop.org/software/systemd/man/latest/os-release.html) · [CachyOS kernel package metadata](https://github.com/CachyOS/linux-cachyos/blob/master/linux-cachyos/PKGBUILD)
