# Shared library and services

[Source map](README.md) · [Desktop](desktop/README.md)

These files are linked into the .NET 10 Desktop project. The Windows core fixtures compile the shared profile, Steam, game session, notification, and qBittorrent connection code with the same SDK. Artwork framing is exercised through the desktop checks.

## `src/Library.cs`

[Source](../../src/Library.cs)

- **Purpose** — Owns the saved format for games, collections, preferences, and artwork framing. `LibraryStore` reads and writes `library.json`, keeps a recovery backup, normalises older profiles, and resolves launcher-managed artwork paths. Optional fields let existing profiles default to hardware rendering, game artwork accents, the built-in blue accent, and enabled contribution reminders with zero recorded game returns. Desktop saves a custom default accent as `DefaultAccentColour` in `#RRGGBB` form and omits the value for the built-in blue. This file also holds discovery scanning and the debounced folder watcher. The collection evaluator supports legacy genre filters, newer genre/tag rules, and manual membership.
- **Depends on** — .NET Data Contracts and JSON serialization, filesystem and timer APIs. Artwork and metadata are recorded by ID and source, with the display layer responsible for loading them.
- **Used by** — The Avalonia launcher shell and its settings, collections, RSS subscriptions, and artwork code. `GameCollection.IconName` optionally stores a Lucide name for a sidebar override. `ArtworkFraming.cs` uses `ArtworkPosition` bounds. Core and migration fixtures exercise serialization, rule matching, and discovery.

A packaged Windows game saves the optional `WindowsAppId` (AppUserModelID) and an empty executable path. Existing executable games omit the app ID.

The optional `ReconstructArtworkBackground` preference defaults to false for existing profiles and is omitted when off. It takes effect only during Depth Parallax.

The optional `ArtworkEncodings` preference stores format, quality and resolution preset by Steam artwork folder. The Desktop optimizer supplies defaults for absent or unsupported values.

The optional `Libraries` list stores each directory path, nickname and archive flag. The first folder of each kind supplies the legacy `Folder` and `Preferences.ArchiveDirectory` fields. On first load of an older library, the store imports both paths and distinct external destinations from recorded archives. In-place archives stay with their games. A saved empty list prevents deleted destinations from returning.

Profiles with unreadable JSON or null game, collection, or RSS subscription records fall back to the last readable backup. The first successful save after recovery replaces the unusable primary while preserving that backup. Subsequent saves resume backing up the previous primary. `ReadRecoveryCopy` lets desktop cleanup preserve imported media still referenced by the backup and defers deletion when the backup cannot be read.

The optional `UsePreviewUpdates` preference records the Next preview opt-in. The optional `UseHotfixUpdates` field records the Hotfix opt-in. The release channel accessor reads both fields and saves a mutually exclusive selection. Profiles default to Stable when neither field is set. The optional `TileColumns` and `TileMinimumWidth` preferences store the game tile column limit and width threshold. Desktop defaults to six columns and 120 px when those fields are absent.

The optional `CollectionTileColumns` and `CollectionTileMinimumWidth` preferences store the same two values for the Collections overview independently. Desktop defaults to ten columns and 162 px when those fields are absent.

`DisableDownloadArtworkBlur` stores the opt-out for downloading portraits. `DownloadArtworkBlurStrength` accepts 25, 50, 75, or 100 percent. Missing or unsupported values use 50 percent, and disabling the effect retains the saved strength.

