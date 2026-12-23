# Preferences and dialogs

[Desktop source index](README.md)

The Mods page uses the standard settings navigation row with a wrench and the shared section, action, tooltip, and dialog styles. The Available mods info buttons describe packages. RenoDX’s info button opens a dialog explaining where to find its game-specific add-ons. [Mods source article](mods.md)

## `avalonia/LGLauncher.Desktop/Launcher.Behaviour.cs`

Builds App Behaviour settings and the common settings navigation rows. Rows accept a theme icon resource or a prebuilt `SymbolIcon`, which lets the Mods list use the bundled Lucide catalog. It coordinates sign-in registration, tray and window restoration, and view animations. It also supplies icon and icon-button helpers used throughout the desktop shell.

Per-user Setup and portable installations support the **Automatic updates** opt-in. Earlier machine-wide installs show the switch disabled and retain the saved preference for the one-time move to per-user Setup.

Performance contains the Windows hardware rendering and process priority preferences. A saved hardware rendering change opens a restart prompt with Later and Restart now. Restart now requires games and busy operations to finish before handing off to a replacement process. **Set process priority** is off by default and takes effect on subsequent launches. It asks Windows for High CPU priority on the tracked game process.

**Loosey Overlay** contains **Capture screenshots** and **Shutter sound** on Windows 10 version 1903 and later. Capture starts off. Once capture is enabled, the shutter plays after each successful save by default. Both switches apply immediately after the profile saves. [Loosey Overlay](capture.md)

Miscellaneous contains Reset first-usage prompts, which clears the usage acknowledgement and automatic-update opt-in in the same save. The running launcher updates the Automatic updates switch and cancels any automatic update download before handoff. The reset row uses the shared disabled preference style while both prompts are pending.

Miscellaneous also contains **Always open Magnet links**, off by default. The Magnet confirmation’s **Always open** toggle enables the same preference after adding the transfer. Turning the setting off restores the confirmation for Magnet links opened in the browser. [Web workspace](web.md)

Miscellaneous also contains **Contribution reminders**, enabled by default. Turning it off suppresses the first and recurring prompts. The saved return count continues to advance, and reminders skipped while disabled are not queued.

The main window reuses `RestoreWindow` to restore and activate the launcher when the final tracked game exits.

- **Depends on** profile preferences and save state, `WindowsDesktop` startup registration, Avalonia tray/notification support, shared `ViewMotion` and `SymbolIcon`, and update state for automatic update cancellation.
- **Used by** the main window close and game launch paths, `App.axaml.cs` for instance activation, the navigation and artwork partials for animation, and other settings and feature pages for the common controls.

[App Behaviour source](../../../avalonia/LGLauncher.Desktop/Launcher.Behaviour.cs) · [Shell and startup](app.md) · [Updates](updates.md)

## `avalonia/LGLauncher.Desktop/Launcher.Settings.cs`

