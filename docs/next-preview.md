# v0.1.20 preview itinerary

> Historical release notes for the v0.1.20 development cycle. The current branch and release process is documented in [Development and release workflow](workflow.md).

`v0.1.20` is published on Stable from `main` at `7bc55ac`. The stable review fixed interrupted transfer tracking, completed torrent handoff, artwork optimization retries, RSS history and article identity, and Recently played title legibility. Windows Setup upgrades passed from both `v0.1.19` and `v0.1.20-next.2`. [Stable release](https://github.com/H4RL33/lg_launcher/releases/tag/v0.1.20) · [Stable review PR #42](https://github.com/H4RL33/lg_launcher/pull/42) · [Release PR #44](https://github.com/H4RL33/lg_launcher/pull/44) · [Publication workflow](https://github.com/H4RL33/lg_launcher/actions/runs/46317819968)

`v0.1.20-next.1` is published on the Next preview channel from `next` at `5905209`. Version 0.1.20 is the final release before the v0.2 Social Tools work begins. GitHub verified the Windows portable build, Setup installer, and update paths. [Published prerelease](https://github.com/H4RL33/lg_launcher/releases/tag/v0.1.20-next.1) [Windows verification](https://github.com/H4RL33/lg_launcher/actions/runs/46308362159) [Promotion PR #40](https://github.com/H4RL33/lg_launcher/pull/40) [Implementation plan](superpowers/plans/2026-11-29-v0.1.20-preview.md)

The items below are slated for the preview. Add the `dev` pull request or squash commit as each item lands, and check it off once it reaches `next`. [Development and release workflow](workflow.md#promote-selected-work-to-next)

## Features and improvements

- [x] Rename the app to **Loosey Launcher** while preserving existing profiles and the update path for installed copies. Landed on `dev` as `e95102f`. [Branding PR #34](https://github.com/H4RL33/lg_launcher/pull/34)
- [x] Use the shared Files view for the launcher's file and folder pickers, including File Viewer context menus and **New Directory** in the picker. Landed on `dev` as `95b4210`. [Picker PR #35](https://github.com/H4RL33/lg_launcher/pull/35) · [Issue #30](https://github.com/H4RL33/lg_launcher/issues/30)
- [x] Carry forward the archived browser polish, including tab-strip and bookmark transitions that respect motion settings, plus search-provider icons. The port preserves the v0.1.19 hover behaviour and landed on `dev` as `95b4210`. [Browser PR #35](https://github.com/H4RL33/lg_launcher/pull/35)
- [x] Show seed and peer totals and active connections for torrents in the transfer manager. [Issue #29](https://github.com/H4RL33/lg_launcher/issues/29) · [Transfer PR #39](https://github.com/H4RL33/lg_launcher/pull/39)
- [x] Add global BitTorrent upload and download limits and an option to pause supported transfers during gameplay. WebView2 provides native pause and resume for browser downloads. [Issue #31](https://github.com/H4RL33/lg_launcher/issues/31) · [Transfer PR #39](https://github.com/H4RL33/lg_launcher/pull/39)
- [x] Let users mark a transfer as a game through **Add game** and show its progress in the sidebar. Show when the download completes and keep the game awaiting setup until its executable is chosen. [Issue #32](https://github.com/H4RL33/lg_launcher/issues/32) · [Transfer PR #39](https://github.com/H4RL33/lg_launcher/pull/39)

## Dependency review

- [x] Promote `d81be00`, which updates Avalonia to 12.2.0, SkiaSharp and its pinned native assets to 4.157.1, and SharpCompress to 0.50.12. Windows PR verification passed on `dev`. The replacement supersedes Dependabot #1–#3. [Dependency update #33](https://github.com/H4RL33/lg_launcher/pull/33)

## Further additions

- [x] Add the ability for a user to edit a game's playtime, so that, for example, users who have playtime in a game on another launcher can add that playtime to loosey launcher for accuracy.
- [x] Further investigate possible failure cases and areas of improvement on robustness and speed for the built-in torrent client for the transfer manager; as users have observed failed downloads during longer transfers, and slower speeds compared to reputable clients such as qBittorrent.
- [x] Redesign the Recently played shelf onthe laucnher's home-page to use landscape widgets of games rather than portrait tiles, with center-left aligned logos, and lower-resolution landscape artwork, like is used on the main game details page, just not the highest available resolution (if available), and change the cap on this shelf from 3 games to any number of games played in the last period of time, configurable in settings as number of months from 1 - 12.
- [x] Research possible ways to have RSS posts go through a search step so that users can be notified if a post body contains information about a game in their library. Possible grepping of matched game names.
- [x] Add a notification system to the launcher, for completed transfers, newly detected executables in the watched folder, new updates, and new RSS items.
- [x] Add optional client-side post-processing of fetched game assets: artwork, logos, etc, to improve disk space, and application performance (resizing to a standard resolution, compressing to a standardised format and quality level, for example). Include that in a new settings section "Storage".
- [x] Also in Storage, a bar to show disk usage, including Loosey Launcher data, stored game assets, and any other disk usage listed as "Other", and free space.
- [x] Also in the same section as the image post-processing options, include a running total of reclaimed disk space, and % reduction.

Editable playtime and the Recently played shelf landed on `dev` as `f574d5f`. [Library PR #37](https://github.com/H4RL33/lg_launcher/pull/37)

Storage and fetched-artwork optimization landed as `e0eac4b`. Launcher notifications, Windows Shell delivery, and RSS title matching landed as `40515a4`. [Storage PR #36](https://github.com/H4RL33/lg_launcher/pull/36) · [Notifications PR #38](https://github.com/H4RL33/lg_launcher/pull/38)

Transfer controls, linked games, and the torrent resume fix landed as `f3cc050`. A controlled capped torrent fixture verified all 8 MiB after gameplay pause, publication, and manual seed stop. [Transfer PR #39](https://github.com/H4RL33/lg_launcher/pull/39)

## Follow-up preview refinements

These refinements shipped as `v0.1.20-next.2` from `next`. [Published prerelease](https://github.com/H4RL33/lg_launcher/releases/tag/v0.1.20-next.2) · [Windows verification](https://github.com/H4RL33/lg_launcher/actions/runs/46313510627) · [Commit d4a391a](https://github.com/H4RL33/lg_launcher/commit/d4a391a2517c5b481cc87620f1d57f473b5e7462)

- [x] Remove the horizontal shade over Recently played artwork and add a 0–100 per-game vertical logo position in Manage metadata.
- [x] Suggest Steam matches for titles typed in the App ID field in Add game, Edit game, and tracked-transfer registration.
- [x] Show library game mentions found in the feed-supplied article body on Home and RSS cards.

## Preparation

1. **Port branding, the picker, and browser polish in focused changes.** The direct application checks found overlaps with current `dev` in both saved patches. Start from the current tree and preserve v0.1.19 transfer staging, browser hover behaviour, and dependency pins. The local recovery bundle, picker patch, and three untracked search-provider icons are under `.build-work/branch-closeout/`. Verify branding with an upgrade from the existing installer and verify picker operations using disposable files. [Build and test guide](source/build-and-tests.md) · [Web workspace](source/desktop/web.md)
2. **Start the library changes with editable playtime.** Use the existing game editor and save path. Treat the entered hours and minutes as the total shown for the game, preserve session history and last-played time, and cover later tracked sessions and saving older profiles. For Recently played, filter by the selected 1–12 month cutoff and reuse the shelf navigation. Create a landscape card in the launcher’s existing style, with a smaller landscape derivative and the existing logo and title fallback. Verify empty, single-item, and overflowing shelves. [Library views](source/desktop/library.md) · [Profiles and sessions](source/core.md) · [Artwork](source/desktop/steam.md)
3. **Establish a transfer baseline before tuning.** Use a controlled peer and throttled connections to measure long transfers, interruptions, resume behaviour, and final file validation. Compare with qBittorrent under the same conditions. Use the existing transfer snapshot for counts and progress. Test pause and resume separately for BitTorrent and browser downloads, preserving manual stops. Establish what both engines can enforce before exposing the bandwidth cap. For downloads registered as games, cover active, complete, failed, and removed transfers and the explicit transition to a launchable game. [Web workspace](source/desktop/web.md)
4. **Connect in-app and Windows notifications to existing events.** Build the in-app surface in the launcher’s existing style. Use completed transfers, newly discovered executables, new update versions, and newly fetched RSS items as the first sources. Deduplicate events on refresh and restart, and route both notification surfaces to the relevant view. Verify delivery and activation from portable and Setup installs. Prototype RSS matching against parsed article text with local, case-insensitive title matching. Include tests for common-word titles, duplicate articles, and one article matching several games. [RSS](source/desktop/rss.md) · [Official updates](source/desktop/updates.md)
5. **Build Storage around measured disk usage and an opt-in optimizer.** Account for the profile volume with mutually exclusive launcher data, fetched assets, other used space, and free space. After opt-in, automatically process existing and newly fetched artwork. Run the backlog in the background with interruption and resume handling. Preserve logo transparency and custom imports. Stage and validate each optimized file before replacement, keeping the prior file if conversion fails or saves no space. Use measured byte differences for the reclaimed total and reduction percentage. Reuse the existing preference controls and create a segmented usage bar in the launcher’s style. [Preferences](source/desktop/settings.md) · [Artwork](source/desktop/steam.md)

The Social Tools section below is the v0.2 workstream. Start its design with account access and storage, then build friends and presence before community posts, reviews, and activity. Keep the private sign-in ID separate from shareable friend codes and settle moderation roles, review limits, and storage ownership before implementing those surfaces.

## Next major feature set - Social Tools (v.0.2)

- [ ] Add opt-in user accounts through a unique ID system rather than PII, users who want an account will generate a new identification number, which they keep safe externally and use to log-in etc. If this number is lost, they lose the account. Add ability to edit username, avatar, and a short (300-char) bio.
- [ ] User identification numbers (UINs) will be 16-digits consisting of four four-digit segments.
- [ ] Login attempts will be aggressively rate-limited to avoid brute-forcing into accounts by guessing random numbers.
- [ ] Add a friends system for those user accounts, with friends added via persistent user account friend codes, and request acceptions.
- [ ] Add a notification for when a user's friend is playing a game, akin to Steam.
- [ ] Extend game details to also include a Community section, reached by a new button on the game details pages. Game community pages are like forums, or subreddits, where users can post text content such as questions or discussions, and screenshots, with community-appointed moderation.
- [ ] Strictly one community page per game, matched via Steam App ID.
- [ ] Extend the community system to also allow for user reviews of a game, with a character limit and Recommended/Not Recommended/Undecided options. A user can only leave one review per game, they can edit their review anytime, but a persistent history is kept along with playtime records at each review point, and, optionally, their PC specs included with the review.
- [ ] Add a brief social section to a game details page reached by scrolling, which includes entries for when a user's friend(s) may add that game to their library, leave a review, post to the community page, and also include a grid of user pfp's of all their friends that play the game too (i.e. have it in their library).
- [ ] User generated content, reviews, text posts, screenshots, avatars, account data, will be stored server-side on our own infrastructure; I haven't got that infrastructure setup yet, but have connectors in-place. User identification numbers will be hashed.

## v0.2 transfer improvements

- [ ] Add an optional connection to the user's own qBittorrent instance through its authenticated Web API. Let Downloads submit magnets and torrent files, show progress and peer counts, and use qBittorrent transfer controls. Keep game-linked progress and executable setup working by mapping the download path to a location the launcher can access. [qBittorrent Web API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29)
- [ ] Deprecate and remove the built-in torrent client and its MonoTorrent dependency after the qBittorrent integration is ready. Document how users can finish or migrate existing jobs while preserving their downloaded files and linked games.

## v0.2 delivery sequence

- [ ] **Unified sidebar.** Put the navigation buttons, Library, Collections, and Settings in one vertical scroll area. Each section opens to its full height or collapses to its heading. Preserve separate sort controls, selected rows, transfer status, and keyboard access. Test with both sections longer than the viewport. [Library views](source/desktop/library.md) · [Desktop verification](source/desktop/verification.md)
- [ ] **Home Library column fitting.** Use the available grid width to fit complete columns and keep the rightmost card inside the viewport through resize and interface scale changes. Check widths around column breakpoints. [Library views](source/desktop/library.md)
- [ ] **Accounts and profiles.** Design the first slice around a provider-neutral server contract. Generate the four groups of four digits securely and preserve leading zeroes. Treat the UIN as a private login credential and use an independent internal account ID and shareable friend code. Store a server-side, keyed verifier and apply throttling before credential validation, including for unknown UINs. Define session expiry and sign-out, profile and avatar ownership, and the 300-character bio limit. Verify against a disposable service before choosing production infrastructure.
- [ ] **Friends and presence.** Start with friend-code lookup, request acceptance and removal. Publish game presence to accepted friends with user control, expire stale sessions, and use the existing notification path for game-start alerts. Keep friendship and visibility checks on the server. [Notifications](source/desktop/notifications.md) · [Profiles and sessions](source/core.md)
- [ ] **Community and reviews.** Enforce one community per Steam App ID and one review per account and game on the server. Define moderation appointment, reporting, content limits, and attachment handling before exposing posting. Record each review revision and its playtime. Include PC specs only when the author opts in. Expose friend activity and profile pictures through the same friendship and visibility rules.
- [ ] **qBittorrent connection and queue.** Start with a disposable qBittorrent 5.x WebUI fixture and an authenticated connection check. Use the server's session cookie and query the Web API version. Add magnets and file uploads, then map launcher-owned jobs by torrent hash into the existing Downloads presentation. Test reconnect and duplicate submission before enabling controls. Keep browser downloads on WebView2. [qBittorrent Web API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29) · [Transfer source map](source/desktop/web.md)
- [ ] **qBittorrent handoff and built-in engine retirement.** Verify localhost and mapped remote download paths, including single-file and multi-file output. Reconnect linked games after restart and allow executable setup once the completed files are reachable. Document what can be rechecked in qBittorrent and how to recover partial files. Remove MonoTorrent after the replacement and migration flow pass with disposable downloads and existing-profile fixtures. [Build and test guide](source/build-and-tests.md)

The unified sidebar and Home Library column fitting landed on `dev` as `bb7d555`. [UI refinements PR #45](https://github.com/H4RL33/lg_launcher/pull/45)

The provider-neutral Social Tools account and profile design landed on `dev` as `d4e7575`. It covers enrollment, sign-in, shared limits on login attempts, sessions, and profile and avatar ownership. [Social Tools design PR #46](https://github.com/H4RL33/lg_launcher/pull/46)

The first Social Tools implementation is in review. It provides enrollment, private-number sign-in, in-memory sessions, username and bio editing, and a separate friend code. The Windows tests use a disposable account service fixture. Production storage and admission, avatar editing, and the friend and community features continue after this slice. [Social Tools accounts PR #48](https://github.com/H4RL33/lg_launcher/pull/48)

Transfer Manager's qBittorrent connection check is in review. The client authenticated against a disposable qBittorrent 5.3.0 instance and reported Web API 2.16.2. The Windows Web fixture also verified invalid addresses, rejected credentials, and the visible version result. [qBittorrent connection PR #47](https://github.com/H4RL33/lg_launcher/pull/47)

The first qBittorrent probe used a disposable loopback profile. qBittorrent 5.3.0 issued a session cookie with HTTP 204. A request using that session could list the queue, and the API refused it after logout. The implemented check accepts that empty login response and confirms access through authenticated version requests. [qBittorrent 5.3.0 authentication source](https://github.com/qbittorrent/qBittorrent/blob/release-5.3.0/src/webui/api/authcontroller.cpp)
