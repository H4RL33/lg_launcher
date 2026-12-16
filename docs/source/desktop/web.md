# Web workspace

[Desktop source index](README.md) · [UI catalog](../../ui/README.md)

The Web icon in the sidebar opens a workspace with Browser, Downloads, and Files in a symbolic rail on the right. **Home → Library** is the full game library. The sidebar game and collection lists still open their respective details.

## `avalonia/LGLauncher.Desktop/Launcher.Web.cs`

Builds the three Web sections on demand and keeps each attached when the user switches sections or navigates through the launcher. Its separate height-constrained host leaves scrolling to the active Web section. Switching tools uses the launcher’s view animation, with the browser animation limited to its chrome so the native page stays in place. Rows in Downloads and Files share the same hover style and accent tint. The tint marks a Files selection or a row with its context menu open. **Open in Files** and **Open target folder** can pass a file or folder directly to the explorer. Mouse Back returns to Downloads and Forward reopens that destination. Web data lives within the active profile's `web` directory. Browser downloads go to the launcher downloads directory, which defaults to `web/Downloads` under the profile. It also controls the Downloads shortcut. Each BitTorrent transfer uses the folder chosen when it is added.

[Web workspace source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.cs) · [Application shell](app.md)

Files and Downloads use shared column widths for their headers and rows. The table cell grids keep those widths when the header sizes to its contents and the rows fill a wider viewport.

## `avalonia/LGLauncher.Desktop/Launcher.Web.Browser.cs`

Hosts Avalonia NativeWebView with the Windows Evergreen WebView2 runtime, which supplies page rendering and native navigation history. The square, full-height address field sits above square tabs that span the width of their strip and scroll as they overflow. The **New tab** icon is in the address bar and each tab includes its own close icon. Browser settings can hide the tab strip when only one tab is open. The tab strip slides up when hiding and down when showing. The bookmark icon opens the saved list and its **Add current page** action with the shared view transition. Both transitions respect the motion preference. A blank tab needs no browser process. The first address opens WebView2 for that tab and subsequent tabs share the same runtime profile under `web/Runtime`. The browser permits up to twelve open tabs. The toolbar arrows and mouse Back and Forward buttons use the active tab’s native navigation history. The launcher blocks automatic pop-ups by default, opens allowed HTTP and HTTPS pop-ups in tabs, and routes user-requested Magnet links to the launcher confirmation. A configured homepage opens in new tabs. When a search engine is configured, the address bar also accepts search terms. The page fills the viewport, and the browser disables WebView2’s status bar to suppress hover URL previews. Choosing **Always open** and adding a download remembers the confirmation preference for the current profile. Every Magnet link still opens the download folder picker. **Settings → App Behaviour → Miscellaneous** can restore the prompt. Ordinary web content has no access to launcher host objects or web-message handlers. The browser blocks other top-level external URI schemes and hides the native surface behind launcher modals.

When the runtime fails to start or its browser process stops, the tab keeps its address. Use **Reload** to retry with a fresh controller. A page renderer failure also offers reload. A browser process exit ends the downloads that depended on that process.

Browser downloads use WebView2's native transfer operation, including the original page session. They continue when changing sections or closing their tab. The launcher retains a closed tab's controller until its downloads terminate, then removes it. An interruption that WebView2 can resume keeps its partial data and offers **Start** in Downloads.

