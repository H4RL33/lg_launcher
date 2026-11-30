# Community Hub and captures

[Desktop source index](README.md) · [Loosey Overlay](capture.md) · [Hosted screenshot service](../social-service.md#supabasefunctionssocialscreenshotsts)

## `avalonia/LGLauncher.Desktop/Launcher.Community.cs`

Opens a per-game **Community hub** from Game Details for signed-in players with a Steam match. The hub lists screenshot posts and loads more with the server cursor. Open a post to see the image. Owners can change visibility or delete a post through the hub. The hub and image viewer cancel requests when closed or when the account session ends. Public posts are visible to signed-in hub members. Friends-only posts require a current accepted relationship.

When a player requests a friend notification, accepted friends receive it in launcher history and through the configured Windows notification delivery. The notification opens the game's hub. The notification poll runs at most once per two minutes alongside the session's Friends refresh and uses the existing account-scoped deduplication.

[Community Hub](../../../avalonia/LGLauncher.Desktop/Launcher.Community.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Captures.cs`

**My captures** opens the latest images in a game's local capture folder. Windows players can open originals while signed out or for a game without a Steam match. A signed-in player with a match can prepare a derivative with quality, longest edge, and HDR-to-SDR controls, then publish it to the game's hub. Friends only is the default. Friend notifications are opt-in per post. The dialog shows output format and size before allowing an upload of up to 6 MB. The original is read only.

[Capture manager](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Captures.cs)

The upload dialog shows the same 1 GB account storage allowance as Profile. The prepared image size remains next to the post action and uses bytes, KB, or MB according to its size. Remote quota errors report the account limit, and temporary service errors report that storage is unavailable. [Account storage view](social.md#avalonialglauncherdesktoplaunchersocialstoragecs)

## `avalonia/LGLauncher.Desktop/CommunityScreenshotImage.cs`

Encodes SDR derivatives as AVIF with the pinned Magick.NET codec. It bounds decoded dimensions, resizes without upscaling, strips metadata, and renders AVIF previews. HDR derivatives use floating-point scRGB JPEG XR when the player preserves HDR. The native Windows encoder preserves full precision at quality 100. Choosing HDR-to-SDR tone maps the capture before the AVIF encode. Hub image previews display SDR and allow a player to save the published HDR derivative.

[Screenshot encoder](../../../avalonia/LGLauncher.Desktop/CommunityScreenshotImage.cs) · [Magick.NET](https://github.com/dlemstra/Magick.NET/releases/tag/15.1.1)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Verification.cs`

The Social-only smoke check starts from disposable PNG and synthetic HDR originals and an in-memory community transport. It verifies derivative formats, resizing, tone mapping, publishing while preserving the source, image viewing, visibility changes and deletion. The fixture captures the hub and manager at narrow, typical and wide sizes using the available monitor.

Review images follow the empty hub, local capture selection, prepared preview, quota rejection, published post, updated storage usage, visibility change, and deletion. The fixture shows both keeping HDR in JPEG XR and preparing a tone-mapped SDR AVIF. Pass `-SocialOnly -CaptureOriginal <PNG>` to `tests/Verify-AvaloniaMigration.ps1` to publish a copy of the game fixture's real capture through the mock transport instead of using the bundled sample image.

[Community verification](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Verification.cs) · [Build and test guide](../build-and-tests.md)
