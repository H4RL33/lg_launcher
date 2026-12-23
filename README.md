# Loosey Launcher

Loosey Launcher is an open-source Windows launcher for the PC games you install yourself. Organise standalone games from sources such as itch.io downloads, DRM-free installers, and old discs. Download Windows Setup from the [latest stable release](https://github.com/H4RL33/lg_launcher/releases/latest). Loosey Launcher requires 64-bit Windows and the x64 .NET 10 Runtime.

For code changes, start with the [developer documentation](docs/README.md), [coding style](docs/coding-style.md), and [UI catalog](docs/ui/README.md). Automated checks run through `pwsh -NoProfile -File ./lint.ps1`.

In **About → Version & Updates**, choose **Stable**, **Next preview**, or **Hotfix**. Hotfix offers emergency fixes and future Stable releases without switching channels. Enable **Automatic updates** in App Behaviour to install supported updates automatically at startup.

## Features

### Metadata Management & Auto-Discovery

Manage each game's artworks, logos, tags, genres, and more through intuitive interfaces. Or, alternatively, search for your game on Steam to source all of this automatically!

Add a game by choosing its `.exe`, `.cmd`, `.ps1`, or `.bat` launch file. Discovery looks for the same file types in all your game libraries. PowerShell scripts run under your Windows PowerShell execution policy.

For a game launched from the Windows Start menu, open **Add game** or **Edit game**, set **Game source** to **Microsoft Store app**, then select the installed **Windows app**. Editing an existing entry keeps its playtime and metadata. Windows manages these apps, so executable-folder actions, mods and archiving are unavailable.

Loosey Launcher stores manually entered metadata and copies of imported artwork and theme music in your Windows profile at `%LOCALAPPDATA%\LG Launcher`. After saving, you can move or delete the original media files.

The optional **Backdrop visualiser** brightens highlights in the game artwork in time with theme music. Shadows and midtones stay unchanged.

In **Manage metadata**, choose a local theme music file or use **Use audio URL**. URL imports require yt-dlp and FFmpeg with libopus on your PATH. The launcher saves the downloaded theme as 128 kbps Opus and can play it offline.

For optional genres and tags, open **Settings → Storage → Game metadata → Configure** and get a personal [RAWG API key](https://rawg.io/apidocs). The launcher validates it and protects it with your Windows account. Steam stays selected until you choose RAWG. With a key, games without a Steam match send their titles to RAWG. Choosing RAWG as the default also sends matched titles. For games without a Steam match, RAWG also supplies release dates, developers and publishers. Steam-matched games keep those details from Steam. Artwork stays independent of this setting.

The launcher retries temporary RAWG connection failures automatically. If the problem persists, use **Retry RAWG** under **Settings → Storage → Game metadata** to retry with your saved key.

RAWG searches all platforms and shows exact titles first. Automatic matching requires a unique exact title among the results. Use **Manage metadata → Find on RAWG** to choose a different edition or search by another title. Save changes to apply your selection. Hand-edited genres and tags take priority. Removing the key locks the selector to Steam and hides cached RAWG data. Review [RAWG API terms](https://rawg.io/apidocs) for plan limits and attribution.

When a Steam logo is missing from the local cache and both standard Steam addresses fail, the launcher sends the public App ID to [SteamCMD.net](https://api.steamcmd.net/) for the versioned logo path. Images come from the Steam CDN.

Use **Browse SteamGridDB** in **Manage metadata** to choose a community portrait, backdrop, logo, or game icon. Configure your personal SteamGridDB API key from **Settings → Storage → Artwork** or the first time you browse. Selected artwork is stored locally when you save the metadata. The **Game icon** field also accepts a local ICO, PNG, JPEG, or BMP file. Clear it to restore the automatic icon.

### Playtime Tracking, Last Played Date, and Recently Played

Automatically add game-time to each game when finished with your session, and edit game-time anytime to keep your records up-to-date.

See when you last played a game with a short-hand or friendly-text date, and keep a shelf of your Home page for your recently played titles within a configurable time window. **Settings → Library → Home** offers 7 days, 2 weeks (default), 1 month, 3 months, 6 months or 1 year.

**Settings → Appearance** offers font previews and 13 colourway families with 37 palettes. Each square shows the canvas on the left and the selection and text colours on the right. Choose Fluent / Mica for Windows 11 styling in dark or light mode. Mica uses the Windows backdrop behind navigation and requires Windows 11 and translucency. Other configurations use solid surfaces.

### Social Tools

Bring the Steam social experience to a universal scope. Set up an account with no personally-identifiable-information required, and build up your friend network to:

- See what your friends are playing and when
- See when friends add games you play to their library

Game Community Hubs are full launcher pages for signed-in players to post text, image galleries, polls, and reviews. Steam-linked games share a hub by App ID. Games from other sources can link to an approved Loosey catalogue entry or be submitted for approval.

Use **Share** on a post or review to send it to an accepted friend. Their launcher notification opens the original item if they can still view it.

Profiles can show the game communities a player has contributed to most over the last 90 days. Select a game icon or name to open its hub. Use the Community Activity audience setting to choose who can see the section.

Reviews support Recommended, Mixed, and Not Recommended verdicts, optional system specs and game source, and independent playtime snapshots and live sharing. Each saved edit has a revision. Full-page profiles show recently played games, active game communities, and friends according to the owner's Social sharing settings. Active communities link to up to six game hubs, ranked by the posts, reviews, and comments from the past 90 days that the viewer can read.

Sections stay visible on peer profiles. A withheld section shows that the owner prefers to keep it private from the current viewer.

### Built-in Browser, Transfer Manager, and File Manager

Use the built-in web browser to open your favourite game catalogues, or anything else, with support for tabs, bookmarks, and anything else you'd need.

Implemented using the Microsoft Edge WebView2 runtime, performance is good, and memory footprint is minimal.

Open downloads from the browser in the built-in transfer manager to track progress, an ETA, and even open torrent files and magnet links to use either Loosey Launcher's built-in experimental torrent client, or connect to an external qBittorrent instance!

New qBittorrent transfers download into the folder you choose and retain the torrent's original layout. Removing these transfers from Loosey keeps their files in place. Removing one in qBittorrent clears its Loosey row after repeated successful checks. A disconnected server leaves the row intact.

When the enabled qBittorrent connection points to localhost and the desktop app is closed, Loosey can offer to start qBittorrent when you open the launcher. Linked downloads show **qBittorrent unavailable** while their connection is down.

You can mark a transfer as a game download to add it to your library. As it downloads, colour fills the game tile and its sidebar icon from left to right. The tile's bottom progress bar uses the artwork's accent colour when artwork accents are enabled.

### Archiving

Archive games you want to keep without leaving them installed. Store the lossless archive beside the game folder or in a separate folder, such as on a bulk-storage drive. Set your defaults in **Settings → Storage**, then choose the location, algorithm and effort for each game when you select **Archive**.

Use **Move game** in the game menu to move an installed game between game libraries. The launcher moves the game's entire folder, including nested launch files. This requires a dedicated folder inside a configured library. Launcher-managed mods move with the game, including edited settings. Original file backups stay in the launcher profile for future uninstalls. Windows manages packaged apps.

**Move game**, **Move archive** and **Archive** show compatible libraries by nickname. Choose **Add new** in the dropdown to pick a folder, give it an optional nickname and register it. The new library stays registered even if you cancel the move. Moving an archive leaves its original restore location unchanged. The picker shows available space in GiB. When free space is below the uncompressed game size, **Archive anyway** lets you try compression. Moves that need a copy require enough room for it. If Windows cannot preserve the owner, enable **Use my Windows account as owner for copied files** in **Move game**. This applies only to that move. A same-drive rename keeps the existing owner. Copies and archives omit the Windows pin preference for keeping files available locally.

Loosey Launcher supports LZMA2 and Zstandard with three effort levels. Higher effort can produce smaller archives and uses more processing time and memory. Set a preset or custom compression memory budget in Storage or in the Archive dialog, or use system memory with a 4 GiB reserve.

With **Use system memory**, a running archive can add compression workers as more memory becomes available.

Framed archive verification and restore use short-lived decoder processes so their memory is released when the operation finishes.

On Windows, enable **Use my Windows account as owner on restore** in **Settings → Storage → Game archives** to preselect it for new archives. The same preference sets the initial choice for game copies between drives. You can override it for each job.

Use **Restore** from the game or the **Archived games** section in Storage to return it to its original folder. The section shows both sizes and offers a **Move archive** button for choosing a new destination.

Archives preserve Windows download markers (Mark of the Web). Restoring a marked game requires a destination that supports Windows named data streams. The launcher reports any other named data streams it cannot preserve before archiving the game.

The sidebar groups archived titles under **Archived**, below **Collections**, and shows their icons in grayscale.
Use **Settings → Library → Game Tiles → Show archive indicator** to control the archive badge on game cards.

Choose **Archive**, **Move game** or **Move archive** on another title while a job runs to add it to **Operations**. Jobs run one at a time. Copies show the current stage, bytes processed in that stage, overall progress and an estimated time remaining. Library scans wait for game moves to finish. Ignored executables and items already awaiting review follow the installation to its new folder. You can cancel waiting jobs, and closing the launcher clears the queue. Drag the handles to preview a new order and release to apply it. Press Escape to cancel or use Up and Down on a focused handle. The list resizes as new operations slide in and completed results slide out. Reduce Motion makes these changes immediate.

Turn on **Pause archives during gameplay** in Storage to suspend archive and restore work while a launcher-tracked game is running. Jobs save their progress to disk and release their codec before waiting. Operations shows when a job is paused.

In **Settings → Storage → Artwork**, **Optimize fetched artwork** reduces the size of downloaded Steam images. Select the settings icon beside the switch to choose PNG, JPEG, WebP or AVIF, quality and a size preset for each artwork type. PNG is lossless. JPEG skips transparent images. Optimization only replaces a file with a smaller copy. To regain detail after raising a size or quality limit, use the trash button to clear optimized downloads. Steam can fetch them again as you browse, and imported artwork stays in your library.

Choose a game folder during first launch. In **Settings > Storage > Libraries**, add game and archive folders. Select a path to change it or choose **Manage** to give it a nickname, make it the default or remove it. Changing or removing a library leaves your files and existing game records in place. Each bar shows the usage of one library on its drive. During a launcher session, Storage reuses the last breakdown and checks for changes in the background. Folders on one drive share free space. Game folders scan automatically. Use **Discoveries** for a manual rescan. **Operations** shows progress and lets you cancel a scan. **Items for review** opens Discoveries.

### Extensive Customisation

Configure the launcher to look exactly how you want with various supported colourways, widget customisation, and font selection!

You can also optionally enable:

- Dynamic accent colours chosen from game artwork.
- Translucency in the launcher interface and/or context menus.
- Interactive artwork follows your pointer. Enable Depth Parallax under Appearance → Motion to generate depth maps locally on your GPU. Optional Background Reconstruction uses nearby patterns to fill gaps behind moving subjects, falling back to nearby colours when no good match exists. The first reconstruction takes extra CPU time. Identical backdrops share saved depth maps and reconstructed backgrounds across restarts. Loosey removes unused cached artwork and maps automatically. Replaced imports stay available while the recovery backup still needs them.

### Game Details audio

Enable **Theme music** in **Settings → Library → Audio** or from the title bar. Game Details can play an imported track or a matched local Steam soundtrack. The title bar controls volume. Audio settings include Quiet, Normal, and Loud presets for normalised playback, millisecond start and fade timings, reverb, and a music-reactive backdrop. A game launch fades the launcher theme out.

### In-game Features

Loosey Launcher doesn't stop at just launching games, you can also configure the launcher to launch games with the highest process priority, indicating to your OS to focus all resources to the game; which can improve 1% and 0.1% lows.

#### Loosey Overlay

Optionally enable the Loosey Overlay to bring Loosey Launcher features directly in-game. Currently, Loosey Overlay offers screenshot capturing via pressing F12 on your keyboard, and later management in the launcher itself. But more features are on the way!

### Modding

Loosey Launcher can manage a curated set of game-agnostic mods to improve graphical fidelity and upgrade graphical technologies such as upscalers.

Currently, the launcher can manage installations of:

- OptiScaler
- REFramework
- ReShade
- RenoDX

Loosey Launcher remembers what files may have been altered, and keeps original copies, so you can always safely uninstall mods if you no longer wish to use them.

Removing a game from the library also removes its managed-installation entry and keeps the game and mod files on disk. At startup, Loosey Launcher offers to remove entries whose executables are missing. Packaged Windows apps, archived games and games awaiting setup stay in the library.

Mods are downloaded once via the launcher's mods settings menu, and deployed as many times as you need. Manage updates directly in the launcher too!

### Collections, Manual and Dynamic

For those with extensive game libraries, Loosey Launcher supports organising your library into as many collections as you wish!

Create manual collections to manually add or remove games, or create dynamic collections to include games based on a configurable set of rules such as genre, tags, developer, scale, or release year!

In **Settings → Library → Collection Tiles**, set the maximum columns and minimum tile width for the Collections overview. The overview uses fewer columns as the window narrows and keeps the cards at a 5:4 ratio. Game tiles have their own layout settings.

## Install on Windows

Run `Loosey-Launcher-Setup-X.Y.Z.exe` from the official releases. Setup installs `Loosey Launcher.exe` for the current Windows account without administrator approval. New installs default to `%LOCALAPPDATA%\Programs\Loosey Launcher`. Setup adds **Loosey Launcher** to that account's Start menu. The x64 .NET 10 Runtime is required. Setup preserves the profile under `%LOCALAPPDATA%\LG Launcher` during installation and uninstall. An upgrade keeps the existing install directory.

To move from an older portable copy, close it, run Setup, and start Loosey Launcher from the Start menu. Setup uses your existing library and settings.

If you used the machine-wide Setup under Program Files, switch once by closing Loosey Launcher, uninstalling the machine-wide copy through **Windows Settings → Apps**, and running the new per-user Setup. The machine-wide uninstaller may ask for administrator approval and removes the shared shortcut for all accounts. Open the new Start menu shortcut to continue with your existing library. If you used **Start with System**, turn it off and back on in **App Behaviour** to register the new executable path.

## Build and verify

See the [Avalonia component guide](avalonia/README.md) to run the gallery and the [build and test guide](docs/source/build-and-tests.md) for the full verification matrix.

From this directory in PowerShell, run `.\build.ps1` with the .NET 10 SDK to publish the single-file Windows x64 executable to `build\Loosey Launcher.exe`. Intermediate files and test output go into `.build-work`.

Run `.\build.ps1 -Smoke` to check library compatibility, update installation and relaunch, and rollback before publishing. Run `.\build.ps1 -Test` for the Windows core fixtures using the .NET 10 SDK.

Follow the [stable Windows release procedure](docs/source/build-and-tests.md#stable-windows-releases) to prepare the notes and tag the verified source. The workflow builds and verifies Windows Setup before publishing.

Build Windows Setup with `.\build-installer.ps1 -Launcher <verified-executable>`. Install Inno Setup 6 or provide its `ISCC.exe` with `-Compiler`. Add `-Smoke` to check the install path, per-user Start menu and Apps & Features entries, launch, update controls, and uninstall with an isolated installation and fixture profile.

## Contributing

Use GitHub issues for bug reports and feature requests, and open ordinary pull requests against `dev`. Run the relevant checks before submitting a change. [Development and release workflow](docs/workflow.md) · [Developer documentation](docs/README.md)

## License

Loosey Launcher is available under the MIT License. Third-party components retain their license notices. See **Settings → About → Third-party licences and attributions** for credits, including [Data by RAWG](https://rawg.io/). Choose **Save licence notices** to export the bundled notices as text. The **LLM usage** section explains that frontier models from OpenAI wrote portions of the codebase. [Project license](LICENSE)
