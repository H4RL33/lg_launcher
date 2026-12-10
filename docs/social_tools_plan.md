# Early Social Tools plan

> Historical notes from the v0.2.0 preview cycle. See [Social Tools](source/desktop/social.md) for the current implementation.

## `v0.2.0-next.1` is live, which adds basic social functionality.

- [ ] Replace friend codes with 9-digit numerical codes, akin to Steam.

## Friends on Game Details pages.

- [ ] As is done in Steam, add a section to game details views that has "Friends who play", with a grid of profile PFPs of the user's friends who also play that particular game. This is located in a new section below the current artwork + controls view, reached by scrolling, and a solid background reached from a vertical gradient on the game artwork.

## Game activity feeds.

- [ ] Beside the Friends who play grid, have a feed of friend-related activity on that game: e.g. Friend added game to library, Friend played game for first time, etc.

## Screenshot sharing.

- [ ] Prelimary to full community hubs, build a new screenshot manager system to optionally post screenshots taken in-game to that game's community hub, either publically viewable, or just friends, and optionally notify friends.
- [ ] In-game screenshots are taken through a new in-game Loosey Overlay, akin to the Steam Overlay, it's first feature is to capture a screenshot of the current game by pressing F12, also with the ability to capture a HDR image if the user is using HDR.
- [ ] Loosey Overlay screenshots are saved locally in the user's Pictures folder, under Loosey Captures, and are of their original size and quality.
- [ ] Posting a screenshot will provide the user to compress and reduce the quality of the image to consume less space in their allocated remote storage quota, currently set at 1GB per-user, controls include the remapping of HDR to SDR for HDR screenshots, quality level controls, and resizing. All shared images are converted to AVIF (or another efficient format if AVIF is not HDR-capable) regardless. This does not overwrite the user's locally-stored original screenshot.
- [ ] Loosey Overlay can be globally enabled or disabled in Settings under App Behaviour, an on-screen notification will show when Loosey Overlay is active in-game, using a new custom screen overlay notification renderer.