[Browser source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Browser.cs) · [Avalonia WebView](https://docs.avaloniaui.net/docs/app-development/embedding-web-content) · [WebView2 Runtime](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/distribution)

## `avalonia/LGLauncher.Desktop/WebContentBlocking.cs`

Enables extensions in the shared Windows WebView2 environment and installs bundled uBlock Origin Lite before the first page loads. It extracts the pinned archive once under the profile’s `web/uBO-Lite/<version>` directory, reuses the same profile installation across launches, and removes registrations for older bundled versions when a replacement is installed. WebView2 applies the extension’s default rules for ads and trackers. The Browser settings switch enables or disables the installation in the running profile. If WebView2 cannot enable the blocker, the browser displays its status and keeps browsing available.

[Content blocking source](../../../avalonia/LGLauncher.Desktop/WebContentBlocking.cs) · [WebView2 extension API](https://learn.microsoft.com/en-us/microsoft-edge/webview2/reference/win32/icorewebview2profile7)

## `avalonia/LGLauncher.Desktop/uBOLite.edge.zip`

The official uBO Lite Edge archive is embedded so portable and Setup builds can install the extension offline. The bundled version is 2026.1124.1811 and includes its upstream license and notices. To update it, verify the replacement archive’s SHA-256 against the upstream release, update the version and license notice, and run Web verification.

[Bundled Edge archive](../../../avalonia/LGLauncher.Desktop/uBOLite.edge.zip) · [Upstream release](https://github.com/uBlockOrigin/uBOL-home/releases/tag/2026.1124.1811)

## `avalonia/LGLauncher.Desktop/WebBookmarks.cs`

Checks address schemes and normalizes addresses typed without a scheme to HTTPS. With a search provider selected, plain search terms use its URL template with an escaped query. The custom template must be an HTTP or HTTPS URL containing `%s`. Bookmarks store the title and absolute URL in `web/bookmarks.json`. Saving uses a temporary file alongside the previous file. Bookmarks survive restart and browser tabs are session-only.

[Address and bookmark source](../../../avalonia/LGLauncher.Desktop/WebBookmarks.cs)

## `avalonia/LGLauncher.Desktop/WebTransfers.cs`

Owns browser and BitTorrent transfer state for the current session. It starts MonoTorrent after the first accepted Magnet link. It opens magnets in metadata-only mode, validates their output paths, and starts payload download in the same MonoTorrent manager so it can reuse the peers it already discovered. The pinned package exposes metadata-only startup through an internal overload. Browser and torrent payloads start in a visible, uniquely named `.part` folder directly in the chosen destination. A claim records the directory identity in the destination's locked transfer session. The Files view shows the staging folder and protects its contents while the session is live. The torrent engine keeps private scratch data under `web/.transfers`. Magnet metadata lookup times out after two minutes. Direct HTTPS `.torrent` links supply metadata and retain the publisher’s full tracker list and any web seeds. RSS also accepts HTTP descriptors. Both routes limit the response to 8 MiB and 20 seconds, validate HTTP(S) redirect addresses, and reject HTTPS downgrades. MonoTorrent defaults to IPv4 with DHT enabled and can bootstrap from multiple routers if some are unreachable. The user can set IPv4, IPv6, or both for peer connections and can limit a family to a specific local address. DHT is available when IPv4 is enabled. The queue uses MonoTorrent’s transfer rates and calculates session ratio from uploaded and downloaded payload, including across Stop and Start. Completed transfers are moved into their selected destinations without overwriting existing files. Multi-file torrents publish their staging folder by its verified Windows handle. The queue keeps each browser download’s starting destination when the preference changes. Stop keeps data in the active session, and Start resumes the browser operation or rechecks existing BitTorrent pieces. Remove keeps completed files in place and moves retained partial data under `.transfers/retained` in the selected destination. The explicit deletion option checks ownership of completed output and leaves changed or separately added files alone. The Stop ratio keeps completed torrents seeding from their published paths until the target is reached or the user chooses Stop. Fresh profiles and profiles without an explicit value use 1.0. A value of 0 stops on completion. Closing the launcher allows up to three seconds for the queue to stop. The launcher releases a destination's session lock when its last staging directory is published or released. A later transfer session can reclaim abandoned private scratch from a verified session directory. Visible partial directories left after an interruption, including those created by older launcher versions, remain on disk for recovery through Files once their session is inactive. Completed files remain on disk and the next launch starts a new queue.

[Transfer engine source](../../../avalonia/LGLauncher.Desktop/WebTransfers.cs) · [MonoTorrent](https://github.com/alanmcgovern/monotorrent)

Transfer Manager applies separate download and upload limits in KiB/s across built-in torrents immediately. Zero means unlimited. qBittorrent uses its own limits and seeding settings. Native browser downloads keep their page session and WebView2 supports pause, resume and cancel without offering a rate limiter. Optional gameplay pausing covers browser downloads and launcher-owned torrent jobs, including new transfers, and resumes held transfers after the last tracked game exits. A manual Stop during gameplay keeps that transfer stopped. [WebView2 download operation](https://learn.microsoft.com/en-us/dotnet/api/microsoft.web.webview2.core.corewebview2downloadoperation)

## `avalonia/LGLauncher.Desktop/QbittorrentTransfers.cs`

Saves qBittorrent connections and launcher-owned jobs to the profile's `web/qbittorrent.json` via a temporary file. Windows DPAPI binds the encrypted password to the current Windows account. Older profiles default to the built-in torrent engine. Each saved job retains its original connection and path mapping. Editing the default applies to new submissions, and updating credentials for the same address and username refreshes those credentials on existing associations. Path translation observes Unix case and Windows path boundaries. Rejects traversal and invalid Windows names.

[qBittorrent transfer profile](../../../avalonia/LGLauncher.Desktop/QbittorrentTransfers.cs) · [Transfer settings](settings.md#avalonialglauncherdesktoplauncherwebsettingscs)

## `avalonia/LGLauncher.Desktop/WindowsProtectedSecret.cs`

Uses Windows DPAPI to protect and recover credentials scoped to the current Windows user. qBittorrent credentials and the SteamGridDB API key use the same encoded blob format and store their protected values in their respective profiles.

[Windows protected storage source](../../../avalonia/LGLauncher.Desktop/WindowsProtectedSecret.cs)

## `avalonia/LGLauncher.Desktop/WebTransfers.Qbittorrent.cs`

Routes magnet links and validated .torrent descriptors to the selected qBittorrent WebUI. A submission reuses its configured category or creates it if missing. The selected destination is the save path. qBittorrent preserves the torrent's original layout and applies its own file checking at that destination. Automatic category moves and alternate incomplete download paths are disabled for the new job. The job record keeps its transfer ID, info hashes, original connection, ownership tag, and gameplay hold. Saved jobs in older `Loosey-<id>` folders retain their save paths and recorded folder identities. The launcher checks the server for an existing hash before submitting. A poll refreshes progress, peers and speeds for recorded torrent hashes, including after changing engines or restarting the launcher. Two consecutive successful polls without a saved hash retire its local job, incomplete path protection and row. Jobs without a known content path get eight polls to allow for delayed magnet registration. A server failure resets the count. A matching hash with a changed tag disables commands. Remote removal never sends a delete command or removes payload files.

The mapped Windows payload becomes available for Files and game setup when qBittorrent reports completion and the path can be reached. An unavailable share affects local actions while the WebUI still reports progress. Background file availability probes run independently of WebUI requests. Discovery, registration, launch, and Files protect the reported payload inside a shared destination while the download is incomplete. A magnet has no protected path until qBittorrent reports one. Older jobs protect their dedicated folders. An active seed still blocks archiving its mapped payload. Start, Stop, and Remove verify the hash and ownership tag through the original connection. Remove keeps torrent files in place. For older jobs with a dedicated folder, **Remove and delete files** also checks the original save and payload paths and the identity of that folder. [qBittorrent Web API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29)

[qBittorrent queue source](../../../avalonia/LGLauncher.Desktop/WebTransfers.Qbittorrent.cs) · [WebUI requests](../core.md#srcqbittorrentconnectioncs)

## `avalonia/LGLauncher.Desktop/WebDhtEngine.cs`

Keeps the latest nonempty IPv4 DHT routing nodes in the profile’s `web/dht-nodes.bin` on graceful shutdown. A fresh engine checks and reuses that cache alongside its bootstrap routers. A missing or invalid cache falls back to router discovery, and an empty session preserves the last usable snapshot.

[DHT source](../../../avalonia/LGLauncher.Desktop/WebDhtEngine.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Web.Transfers.cs`

Builds the Downloads table beneath a full-width field for Magnet and HTTPS `.torrent` links. Rows show name, source, status, progress, size, download and upload speeds, ETA, and ratio. Progress is shown as a percentage or a dash when the size is unknown. The table scrolls horizontally in narrow windows. Column headers and values align left. Drag a column’s right header edge to resize it, or double-click the edge to fit its contents. Right-click anywhere across a row for the shared animated menu with Start, Stop, Remove, and Open target folder. Completed downloads also offer Open in Files. Invalid transfer submissions display a timed amber warning beneath the address bar. Remove uses the standard menu foreground. The removal confirmation offers a file deletion action for built-in transfers and older qBittorrent jobs with dedicated folders. New qBittorrent jobs use a keep-files confirmation. Hover over the status for the full message or over the size for the received byte count. Browser progress and download speed are sampled on the UI thread while transfers are active.

[Downloads source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Transfers.cs)

The Downloads table and linked sidebar rows show **qBittorrent unavailable** when polling loses the connection. For a linked download, this takes precedence over the last reported percentage until polling recovers or the files are available for setup.

On startup, an enabled default connection on a loopback address can show the shared **Start qBittorrent?** confirmation once. The desktop executable must be present in a standard Windows install location, the process must be closed, and the configured port must refuse a local connection. Accepting the prompt rechecks the connection, process and port before launching the desktop client. Existing transfer polling reconnects when the WebUI is ready.

Seeds and Peers each show connected and tracker-reported counts. Peers counts downloading peers separately from seeds. When multiple trackers report totals, the table uses the highest reported count for each group. A dash indicates unavailable data, including swarm size for trackerless torrents.

Choose **Add game** from a download's context menu or select its name in the **Game source** field of the library's Add game dialog. The sidebar displays the transfer's progress. Publishing the files changes the library entry to **Awaiting setup** immediately. Torrents can continue seeding or finish cleanup after the game reaches that state. Failed, cancelled, and removed transfers leave their library entry in place with their recorded outcome. An unfinished transfer from a previous session displays **Transfer interrupted**, including after a normal quit. Files published during shutdown remain available for setup. In game details, **Set up executable** opens the editor so the user can choose an existing installed executable before Play becomes available.

Watched-folder discovery skips live staging directories. The ordinary Add, Edit, and Launch commands check staging ownership too. The setup editor enables its executable field when the transfer ends and opens Browse in the published folder. If saving a terminal transfer outcome fails, the library restores its previous fields and retries the update while the launcher is open. Releasing a transfer discards its gameplay callbacks before queued resume commands run.

The linked library entry publishes progress from the same transfer snapshot that drives its status. Active and paused downloads reveal colour from the left of the portrait and sidebar icon. The unrevealed portrait stays grayscale and uses the blur setting from Library. The progress bar sits evenly inset along the bottom of the portrait frame. When the transfer size is unknown, the portrait is all grayscale and the bar stays empty. The regular artwork returns when the transfer ends or publishes an output path.

## `avalonia/LGLauncher.Desktop/Launcher.Web.Files.cs`

Builds a scrollable table for the current directory with name, type, size, and local modification time. Its left-aligned columns can be resized by dragging their right header edges. Double-click an edge to fit the column, including names in virtualized rows. A full-width path bar holds symbolic actions for folder navigation, refresh, and opening the current selection. Downloads is available from Quick Access beside the table. Right-click a folder row to pin it. It enumerates on a background thread and ignores older results after the location changes. Folder navigation slides the listing in the direction of travel. Hidden files and extensions are shown by default. Hidden and cut items are dimmed, and folder icons use the active colourway’s yellow. Clicking empty table space, pressing Escape, opening a context menu, or leaving Files clears the ordinary selection. A context menu highlights its own row until it closes. Open in Files from a transfer still selects the requested file. The mouse Back and Forward buttons step through up to 64 destinations in the current session, including paths opened through Quick Access and Downloads. Files prevents opening live staging directories and their contents. After the session ends, any remaining visible partial directory can be browsed and its files recovered. The Open or Run action uses the file’s parent as the working directory. Executables and other recognised active file types prompt for confirmation. Batch scripts use a cog and run via Windows Command Prompt with the validated path passed in the child process environment. Files launched this way are independent of game-library registration and playtime tracking.

[Files source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Files.cs)

The path bar includes a **New Directory** button in Files and in the shared picker. It opens the existing name prompt for the current folder and refreshes the listing after creation. The button is disabled while the listing loads, when the folder is unavailable, and during a pending file operation.

## `avalonia/LGLauncher.Desktop/Launcher.Web.Files.Operations.cs`

Adds the animated item menu for Rename, Copy, Cut, Delete, and Run for executables, plus Quick Access actions for folders. Copy and Cut use the launcher’s file clipboard. In the listing background, Paste, New Directory, and Go Back act on the current folder. Delete uses the Windows Recycle Bin. Holding Shift changes the action to red Destroy and opens a confirmation before permanently deleting the item. File operations validate the source and destination and protect in-progress downloads. An empty transfer bookkeeping directory can move with its containing folder. Files and the picker share the item, folder, and background menus. Each view tracks its own file clipboard and navigation.

[File operation source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Files.Operations.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Web.Files.Picker.cs`

Hosts the shared Files view in a titleless, fixed-height modal with its own selection and Back and Forward history. It uses the same directory slide, path bar, Quick Access, drive roots, and context menus as Files. The footer shows the selected path beside **Cancel** and **Use this file** or **Use this folder**. File selection uses the caller’s supported extensions and double-click confirms the highlighted file. Folder selection shows files for context-menu operations and confirms the current directory. The address bar sits flush at the top of every picker. The caller supplies an accessible name. Downloads and the default downloads-folder setting use folder selection. It starts at the configured Downloads directory and falls back to the profile Downloads directory when needed. The same modal handles local game executables, library folders, custom artwork and audio, RSS imports, and mod files and folders.

[File and folder picker source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Files.Picker.cs)

The Web fixture checks that **New Directory** stays visible and enabled in the folder picker toolbar at narrow, typical, and wide window sizes, and captures each state.

## `avalonia/LGLauncher.Desktop/Launcher.Web.Files.QuickAccess.cs`

Shows a fixed Downloads shortcut alongside user-pinned folders in the Files sidebar. Folder and shortcut menus use the launcher’s shared animated context menu. The launcher resolves a folder before pinning it and saves shortcuts in `web/quick-access.json`. It loads the pins independently of the game library. Local pickers also list saved game and archive directories before the drives, using nicknames when present. These shortcuts display the full path on hover and are managed in Storage.

[Quick Access source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Files.QuickAccess.cs)

## `avalonia/LGLauncher.Desktop/Web.LICENSE.txt`

Carries the license notices for Avalonia Controls WebView, the WebView2 SDK, MonoTorrent, bundled uBO Lite, and the Microsoft Edge archive included with Loosey Launcher. The extension archive also includes its full license and third-party notices. The desktop project embeds the file in both portable and Setup builds.

[Web dependency notices](../../../avalonia/LGLauncher.Desktop/Web.LICENSE.txt)

## `avalonia/LGLauncher.Desktop/Launcher.Web.Verification.cs`

The column fixture checks every realised column after dragging and auto-fitting a header. It also captures the resized Files table at narrow, typical, and wide window sizes.

Uses a fresh launcher profile and a loopback server to check Web navigation, tab history, bookmark persistence, the Magnet confirmation, and the WebView2 download-to-Files handoff. It checks the symbolic rail, address bar placement, tab-strip width, overflow and slide transitions, the bookmark transition, bundled provider icons, the three settings pages, live ad blocking, automatic pop-ups, the homepage, and custom address-bar searches. It exercises animated transfer and folder menus, the timed warning, the two removal choices, a live browser stop and resume, Quick Access pinning and navigation, changing the download folder, batch confirmation, file menu operations, and column drag resize and auto-fit. A queued torrent keeps its visible and protected partial directory while the fixture switches views. The staging fixture checks live and temporarily unreadable ownership claims, previous-version session locks, recovery of visible partial files, cleanup of abandoned private scratch, and renaming a completed download folder. The fixture hovers a page link at each tested window width and checks that the viewport stays full-height with no URL popup. It sends mouse Back and Forward to the launcher and the native renderer, checks in-session Files history, and follows a transfer context menu’s target folder back to Downloads and forward again. An offline browser fixture checks that uBO Lite blocks a request and replaces another with its local script. It captures the workspace at 730, 1230, and 1600 dips, with separate native page captures because an Avalonia bitmap omits the native child window.

[Web fixture source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Verification.cs) · [Build and test guide](../build-and-tests.md)

The Files and folder-picker fixtures verify that the toolbar command opens the name prompt and displays the new directory after creation. The layout checks include the command alongside the other path bar controls.

The linked-download fixture uses isolated cached Steam media. It checks that the progress bar fits the portrait even when the source artwork is wider than the frame, and samples grayscale detail with blur enabled and disabled. It captures the blur preferences, checks that the selected strength survives switching the effect off and on, and checks the colour boundary in the sidebar icon. It advances the same transfer from 25% to 75%, checks the empty bar when the total size becomes unknown, and samples an archived icon for grayscale.

The Transfer Manager fixture checks invalid addresses, rejected credentials and authenticated version discovery against a loopback WebUI endpoint. It verifies Save requires a current test and that the password is masked, cleared and protected by Windows. The same fixture checks category reuse, direct mapped saves with the original torrent layout, scoped incomplete protection, shared-destination removal, older dedicated job records, ownership and duplicate protection, restart and engine changes, control through the original server, and gameplay pause and resume. The fixture captures the connection dialog, active backend switch, and keep-files removal confirmation at 730, 1230, and 1600 DIPs, limited by monitor size.

The transfer-only fixture also reopens the profile after shutdown to check that an unfinished linked download displays **Transfer interrupted**, an earlier cancellation keeps its recorded outcome, and a transfer published while closing stays **Awaiting setup**.

## `avalonia/LGLauncher.Desktop/TorrentPauseVerification.cs`

The `--verify-torrent-pause` entry point creates a transfer queue in a disposable directory, binds peers to IPv4 loopback, disables DHT, and applies a shared 180 KiB/s download cap. After the first MiB it pauses for gameplay, checks that progress stays fixed, resumes, and waits for publication. It then pauses and resumes seeding, manually stops the seed, and checks the reported and connected seed counts. [Verification source](../../../avalonia/LGLauncher.Desktop/TorrentPauseVerification.cs) · [Fixture driver](../../../tests/verify_torrent_pause.py)

### Controlled transfer measurements

On Windows, MonoTorrent 3.0.2 and qBittorrent 5.3.0 downloaded the same generated private torrent from a single loopback peer delivering 16 KiB blocks at a nominal 384 KiB/s. Both used new data directories. An interruption closed the peer socket after 3 MiB, then allowed immediate reconnection. Each completed file was compared byte for byte with the source.

| Payload and condition | Launcher elapsed | qBittorrent elapsed |
| --- | ---: | ---: |
| 8 MiB, uninterrupted | 23.3 s | 32.7 s |
| 8 MiB, one disconnect | 22.7 s | 92.3 s |
| 40 MiB, one disconnect | 109.1 s | 178.4 s |

These are single-run, end-to-end timings including startup, completion polling and client shutdown. In the longer interrupted run the peer measured 108.6 s and 167.1 s respectively from first to last block sent. The fixture isolates piece handling and reconnection with one known peer. Public swarm discovery, Internet routing and multi-hour behavior require separate measurements.

In a separate 8 MiB run the launcher finished in 42.7 s with a 180 KiB/s download cap. After a two-second gameplay pause using MonoTorrent's native paused mode, it stayed one 64 KiB piece short through the 180 s deadline. Stopping the peer session for gameplay and restarting the same manager retained the verified pieces and published the correct file in 45.2 s. The queue records payload counters before stopping to preserve the seeding ratio.