The optional `AlwaysOpenMagnetLinks` preference defaults to off and records the browser’s confirmation opt-in. Optional Web preferences provide defaults for older profiles, including enabled uBO Lite, pop-up blocking, a visible single tab, IPv4 DHT, a stop ratio of 1.0, hidden files, and filename extensions. The RSS internal-browser and internal-download-manager preferences both default to off. [Web settings](desktop/settings.md#avalonialglauncherdesktoplauncherwebsettingscs)

Optional game properties store the added date, manual tags, scale, and Steam release date, developers, and publishers. Steam details are scoped to the ID that supplied them. Collection creation dates and older game addition dates can be unknown. Dynamic rules also accept Developer, Publisher, Modded, Scale and Release year. Scale uses the saved classification including Unspecified. Release year, Developer and Publisher use current Steam details for matched games and active RAWG details for unmatched games. Is, Before and After use one four-digit qualifier. Between includes both endpoints and stores the second year in optional `EndYear`. Missing dates never match. The launcher populates Modded from installation records after loading a profile. Profiles can override the base colourway, widget radii and shadow strength, or disable playtime tracking. Optional flags hide the tile playtime caption or mod indicator, or enable friendly launch dates. Older profiles retain both captions and numeric dates by default.

`Game.PlaySeconds` stays a signed 64-bit total in saved profiles. The game editor validates whole hours and a 0–59 minute component before converting to seconds. Session recording adds to the stored total and stops at the representable maximum. Completed sessions and playtime saved when quitting store optional `RecentPlaySegments` with bounded UTC start and end times. The owner profile can include a measured session still in progress without saving it. The recent total measures the overlap of these segments with the current 14-day window, counting overlapping intervals once. Older profiles have no recent-play segment history until the launcher records a new tracked session. `RecentlyPlayedWindow` maps the optional day and month fields to 7 or 14 days, or 1, 3, 6 or 12 calendar months. Missing or invalid values default to 14 days. Older month values use the nearest supported month preset with ties rounded down. `Library.RecentlyPlayed` uses an inclusive UTC cutoff computed with elapsed days or calendar-month arithmetic, ending at the current time, and sorts all matches by launch timestamp, then title.

`Game.RecentLogoPosition` stores a 0–100 vertical placement for the Recently played logo. An omitted value centres the logo. The effective value is clamped to the supported range for display.

`Game.CustomAccentColour` is an optional `#RRGGBB` override. Omitted values use the current artwork accent preference and the launcher default fallback.

Desktop saves backdrop, portrait, logo, and game icon overrides as separate GUIDs in the current profile. `CustomArtworkPath` resolves them under `artwork/custom`. Profiles with no `CustomIconId` keep the automatic game icon. The optional `ThemeMusicFile` is a GUID plus `.mp3`, `.wav`, or `.opus`. `ThemeMusicPath` validates the complete filename before resolving it under `music`. Optional source labels are saved with each override for display in Manage metadata. Earlier overrides can have an asset ID without an original name. Existing profiles start with theme music off.

The optional `OptimizeFetchedArtwork` preference defaults to off on fresh and existing profiles.

Archive preferences store defaults for the destination directory, in-place storage, algorithm and effort. An archive record associates a title with its compressed file, original install folder, chosen algorithm, uncompressed game size and optional managed-mod installation identifier. Archives with custom access permissions or Windows download markers save a digest in `AccessControlDigest` that Restore checks before staging. The record also saves any per-game opt-in to restore with the current Windows account as owner. Existing archive records can omit the algorithm and size. The launcher reads them from the archive when needed. Profiles without archive preferences default to LZMA2, Balanced and a separately chosen folder. [Game archives](desktop/archives.md)

The optional `ArchiveUseCurrentOwner` and `PauseArchivesDuringGameplay` preferences default to off on fresh and existing profiles. The ownership preference supplies a default for new archives. Restore uses the archive record's saved choice. `ArchiveMemoryMiB` stores the selected MiB or the system memory sentinel (-1). A missing value uses the desktop compression default of 2 GiB. [Game archives](desktop/archives.md)

The optional `EnableLooseyOverlay` preference defaults to off and records whether to enable the Windows screenshot shortcut during gameplay. `DisableCaptureShutterSound` records a preference for silent capture. Older profiles play the shutter after successful captures when the overlay is enabled. [Loosey Overlay](desktop/capture.md)

An omitted `Colourway`, `WidgetRadius`, or `WidgetShadowStrength` uses Tokyo Night, 4 px, or 100% respectively. A radius of `-1` selects the original per-component theme radii. The optional `DisableContextMenuTranslucency` flag records the user's menu preference independently from `DisableTranslucency`. With both fields absent, glass is enabled globally and for menus. [Appearance settings](desktop/settings.md#avalonialglauncherdesktoplaunchersettingscs)

The optional `DisableSocialTools` preference records when the player turns off Social in Settings. `DisableSocialActivitySharing` records when they turn off presence and per-game activity sharing from Friends. Fresh and existing profiles start with Social enabled and share activity with accepted friends after sign-in. The optional `SocialGameOutbox` stores unsent game milestones scoped to the signed-in account. [Social presence](desktop/social.md#avalonialglauncherdesktoplaunchersocialpresencecs) · [Game activity publisher](desktop/social.md#avalonialglauncherdesktoplaunchersocialgameactivitycs)

## `src/ProfileStorage.cs`

Library pickers and move checks use the space available to the caller in the target directory. Volume comparisons use mount points for game moves. Callers tracking file changes can supply a complete cached breakdown. The capacity check updates Free and Other without scanning if the drive capacity is unchanged and measured categories still fit. Partial and potentially capacity-clamped results are measured again.

Nested game libraries own their installations. A nested archive library accounts for its tracked archives without hiding installations from the surrounding game library.

Measures each configured directory against its containing volume, including Windows mount points and UNC shares. A missing directory returns an unavailable result. Installed game estimates use the first folder below the watched library, or the executable's parent for other games. A game stored loose in the watched directory, at the volume root, or in a directory containing the profile contributes its executable only. Archived games and pending setups do not supply installed folders. Nested libraries have separate totals. Only distinct recorded archives and registered installations inside the selected directory contribute to its game totals.

The installed and profile folder scans skip links and other volumes, and count overlapping installed folders only once. Recorded archives take precedence over installed and profile files. Within the profile, artwork and music are game assets and other files are launcher data. Archive libraries show archive bytes, other used space and free space. Game libraries on the profile volume also show profile data and assets. Directories on a shared volume report the same drive capacity and free space. Logical lengths are bounded by the used capacity on each volume. An unavailable archive drive leaves the other measurements available. Scans can be cancelled and examine up to 250,000 entries per directory measurement.

[Source](../../src/ProfileStorage.cs) · [Storage settings](desktop/settings.md#avalonialglauncherdesktoplauncherstoragecs)

## `src/SteamCatalog.cs`

[Source](../../src/SteamCatalog.cs)

- **Purpose** — Centralises unauthenticated Steam title matching, genre and tag lookup, and downloads/cache management for game icons, headers, portraits, backdrops, and logos. It validates and de-duplicates metadata and image URLs and bounds concurrent requests. Individual feature views can render from cache and offer an explicit refresh.
- **Depends on** — `HttpClient`, `System.Text.Json`, filesystem APIs, Steam Store, Community, and asset endpoints, and the Desktop artwork decode validator.
- **Used by** — Desktop’s search/matching, game editor, artwork, logos, tags, genres, and refresh partials. `tests/CoreTests.cs` checks local parser fixtures, matching, asset selection, and transactional artwork refresh with injected responses.

Manual title search tries the full query first. When Steam returns no apps, it tries up to three word or prefix queries and orders fallback results by edit distance from the original title. The user chooses the App ID. Automatic discovery uses a single Steam query and requires a unique normalized exact match. Full Steam details include the title from the matched App ID.

Steam images are staged beside the target cache entry and decoded before publication. The validator checks one staged image at a time. Successful publication raises `ArtworkPublished` to queue a new cache entry for optional post-processing. A shared publication lock prevents an optimization from overwriting a newer Steam refresh. Unreadable candidates and canceled downloads leave the existing cache in place, and Steam can supply an alternative candidate when available. Display paths can retry unreadable cached files when fetching is available.

`GetIcon` uses the matching App ID's `community_icon` hash from Valve's store asset metadata to download the square app icon. This works when anonymous Community discussions show a content warning. The Community discussions header remains a fallback for apps without a usable metadata icon. Icons use the existing `artwork/icons/<app-id>.jpg` cache. [Steamworks app icons](https://partner.steamgames.com/doc/store/assets/community)

`GetLogo` tries standard Steam aliases first. When those fail, [SteamCMD.net](https://api.steamcmd.net/) supplies public app metadata by numeric App ID. Only hash-prefixed PNG logo paths from the matching game are accepted. The launcher constructs the Valve CDN address itself and prefers the double-resolution logo. Explicit refresh can also try Steam Store assets.

`GetShelfBackdrop` requests the standard `library_hero` asset and caches it separately from the higher-resolution artwork downloaded by `GetBackdrop`.

`GetGameDetails` fetches Steam's developer and publisher lists and parses complete English release dates for the matching app. Coming-soon and incomplete dates remain unset.

`GetReviewSummary` requests aggregate totals for public Steam-purchase reviews across languages. The Community Hub displays the score description, positive percentage, and total when they are available. The parser validates the aggregate counts independently of the number of returned reviews. [Steamworks review API](https://partner.steamgames.com/doc/webapi/IUserReviewsService)

## `src/QbittorrentConnection.cs`

Checks a user-entered qBittorrent WebUI address with an ephemeral HTTP client and cookie jar. It accepts HTTPS addresses and HTTP loopback, preserves a reverse proxy path, and rejects URLs with embedded credentials, queries, or fragments. It checks that the version endpoint requires authentication before posting form-encoded credentials. It follows no redirects and verifies the resulting session with the application version and Web API version endpoints. The server controls the cookie name. Requests and response bodies are bounded. The client attempts logout after a session is issued, including on cancellation, and then discards the cookie jar. Saved connections use the same address and cookie handling to query explicit torrent hashes, create missing categories, upload descriptors or submit magnets, and control launcher-owned torrents. Submissions use explicit save paths and accept both the older text response and the result object introduced in qBittorrent 5.2.

- **Depends on** .NET HTTP and cookie handling and the qBittorrent Web API.
- **Used by** Transfer Manager's connection dialog and the loopback core fixtures.

[Connection source](../../src/QbittorrentConnection.cs) · [Transfer settings](desktop/settings.md#avalonialglauncherdesktoplauncherwebsettingscs) · [qBittorrent Web API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29)

## `src/SocialAccountsClient.cs`

Implements the provider-neutral HTTPS account contract for enrollment, activation, sign-in, sign-out, and revision-checked profile edits. It obtains proof of work before requesting a new UIN or signing in. It preserves leading zeroes and validates the two supported ASCII formats for a private sign-in number. It requests the nine-digit shareable friend-code format and can still read legacy profiles. An optional avatar update saves fixed RGBA pixels with the username and bio. Avatar reads validate the media type and exact byte length. The client bounds response sizes and time, rejects redirects, sends credentials in request bodies, and sends sessions in bearer headers.

[Account client](../../src/SocialAccountsClient.cs) · [Social Tools desktop flow](desktop/social.md)

The signed-in account storage read validates a fixed 1,000,000,000-byte limit and a nonnegative measured usage value. The client reads a bounded conflict response to identify storage quota errors on profile and screenshot writes.

Callers with protected session storage request a remembered bearer through the account service header. The client recognizes the account's active-session limit and validates the expiry and bearer format when reading an issued session.

## `src/SocialAccountsClient.Proof.cs`

Requests an action-bound challenge from `POST /v1/challenges`, validates the wire format and difficulty, and runs the 32-stage SHA-256 solve on one background worker. Completion reports the number of accepted stages to the caller. The worker checks cancellation between batches and stops when the challenge expires. A service that answers the challenge request with `404` uses the legacy request path. A malformed challenge, a throttled request, or a rejected proof returns the error to the caller.

[Account proof client](../../src/SocialAccountsClient.Proof.cs) · [Hosted proof protocol](social-service.md#supabasefunctionssocialproofts)

## `src/SocialAccountsClient.Friends.cs`

Sends, accepts, and removes friend requests and relations with the account's current bearer session. The request field accepts nine ASCII digits and previously shared codes. The synchronized snapshot carries accepted friends, pending requests, accepted-friend presence and game starts, and recent incoming or accepted request events. Its body limit accommodates a full Unicode roster and event list. Pending participants and accepted friends can read each other's avatars with the same fixed-size RGBA validation as the owner's avatar. Older snapshots default to an empty request event list and omit pending avatar metadata.

[Friends client](../../src/SocialAccountsClient.Friends.cs)

## `src/SocialAccountsClient.Community.cs`

Lists, publishes and manages screenshot posts for a Steam App ID using the existing bearer session. Bounds JSON and image responses, validates identifiers and response media types, and preserves private image access through the account endpoint. Reads friend screenshot notifications separately from presence. [Community client](../../src/SocialAccountsClient.Community.cs) · [Hosted routes](social-service.md#supabasefunctionssocialscreenshotsts)

Sends a post or review to an accepted friend by relationship ID. Reads up to 100 incoming share events from the authenticated Community shares endpoint and validates each event's destination before passing it to the notification history.

## `src/SocialAccountsClient.Hubs.cs`

Sends bounded authenticated JSON commands for the canonical catalogue, reviews, posts, discussions, profiles, sharing settings, and recent play. The legacy screenshot client and wire format remain available. Typed review responses keep the live playtime separate from the revision snapshots. Profile recent-game entries support optional Steam App IDs, two-week playtime totals, and authored review IDs. The client distinguishes the hosted service's unknown-route response from a missing community record.

Peer profile responses can include viewer-specific access flags for recently played games, community activity, and friends. The optional `activeCommunities` array carries ranked game IDs, titles, and Steam App IDs when available. Earlier service versions can omit the array and access flags. The launcher still reads the legacy `activity` array to find review links when the recent-game response omits a review ID.

[Community pages client](../../src/SocialAccountsClient.Hubs.cs)

## `src/SocialAccountsClient.GameActivity.cs`

Reads the selected Steam App ID's private roster and activity feed, verifies the response and avatar revisions, and submits bounded batches with the current account session. The client sends the Steam App ID and milestone kind. It keeps local game titles, paths, and existing play history out of the per-game activity request.

[Game activity client](../../src/SocialAccountsClient.GameActivity.cs) · [Edge route](social-service.md#supabasefunctionssocialgame_activityts)

## `src/GameSessions.cs`

[Source](../../src/GameSessions.cs)

- **Purpose** — Separates executable launch and elapsed-time tracking from window logic. Tracks active processes and completed durations by game ID, exposes an end-of-session callback, and lets callers acknowledge durations after saving them.
- **Depends on** — .NET process, timing, and synchronisation APIs. File launches start the executable the user chose. The activation overload accepts a process factory so Windows apps use the PID returned by Windows with the same priority, completion and playtime handling.
- **Used by** — Desktop `Launcher.axaml.cs` handles launch, pauses background work as appropriate, and persists playtime. `tests/CoreTests.cs` exercises a short-lived process, its completion event, and the High priority opt-in.

`Discovery.WithPath` keeps a pending title when a launcher move changes its path. This lets the next scan identify it as already awaiting review.

The picker, discovery scan, and folder watcher share the launch extensions `.exe`, `.cmd`, `.ps1`, and `.bat`. Windows Command Prompt runs batch files, and Windows PowerShell runs `.ps1` files with the effective execution policy. Scripts receive the saved arguments and run in their containing folder. Sessions follow the process the launcher starts, so a script that starts a separate process and exits ends the tracked session when the script exits.

On Windows, Desktop can opt in to setting `ProcessPriorityClass.High` on the process started and tracked by `GameSessions.Launch`. The library stores the opt-in as `LauncherPreferences.SetProcessPriority`, with existing and fresh profiles defaulting to off. The priority change is best effort so short-lived processes and Windows access restrictions do not interrupt session tracking. High is the highest non-realtime Windows process priority class. [Windows scheduling priorities](https://learn.microsoft.com/en-us/windows/win32/procthread/scheduling-priorities)

Sessions started with tracking off still report process exit. Disabling tracking discards active and pending durations. The next launch uses the saved preference. Clearing playtime resets pending durations and restarts any active timers.

`RunningGameId` resolves a process ID to a live tracked game independently of playtime recording. Loosey Overlay uses it to validate the foreground window before capture. [Loosey Overlay](desktop/capture.md)

## `src/ArtworkFraming.cs`

[Source](../../src/ArtworkFraming.cs)

- **Purpose** — Keeps subject-aware framing and manual crop math in one place. It scores artwork detail by columns and rows, returns viewport-filling crop rectangles, and computes cursor-anchored zoom and drag positions. The positions are normalised, so framing travels with the saved library across window sizes.
- **Depends on** — `ArtworkPosition` in `Library.cs` and Avalonia geometry types.
- **Used by** — Desktop `Launcher.Artwork.cs`. Avalonia desktop smoke checks exercise saved framing, crop and zoom.

## `src/LauncherNotifications.cs`

Stores up to 100 launcher notifications and 2,048 event keys in a separate profile file. Event keys deduplicate repeated deliveries and survive restart. The store atomically saves new items, read state, and the last observed RSS article identities. It keeps up to 4,096 distinct identities per feed, 65,536 identities overall, and 1,024 feed cursors. A changed cursor gets priority within the total limits. Removing a subscription clears its cursor. A save that would exceed the 8 MiB read limit preserves the previous file.

RSS matching normalizes Unicode and punctuation, matches whole phrases case-insensitively, and uses capitalized occurrences for one-word titles. When old cached text contains invalid Unicode, matching uses the original text and treats the invalid character as a word boundary.

Social entries store a recipient key derived from the signed-in account's shareable friend code. The history limits visibility and marking as read to the active account. It deduplicates game starts, incoming friend requests, and request acceptances by kind, recipient, and event ID.

[Source](../../src/LauncherNotifications.cs)

## `src/RawgClient.cs`

[Source](../../src/RawgClient.cs) · [RAWG API](https://rawg.io/apidocs)

Uses an injected HTTP client for key checks and all-platform title searches. The first 40 results are ordered with exact titles first, retaining the service order within each group. Requests have a 15-second timeout and a 4 MiB response limit. Automatic selection accepts a single case-insensitive full title match in the first 40 results. Results keep the RAWG ID and name, local title, genres and English or language-neutral tags. For games without a Steam ID, the details endpoint supplies developers, publishers and the full ISO release date. The ID must match. TBA and incomplete dates remain unknown. The client deduplicates labels and exposes the release date to distinguish editions in the picker.

`Game.Rawg` stores the last successful match separately from Steam fields. The desktop sets the in-memory mode after reading the protected key. Disabled mode ignores the cache, fallback uses it for titles without a Steam ID and preferred mode uses it for either. Renames invalidate the association. Manual fields take priority for display. Missing RAWG fields fall back to available Steam data. Existing Steam tag rules operate on the selected store tags.

- **Depends on** HTTP and System.Text.Json.
- **Used by** the [desktop RAWG integration](desktop/steam.md#avalonialglauncherdesktoplauncherrawgcs) and the core fixtures.

## `src/SteamGridDbClient.cs`

[Source](../../src/SteamGridDbClient.cs) · [SteamGridDB API v2](https://www.steamgriddb.com/api/v2)

Queries the authenticated SteamGridDB API for game title matches and static artwork by Steam App ID or SteamGridDB game ID. It uses the icons endpoint for square game icons. Results are sorted by score or pixel area. The client limits request time and response size, accepts exact SteamGridDB image hosts including the current `cdn2.steamgriddb.com`, and fetches images without the API key. The Windows desktop client blocks redirects for these requests. Core fixtures use an injected HTTP transport.