Appearance → Motion offers **Depth Parallax** as a Windows x64 opt-in under Interactive Artwork Shift. Enabling it prepares the 50 MB depth model. **Background Reconstruction** defaults off and requires Depth Parallax. It retains the saved choice while overridden and caches the first reconstruction for reuse across restarts. It requires hardware rendering and follows Reduce Motion and Interactive Artwork Shift. Storage's **Optimize fetched artwork** can save disk space independently of the model's bounded input. [Depth artwork pipeline](steam.md#avalonialglauncherdesktopartworkdepthcs)

Renders Appearance, Library, and About. About places release notes for the installed version below the release-channel picker and update controls. Third-party licences and attributions follows the notes, with a permanent RAWG link, grouped credits and a text export of embedded licence and notice resources from Desktop and Components. Save licence notices uses the system file picker. LLM usage discloses code written by frontier OpenAI models above the separate authorised-use notice. The settings code applies font size, interface scale, translucency, and motion to the live shell. Reusable preference rows disable overridden choices, expose the reason, and keep the underlying preference available for restoration. For example, Reduce Motion overrides Interactive Artwork Shift.

`CompactToggle` builds caption-free switches for settings, mod dialogs, and RSS subscription rows. The switch track occupies the full width of the control so it aligns with neighbouring buttons at the end of a row.

`SettingsActionRow` and `AddSettingsActionRow` align actions to the right and insert a rule between consecutive rows. `SettingsGameDetails` gives Managed installations and Archived games the same game icon frame, fallback symbol, and title layout.

Library → Audio contains the Windows theme music switch, normalisation, loudness presets, fade timings and effects. The title bar also offers a global theme music switch and volume slider. [Audio settings](#avalonialglauncherdesktoplauncheraudiosettingscs)

Library → General enables playtime tracking on new and existing profiles by default. Turning it off hides duration statistics and playtime sorts while keeping launch dates. Sidebar sections using a playtime sort return to A–Z. The compact trash button sits at the right edge and shares the symbolic delete styling used in Mods. It opens the shared destructive confirmation and saves the cleared durations as one profile change.

Library → Game Tiles controls the mod indicator, archive indicator, and playtime caption independently. All default to visible. The archive indicator applies to portrait tiles and Recently played landscape cards. Archived games keep their placement in the sidebar when the indicator is hidden. Disabling playtime tracking hides the caption and temporarily disables its visibility switch. Columns sets a maximum of one through ten. Minimum width selects a tile-width threshold from 32 to 256 px. Fresh and existing profiles default to six columns and 120 px. The layout subtracts a column at each successive threshold and restores columns as the view widens. At extremely narrow widths one tile can use the available space.

Library → Game Tiles also controls blur on unfinished download artwork. It defaults to on at 50% of the original effect, with 25%, 50%, 75%, and 100% choices. Turning it off disables the strength picker and keeps its value for the next time the effect is enabled. Downloading tiles continue to reveal colour and show progress.

Library → Collection Tiles uses the same columns and minimum-width pickers for the Collections overview. It has separate saved values and defaults to a ten-column limit and 162 px minimum width on fresh and existing profiles. Collection width presets start at 120 px so a caption and dynamic badge can fit. The overview reduces columns when needed, keeps each card at 5:4, and can use the available space for a single column.

Library → Game Details → Date format uses a compact, right-aligned picker. It defaults to Numeric and applies to Last Launched. Friendly uses the local date and an abbreviated month with the day, adding the year for earlier calendar years.

Library → Home → Recently played window offers 7 days, 2 weeks, 1 month, 3 months, 6 months and 1 year. An unset preference means two weeks. Older month settings use the nearest supported month option. The same section controls the recent RSS shelf. Use Game Logos under Game Details applies to both the detail hero and the Recently played cards.

Appearance uses `BuildChoicePicker` for the font family, font size, and scale. Its button displays the current value, and its scrollable menu uses the same frosted surface, spacing, and motion as context menus. The shared `LauncherMenus.CreateChoice` menu aligns left or right to fit the launcher and opens upward when the space below is insufficient and more room is available above. Each installed font previews its own name through a header template while the original text remains searchable. System default and known symbol faces use the system font. The preference applies after the menu closes so changes to typography and scale leave the closing animation aligned with its trigger. Collections use the same picker for member sorting and rule matching, attributes, and operators. Mods use it for OptiScaler’s DLL name and DXGI spoofing, the ReShade graphics API, and RenoDX add-on variants.

Theme includes a Default accent colour picker for the launcher palette. Its dialog shows colour-only preset buttons and a square live preview the same height as the six-digit hex field. Apply saves the selection and updates the launcher immediately. Selecting the first swatch restores the built-in blue `#7BA2F1` accent. Lavender preserves the earlier purple as a preset. The Artwork accent colour switch is enabled by default and uses the selected game's artwork colour on Game Details when available.

Colourway defaults to Tokyo Night. The family picker covers Classic, Adwaita, Catppuccin, Dracula, Everforest, Fluent / Mica, Gruvbox, Kanagawa, Nord, One, Rosé Pine, Solarized and Tokyo Night. Variant appears for families with multiple palettes. The stored name retains compatibility with earlier choices. Both menus use square previews with canvas on the left and selection over text on the right, clipped to the configured radius. Colours are adapted for launcher contrast. [Gruvbox](https://github.com/morhetz/gruvbox) · [Nord](https://www.nordtheme.com/docs/colors-and-palettes) · [Solarized](https://ethanschoonover.com/solarized/) · [Rosé Pine](https://rosepinetheme.com/palette/) · [Dracula](https://draculatheme.com/contribute) · [Kanagawa](https://github.com/rebelot/kanagawa.nvim)

Classic retains its directional background lighting. Fluent uses semibold page titles, regular button captions, raised input fills, neutral selections, light or dark blue accents and 8 px default panel corners. Navigation exposes the native [Windows 11 Mica backdrop](https://learn.microsoft.com/en-us/windows/apps/design/style/mica) when supported. A subtle white layer separates content from navigation. The compositor falls back to the palette canvas. See [Windows layering](https://learn.microsoft.com/en-us/windows/apps/design/signature-experiences/layering). Turning off translucency forces opaque surfaces. Light palettes switch the native control theme and adjust focus, status and hover colours. Accent resources are derived from the active colourway and the current accent. Widget Customisation defaults to 4 px for shared control, panel, and artwork corners and 100% for shadows. The Theme radii choice restores each component type's radius. Explicit saved appearance choices take precedence over defaults. [Adwaita CSS variables](https://github.com/GNOME/libadwaita/blob/main/doc/css-variables.md) · [Catppuccin Mocha palette](https://catppuccin.com/palette/) · [Everforest palette](https://github.com/sainnhe/everforest/blob/master/palette.md) · [Tokyo Night palette](https://github.com/folke/tokyonight.nvim/blob/main/lua/tokyonight/colors/night.lua)

Global translucency and context menu translucency start on. Turning off only the context menu setting keeps other frosted launcher surfaces active. Turning off global translucency disables and unchecks the menu switch while retaining its saved value for restoration. `BindPreferenceAvailability` gives disabled rows the same muted treatment and exposes the reason on hover and through accessibility metadata. Interactive Artwork Shift and Reset first-usage prompts also use it.

The scale picker offers presets and a Custom dialog that accepts any whole percentage from 75 through 200. Existing in-range values retain their saved percentage. An unset scale defaults to 100%.

- **Depends on** the profile preference model, section and control templates, the font picker and dynamic font resources, `WindowsDesktop` animation settings, and the artwork and update helpers.
- **Used by** the main render dispatcher, the constructor and activation hooks, `Launcher.Behaviour.cs` to notify preference listeners, and `Launcher.Settings.Verification.cs`.

[Desktop settings source](../../../avalonia/LGLauncher.Desktop/Launcher.Settings.cs) · [Steam and artwork](steam.md)

## `avalonia/LGLauncher.Desktop/Launcher.AudioSettings.cs`

Builds the Windows title-bar theme music switch and volume slider and the Audio section in Library settings. Theme music starts off and volume defaults to 30%. Volume changes preview during a thumb drag and save on release. The switch has a single saved value shared with Library settings. Volume normalisation is optional. Its Loudness picker offers Quiet, Normal, and Loud, with Normal selected by default. These presets select playback normalisation targets. The title-bar slider controls output level directly.

The editable start delay, fade-in, and fade-out fields use whole milliseconds from 0 to 60000. Their defaults are 1000, 350, and 350 respectively. Separate optional sliders control the amount of reverberation and the backdrop visualiser. The visualiser brightens only artwork highlights using the smoothed audio level and respects Reduce Motion. The maximum blend towards white is 0.70 at full strength. The title bar volume slider follows the artwork accent across idle, hover and pressed states, with a translucent rail. Both effects start off.

- **Depends on** `LauncherPreferences`, the existing settings row, menu, and numeric input helpers, the launcher title-bar chrome, and `ThemeMusicPlayer`.
- **Used by** the title bar, Library settings, the game details artwork layer, and theme playback.

[Audio settings source](../../../avalonia/LGLauncher.Desktop/Launcher.AudioSettings.cs) · [Theme music](steam.md#avalonialglauncherdesktoplauncherthememusiccs)

## `avalonia/LGLauncher.Desktop/Launcher.Storage.cs`

Game archives configures the destination, algorithm, effort, compression memory and Windows ownership defaults for restores and cross-drive game copies. The separate Archived games section shows original and compressed sizes and offers Move and Restore. [Game archives](archives.md)

Builds the Storage destination in Settings. Libraries lists game folders followed by archive folders. Each entry shows its kind, a path button with a full-path tooltip, and Manage. Add or Manage opens the shared modal for a path, optional nickname and a Use as default toggle. Remove requires confirmation and unregisters the folder without changing files or game records. Direct path changes save before automatic discovery restarts. Offline entries retain management actions. Game library bars list Installed games, Game archives, Game assets, Other launcher data, Other, and Free space. Archive library bars list Game archives, Other and Free space for each directory. Bars use theme brushes, accessible names, and byte counts on hover. Positive categories retain a two-pixel minimum. Storage immediately displays the last measurements from the current session for matching paths and game records while a worker checks capacity and free space. Recursive watchers invalidate affected totals when names, sizes or attributes change. Profile changes affect game library bars. Watch failures and unavailable directories force fresh measurement. Leaving Storage cancels the scan. The launcher keeps watchers until removal or shutdown. Artwork savings are calculated separately after displaying the bars. A measurement that reaches the scan limit identifies the remaining data under Other. [How storage is measured](../core.md#srcprofilestoragecs)

The settings icon beside **Optimize fetched artwork** opens a scrollable modal. Each artwork type has a format picker, a 1–100 quality input for lossy formats and a resolution picker with maximum dimensions. PNG shows Lossless. Save changes updates the per-type preferences and restarts an enabled worker. Cancel preserves the current settings. The switch saves the opt-in independently. Publication, optimization and deletion of backdrops or headers schedule a depth cache check. The worker scans existing Steam cache entries, consumes successful downloads, pauses during gameplay, and resumes when the final tracked game exits.

The bordered trash action beside the artwork savings opens the shared destructive confirmation when there are optimized downloads. Deletion pauses the optimizer, removes entries that still match their size-reducing receipts, and invalidates the affected card, backdrop, logo, and icon caches. Views can fetch artwork again as needed. The saved optimization preference continues to apply to newly downloaded images.

The worker retries Windows sharing and access errors up to three times with a half-second delay between attempts because a file lock can cause either error. Disabling optimization, starting a game, or closing the launcher cancels pending retries. The next scan can pick up files whose locks lasted through all attempts.

Game metadata offers the [RAWG key and default genre and tag source](steam.md#avalonialglauncherdesktoplauncherrawgcs). After a temporary failure, Retry RAWG resumes metadata lookups without replacing the key. The SteamGridDB row opens the API key setup for on-demand browsing from Manage metadata. It shows whether a key is saved and supports replacing or removing it. [SteamGridDB artwork](steam.md#avalonialglauncherdesktoplaunchersteamgriddbcs)

[Storage settings source](../../../avalonia/LGLauncher.Desktop/Launcher.Storage.cs) · [Artwork optimization](steam.md#avalonialglauncherdesktopartworkoptimizercs)

## `avalonia/LGLauncher.Desktop/Launcher.Web.Settings.cs`

Builds the Browser, Transfer Manager, and File Viewer pages using the shared preference rows, choice menus, and dialogs. Browser defaults to an empty homepage, no search provider, a visible tab strip, and enabled uBO Lite and pop-up blocking. The homepage and search template are inline fields. The choice menu uses embedded provider favicons. DDG and DDG-NOAI share DuckDuckGo’s favicon. None and Custom keep symbolic icons, and the template enables when Custom is selected. Transfer Manager defaults to IPv4, all addresses, DHT on, and a stop ratio of 1.0. Bind, protocol, and DHT are read when the torrent engine starts. The shared number spinner saves on step, Enter, or focus loss and applies the ratio live. File Viewer shows hidden items and filename extensions by default. Its Quick Access section changes the launcher downloads directory through the folder picker. The profile stores saved settings and retains previous values if saving fails.

[Web settings source](../../../avalonia/LGLauncher.Desktop/Launcher.Web.Settings.cs) · [Web workspace](web.md)

Transfer Manager's **qBittorrent → Test connection** opens a modal for the WebUI address, username, and masked password. An authenticated check displays the application and Web API versions and enables **Save**. Changing the address, username, or password requires another check. Closing clears the password and cancels any active check. A saved connection enables the separate **Use qBittorrent** switch, which starts off. The **Category** is optional and suggests **Loosey Launcher**. Remote connections require an absolute server download root and its matching Windows folder or network share. A qBittorrent instance on Windows loopback can use Windows paths directly when both mapping fields are empty. [qBittorrent connection service](../core.md#srcqbittorrentconnectioncs)

## `avalonia/LGLauncher.Desktop/Assets/SearchProviders/google.png`

The 32 × 32 image from Google's ICO is embedded for the Google choice in Browser settings. [Google favicon](https://www.google.com/favicon.ico)

## `avalonia/LGLauncher.Desktop/Assets/SearchProviders/duckduckgo.png`

The 32 × 32 image is embedded for the DDG and DDG-NOAI choices. Both provider sites serve the same favicon. [DuckDuckGo favicon](https://duckduckgo.com/favicon.ico) · [DuckDuckGo No AI favicon](https://noai.duckduckgo.com/favicon.ico)

## `avalonia/LGLauncher.Desktop/Assets/SearchProviders/startpage.png`

The 32 × 32 image from Startpage's ICO is embedded for the Startpage choice. [Startpage favicon](https://cdn.startpage.com/sp/cdn/favicons/favicon--light.ico)

## `avalonia/LGLauncher.Desktop/Launcher.ReleaseNotes.cs`

Loads installed release notes when their About section attaches. It reuses successful notes for the window session and retries unavailable notes when About is reopened. When an update check reports a newer stable version, the section uses the shared tabs to switch between the installed and available releases. Both tabs use the selectable RSS article text controls. The panel header shows the selected version and its symbolic external-link action opens the corresponding GitHub release.

- **Depends on** `UpdateFeed`, `RssMarkup`, `BuildRssParagraph`, the shared settings section and tab styles, and window background cancellation.
- **Used by** `BuildAbout`, `CheckUpdates`, and the settings smoke test.

[Release notes source](../../../avalonia/LGLauncher.Desktop/Launcher.ReleaseNotes.cs) · [Official updates](updates.md) · [RSS renderer](rss.md)

## `avalonia/LGLauncher.Desktop/Launcher.Dialogs.cs`

On Windows the Add and Edit game source picker offers an installed executable or a Microsoft Store app. Choosing the latter loads the current user's packaged apps on demand in a searchable choice menu. Selection fills an empty title. The editor checks for duplicate app IDs, retains metadata and playtime, and rolls back the target on save failure. The executable picker and folder action are hidden for a packaged target. Linked transfers keep the existing setup flow.

Game Details offers Edit game through the three-dot menu and the artwork menu's More submenu. Both menus use the same game actions and refresh availability when opened. Edit game opens the shared colour picker in a nested dialog. **Reset** returns to the automatic accent. Both choices stay in the editor draft until **Save changes** succeeds.

The launcher publishes its selected font through the application styles so native popups, dialog fields, editable suggestions, menus and footer fly-outs use the same family. A local font choice still takes precedence for content such as RSS code. Choice menus and collection rule suggestions use the same panel and row padding tokens.

Portrait and Recently played cards defer creating the menu items until first open. Each opening updates Steam refresh and archive availability. The shared menu offers Move game or Move archive for local installations or archives. The shared game menu offers Archive for eligible installed titles and Restore for archived titles. The Archive dialog starts with the Storage defaults and accepts independent choices for the current title. File actions that need an installed executable are unavailable while the title is archived. [Game archives](archives.md)

Centralises modal opening and field layout, font selection and popup font resources, first-run usage acknowledgement, confirmation and notice dialogs, folder and game editing, and shared game menu actions. Editing and asynchronous Steam lookups stay inside the modal until the user saves or cancels. Executable and library folder choices use the internal [file and folder picker](web.md#avalonialglauncherdesktoplauncherwebfilespickercs).

When a game save fails, Add game and Edit game keep the draft open and show a retry message in the form. The previous library and ignored paths are restored, and the discovery list and Steam retry state change only after a successful save.

The launch-file picker and validation accept existing `.exe`, `.cmd`, `.ps1`, and `.bat` files. Mod setup uses its own executable-only filter for rendering targets.

While signed in with activity sharing enabled, Add game saves a pending Social milestone alongside the new game. Failed saves restore the outbox with the previous library. [Game activity publisher](social.md#avalonialglauncherdesktoplaunchersocialgameactivitycs)

Edit game shows total playtime as whole hours and minutes. An unchanged duration preserves the exact saved seconds, including any partial minute. An edited duration replaces the total in the same save as the other fields. Failed saves restore the previous total and keep the entered values available for retry. The edit leaves the last launch timestamp and session tracking state intact. Later tracked sessions add to the edited total.

The game editor links to RAWG below the tags for RAWG matches. When RAWG is preferred, explicitly choosing Steam genres or tags in the editor copies the chosen values as manual overrides. The Tags field saves a manual override or uses Steam tags scoped to the App ID shown in the form. The Scale picker saves an optional library classification.

The Steam App ID field accepts a numeric ID or a title query in Add game, Edit game, and tracked-transfer registration. Typing a title starts a debounced search. Press Enter to search immediately or use **Search Steam** to search the game title when no title query is entered. Selecting a result fills the ID. Editing the query or closing the dialog cancels the prior lookup. Steam genres and tags use the selected or manually entered numeric ID.

**Manage metadata** opens from the game context menu and the left side of the **Edit game** footer. Opening it from Edit game preserves the parent form and returns focus there when the child dialog closes. [Game media](steam.md)

Confirmation dialogs can use the shared red button treatment for the submit action. Removing a game, a cached mod download, or missing executable entries uses that treatment and focuses Cancel when the dialog opens. [Library maintenance](app.md#avalonialglauncherdesktoplauncherlibrarymaintenancecs)

`ShowFirstUsagePrompts` runs on startup for new and reset profiles. It presents the usage disclosure first. If the profile has no game library directory, it offers the shared folder picker with a Skip for now action. Builds that support in-app updates also offer automatic updates. An existing directory stays selected through a first-usage reset. Accepting the initial picker adds a game library while retaining configured archive libraries.

`TryShowContributionReminder` uses the same dismissible dialog on the first return from play and on each multiple of 50 returns. It waits until the launcher is visible and any open modal has closed. Its buttons open the project's GitHub repository or the existing Ko-fi page in the user's browser.

- **Depends on** Avalonia font and file-type APIs, the internal picker, shared `ModalHost`, `ModalDialog`, and menu builders, the profile and `SteamCatalog`, and the main window's game, artwork, and collection helpers.
- **Used by** the main window, collection editor, RSS settings, Home, artwork replacement, App Behaviour error reporting, and the modal and migration smoke tests.

[Dialogs source](../../../avalonia/LGLauncher.Desktop/Launcher.Dialogs.cs) · [Library views](library.md) · [Verification](verification.md)

Add game can register an in-session browser or torrent transfer with an empty executable path. The editor also completes setup for a downloaded game by validating an explicitly selected executable. Saving setup clears the pending transfer fields. A failed save restores them. [Transfer-linked games](web.md#avalonialglauncherdesktoplauncherwebtransferscs)
