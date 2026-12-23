# Desktop verification

[Desktop source index](README.md)

The launcher executable includes isolated verification entry points so checks can exercise real Avalonia controls and the Windows update handoff against disposable data. The PowerShell scripts create or copy the fixtures, run the executable, and inspect the results. Keep added checks independent of live Steam or RSS servers and of the user's real profile.

## `avalonia/LGLauncher.Desktop/Launcher.Storage.Verification.cs`

`-ArtworkOnly` also runs the depth shader checks described below and checks backup rotation, shared custom media, stale downloads, reuse of a saved depth map without a model, reconstruction opt-in, archived layer reuse, recovery from truncation, changed map rejection and final map and layer removal. It exercises per-type format, quality and size settings, cache encoding and decoding, and the narrow and scaled layouts. `-AudioOnly` checks live volume colours including hover and press, and the visualiser response to a simulated level.

The Archives fixture also checks available GiB, capacity rejection on moves and the optional low-space confirmation for a new archive.

The focused `-LibrariesOnly` fixture migrates a legacy folder, changes a path, adds game and archive directories, measures both on a shared drive, reopens Storage with cached bars, checks archive resizing, checks automatic discovery, renames a library and removes it without deleting files. It checks the accent Restore icon against Move. The captures cover the narrow Storage layout, archived actions and the management dialog at 150% scale. Core tests exercise independent directory totals, offline folders and saved defaults.

The full desktop fixture enables processing, checks transparent and corrupt logos and a custom import, interrupts publication with a file lock, reconciles measured savings after a restart and deletion, queues new artwork, and shrinks a fetched shelf backdrop to the renderer's dimensions. On Windows it also checks that the active worker retries a published logo after a transient file lock clears.

The fixture checks the delete action's disabled and enabled states, cancels a confirmation, then deletes the optimized Steam images. It verifies imports, unprocessed files, newer Steam downloads, and the saved opt-in survive, and that the optimizer accepts a subsequent download.

[Storage fixture](../../../avalonia/LGLauncher.Desktop/Launcher.Storage.Verification.cs) · [Storage settings](settings.md#avalonialglauncherdesktoplauncherstoragecs)

## `avalonia/LGLauncher.Desktop/Launcher.Verification.cs`

The artwork depth check verifies bounded widescreen sizing, preservation of the host transform on frame attachment, and relative movement through the parallax shader. It captures a striped silhouette fixture at 730, 1230 and 1600 pixels across, at rest and shifted diagonally in both directions. At 320 pixels it also shifts the input depth boundary two artwork pixels left and right to test colour alignment. Reconstruction checks cover offset maps in colour and grayscale, pixel equality at rest and a thin foreground detail missing from the map. Synthetic stripes check texture matching and a flat colour checks fallback. A background gradient verifies that the pixel beside the subject moves independently and that the fill excludes foreground colour. It checks every pixel across both silhouette edges and the normal and archived colours in the depth and depth-archived PNGs. Appearance checks verify the opt-in default, saved preference, and Reduce Motion override. The migration harness keeps these fixtures independent of a live model download and GPU inference.

The fixture waits for the animated selection to settle and checks that only the rounded viewport supplies the picker inset. The menu fixture measures all four insets on both the artwork menu and More. At 730, 1230 and 1600 DIPs it checks immediate opening without motion, an upward reveal near the bottom of the window, and the position of the nested menu. It saves partial and fully revealed views.

The result navigation check refreshes the query after the artwork editor restores the search field. Earlier typing checks cover debounced input. The first-launch skip check clears the fixture's game directories through SetLibraries, verifies both the empty list and the legacy default after reloading, and restores the original directories. The migration harness stages portrait samples outside the cache and installs them when it creates the corresponding Home and collection games. Read-only verification skips startup cleanup.

Implements the main desktop smoke check. The update fixtures save Hotfix in About, capture the picker at 730, 1230, and 1600 DIPs, and cover channel visibility, revision ordering, and promotion to a newer Stable build. It covers saved library data, the Loosey Launcher title and version, startup, shell status, Home, collections, search and history, artwork framing and glass, menus, and major navigation paths. It runs the more focused verification partials and provides helpers for assertions, asynchronous waits, and screenshots.

The Collections fixture checks full-width card rows, the 5:4 card aspect ratio, and single-line, multiline, and wrapped tooltips at narrow, typical, and wide window widths.

The sidebar fixture checks independent Archive sorting, section order, animated collapse, and shared row height. It positions and sizes the window within the monitor work area, scrolls the shared sidebar to the bottom after the Archived section finishes expanding, and measures the virtualized rows after they appear.

The startup fixture requires the classic desktop lifetime before checking the main window, the splash window dismissal, and the status line.

The notification fixture records each of the four event types and checks deduplication, the unread count, row overflow at 730, 1230, and 1600 DIPs, update notification navigation, and marking all events read. Interactive Windows runs can also opt in to the [Shell delivery and callback check](notifications.md#avalonialglauncherdesktoplaunchernotificationscs).

Update fixtures check the Stable, Next, and Hotfix endpoints, exact package identity, preference for verified Loosey Launcher package names, legacy fallback, and rejection of older, draft, unpublished, or unrelated releases. They also check that a failed Hotfix tag lookup preserves an available Stable update.

The navigation check verifies eviction of the oldest route at the 64-entry limit and Back and Forward after eviction. The genre fixture persists two Steam App IDs together and verifies that manual genres and a rematched game survive the batch. Search covers a query with terms split between the title and genres.

The collection sidebar check opens a collection from its row, checks collection row sizes against the shared sidebar height as each row comes into view, verifies the miniature symbols, and verifies the sort picker's frosted menu. At 730, 1230, and 1600 dips wide it captures the sidebar, popup, and sorted tile during and after movement. It tracks the remaining translation through animation cleanup to catch any jump toward the original slot. The same widths exercise and capture the immediate reorder with motion disabled.

The Library fixture opens Home, collapses and reopens the Library sidebar list, checks the plus signs and collection type chooser, and verifies that reverse sorting updates the list and Home grid together. A longer fixture checks the single sidebar viewport, reaching the last game, last collection, last archived game, and Settings while distant rows remain virtualized. It checks that the first two collection rows have their icons and menus and that the first two Archived rows request their icons before entering the viewport. It verifies pointer and automation clipping and advances one wheel step to reveal the prepared containers. It also verifies the game row buffer over successive scroll steps, checks that linked transfer status can wrap, and tests keyboard and automation scrolling. It captures both ends of the sidebar, the scrolled game list with transfer status, the approach to Collections and Archived, the first wheel step into Collections, and the two collapsed headings at widths of 730, 1230, and 1600 DIPs. The collection grid fixture checks the modded portrait indicator.

The `-HomeRowOnly` fixture moves the start of the Library from 20 DIPs below the viewport to 34 and 140 DIPs inside it and back to 34 at 75%, 100% and 137% interface scale. It checks early row preparation, portrait loading and release of the first row at the end of the grid.

The Home fixture checks empty, single-card, and overflowing Recently played states, month-window filtering, newest-first order, bounded artwork, artwork without a gradient, adjustable logo placement, title fallback, and opening a card context menu after checking that its actions were deferred. It checks that Recently played and Collections hide their scrollbars and retain animated shelf arrows and horizontal wheel input. It captures the overflowing shelves at requested widths of 730, 1230, and 1600 pixels. The portrait grid check scrolls down and back up, verifies both adjacent rows preload their artwork, and checks that distant rows stay virtualized. At the column threshold it checks that the portrait cache respects interface scale and the physical width limit. Toggling Ready to play checks card positions over successive frames through the end of the movement in both directions, and checks immediate updates with motion disabled. A separate 19-game library scrolls several archived titles and one downloading title out of view and back in. It checks that new cards reuse their prepared artwork and that the download keeps its progress.

The Home menu regression focuses Sort library, scrolls into the portrait grid, right-clicks a card, and clicks the popup's light-dismiss overlay. It checks that focus returns without moving the viewport and that a keyboard-invoked card menu retains ordinary focus scrolling.

The App Behaviour fixture checks the rendering restart prompt in both directions, deferred restart, restart blocked during gameplay, the saved preference after reopening, and the software compositor. It checks that the Set process priority switch starts off and saves immediately in both directions, and captures Performance at three widths. It also verifies that the reset row dims while both prompts are pending and exercises the same prompt sequence used at startup.

The Setup fixture opens an isolated profile with a saved automatic-update opt-in. At 730, 1230, and 1600 pixels wide it checks the enabled switch and **Install update** action for per-user installs, or the release-page action for machine-wide installs. It verifies the release-page fallback when only a portable package is available or the Setup digest is invalid. Captures are saved alongside the installer smoke preview.

The App Behaviour fixture also checks that **Capture screenshots** starts off, saves immediately in both directions, and keeps the keyboard hook off when a game is absent. It checks that **Shutter sound** becomes available when capture is enabled and saves in both directions. It captures the controls at 730, 1230, and 1600 DIPs, plus the enabled and muted states. The notice checks capture the non-activating ready and saved states, including a saved notice with custom palette, accent, font, scale, corners, shadow and translucency. [Interactive capture verification](capture.md#verify-with-a-disposable-library)

The game-return fixture checks the first contribution prompt, an ordinary return, the return at 50, deferral behind a modal, and the saved opt-out. It captures the prompt and preference at three window sizes.

- **Depends on** the actual `Launcher` window and named controls, Avalonia layout/rendering and simulated input, shared UI components, and the isolated profile and artwork fixtures.
- **Used by** `App.axaml.cs` through the `--verify-migration`, `--verify-existing`, and `--verify-setup` arguments. The other launcher verification partials use its helpers.

The sidebar fixture checks heading and sort label sizes, weight and alignment, and intermediate clipping as Library, Collections, and Archived open and close at widths of 730, 1230, and 1600 DIPs. It checks that Archived uses the shared game row height and sorts independently. It captures the white wrench badge on bright and dark portraits. The `-HomeRowOnly` fixture moves the start of the Library from 20 DIPs below the viewport to 34 and 140 DIPs inside it and back to 34 at 75%, 100% and 137% interface scale. It checks early row preparation, portrait loading and release of the first row at the end of the grid.

The Home fixture checks the shared Library sort options and order and captures the picker at those widths. It verifies that sorting keeps the Library heading in view and that changing the sidebar sort preserves the scroll position near the bottom of a one-column Library. It checks the column count and tile width against the measured viewport. Near a column breakpoint at 100% and 125% interface scale, it verifies that the rightmost tile stays inside both its row and the viewport. The game menu fixture verifies that a menu placed above its button clips from the bottom. The search and RSS URL fixtures check the shared hover fill, border, and transitions.

[Main smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Verification.cs) · [Migration harness](../../../tests/Verify-AvaloniaMigration.ps1)

## `avalonia/LGLauncher.Desktop/Launcher.LibraryScan.Verification.cs`

The migration fixture opens Operations without navigating away and verifies that a startup scan did not open the fly-out. It cancels a scan deferred during gameplay, checks that the previous discoveries remain, and starts a new scan through the Discoveries rescan handler. It also changes the saved directory through the picker, verifies initial and live discovery from the new directory, and restores the fixture directory. **Items for review** opens Discoveries directly. The fixture captures the paused scan at 730, 1230 and 1600 DIPs. The Archives-only fixture checks the running and completed scan bar, repeated scan row identity and move progress within a verification pass. It also verifies footer slide reversal, row entry, simultaneous result expiry with a shrinking list, and the immediate empty state under Reduce Motion.

[Library scan fixture](../../../avalonia/LGLauncher.Desktop/Launcher.LibraryScan.Verification.cs) · [Operations](operations.md)

## `avalonia/LGLauncher.Desktop/Launcher.Mods.Verification.cs`

Exercises the wrench in Settings and game details, the package info and refresh buttons, and the Mods list in the migration fixture. It captures settings, game details, active downloads, preview preparation, the game file preview, and inline DXGI spoofing at narrow, typical, and wider sizes. It checks the prefilled request link and Mods-only scope note, continuity and cancellation during preview preparation, the shared DXGI picker, and an in-place edit on a managed installation. It also verifies the management action order, read-only installation verification, affected-file indicators, and the shared hotkey warning on the Mods list. Run the migration harness with `-ModsOnly` for this slice. The mod harness exercises the catalog, streamed package downloads, update checks, and transactions. [Mod harness](../../../tests/Verify-AvaloniaMods.ps1)

The Settings fixture checks the combined inline update result, the separate package and managed-installation panels, and shared sidebar row heights. The game fixture checks that the management dialog opens while an inspection is pending, that each installed mod can be inspected separately, and that removing a dependency requires confirmation.

The Mods-only fixture checks that removing a library game drops its matching managed record, preserves another title in the same folder, and rolls both entries back if saving fails. It checks missing-executable review cancellation, archive and setup protection, and an executable restored before confirmation. It captures both removal dialogs at 730, 1230 and 1600 DIPs and checks that a long list scrolls independently of the footer at 730 DIPs.

A simulated newer ReShade tag verifies the official upstream link in Settings at all three widths. The mod fixtures update a RenoDX installation from a second local x64 file and a verified per-game download, checking the deployed filename and uninstall backup. A legacy cache fixture checks that its RenoDX entry stays on disk and exposes no Settings cache action.

The Mods fixture verifies the warning count, intermediate clipping during reveal and collapse, and immediate changes with Reduced Motion enabled. It checks the chevron hover scope, insets, and radius, and captures collapsed, hovered, and expanded states at three widths. It also checks that the symbolic package download and cache-delete buttons fit with the other actions. It checks the deletion confirmation and that removing the cached package preserves the game installation.

The ReShade cache fixture seeds three downloads, including two variants of the same version. It checks and captures the single trash action and its version chooser with per-package game counts at 730, 1230, and 1600 pixels wide. It also checks confirmation, cancellation, and that deleting one download keeps the other versions and variants. The managed Settings fixture opens the shared list, checks the installed tick and ordering, then opens the selected mod's manager while verification is pending.

The Mods fixture checks standalone REFramework setup, OptiScaler and RenoDX prerequisite warnings, and RenoDX’s full add-on ReShade requirement. It compares the available-mod names and order in Settings and the game list and checks that legacy Special K still opens its manager. It verifies that RenoDX’s Settings action opens the game-specific Info dialog and that the row has no global download action. It checks the per-mod Lucide symbols and captures both lists, the Info dialog, the warning panel, and the animated OptiScaler DLL and RenoDX add-on pickers at 730, 1230, and 1600 pixels wide. It verifies that the selected DLL reaches the install preview and that the add-on picker applies a selected variant.

The ReShade dialog fixture checks the Settings entry, rendering executable, shared graphics API picker, Vulkan guidance, preview action, and return to the game Mods list. It also checks the full add-on upgrade action and confirmation. With `-Archives`, the package fixture verifies both official ReShade editions and checks registration, reuse, upgrade, removal, and coexistence using an isolated registry substitute.

The ReShade coexistence preview fixture checks and captures the blue **Modified** row for an edited `OptiScaler.ini` beside the green **Add** row for the ReShade DLL at 730, 1230, and 1600 pixels wide.

[Mods UI smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Mods.Verification.cs) · [Fixture options](../build-and-tests.md#testsverify-avaloniamodsps1)

## `avalonia/LGLauncher.Desktop/Launcher.Settings.Verification.cs`

The focused `-AppearanceOnly` fixture and full migration both verify that reconstruction requires Depth Parallax, defaults off and preserves its opt-in while disabled. They capture enabled and disabled Motion settings. Checks that preferences apply and persist, that older scale values map to the dropdown, and that feature overrides and disabled fades respect Reduce Motion. It also checks artwork controls, Library preferences, and the About page. Injected GitHub responses exercise release-by-tag selection, the unavailable and loading states, native formatting, and selection between separate installed and available notes. The fixture verifies that the header link follows the selected release and that the accent underline animates only when motion is enabled. It captures About at narrow, typical, and wider sizes.

`-AudioOnly` verifies the visualiser with a synthetic luminance ramp and transparent pixel, then captures idle and active artwork. The About fixture checks the permanent RAWG credit without a key, the OpenAI disclosure and the bundled notice text. It captures the credits and disclosure at widths of 730 and 1600. It switches from Stable to Next preview and back. It checks that both choices save and captures the shared picker and its open menu at 730, 1230, and 1600 pixels wide.

The Library settings fixture checks the shared theme music switch, title-bar volume, loudness presets, typed playback timings, and adjustable audio effects. It checks the tile indicators and playtime caption, exercises Numeric and Friendly Last Launched dates, and verifies that the Recently played window offers six periods from 7 days to 1 year and saves to the profile. It compares the playtime switch tracks with the trash button and captures the Library and Audio settings and open Date format and Recently played menus at requested widths of 730, 1230, and 1600 pixels.

The game tile layout fixture captures both layout settings at those widths, checks setting and restoring both values, and exercises the width boundary for each column. It checks that collection members and Home use the selected settings.

The collection tile layout fixture captures **Collection Tiles**, its open columns menu, and the configured Collections overview at the same requested widths. It checks that both layouts save independently, verifies the configured column limit and width threshold while preserving the 5:4 card ratio, and restores the defaults.

The focused `-AppearanceOnly` run checks font previews, family and variant menus, saved colourways, contrast, both Fluent themes over the solid compositor fallback, recent windows, concentric menu insets and row radius limits, list motion and Reduce Motion.

The Appearance fixture checks the Tokyo Night, blue accent, 4 px radius, and full shadow defaults. It switches among colourway families, checks palette changes independently of the accent, and captures the alternatives. It checks saved custom and per-component radii and captures Widget Customisation at three widths. The Library fixture also checks that disabling playtime persists and hides the details statistic and playtime sort.

The artwork accent fixture checks the default-on switch, saved opt-out, distinct dominant colours, light and dark foreground contrast, and the blue fallback on Home and for games with no usable artwork colour. It checks that switching games holds the previous accent while artwork loads and that leaving game details restores the default immediately. It captures Appearance and Game Details at three widths and verifies the selected Library row keeps its red tint and text contrast with either translucent or solid chrome.

The fixture samples intermediate palette frames at three widths and checks that the Play button uses a readable foreground on each frame.

The default accent fixture captures the colour picker at three widths and exercises invalid hex, cancellation, saving a custom colour, and restoring the blue accent. It checks the splash, switch, and text selection colours, then verifies that Home and artwork fallbacks use the saved custom colour, that artwork can override it, and that disabling artwork accents restores it on Game Details.

The Appearance fixture opens all three pickers and checks the shared frosted backdrop and inset, selected option, font search and saved values, and reveal and dismissal. It verifies menu glass can be turned off separately and that global translucency disables the menu switch and restores the saved choice when turned back on. A wider font menu exercises right alignment at the window edge. Picker placement and Web resize checks fit the fixture to the display work area. The custom scale dialog check covers the preset boundaries, invalid typed values, saving an intermediate percentage, and cancellation. `-AudioOnly` verifies the visualiser with a synthetic luminance ramp and transparent pixel, then captures idle and active artwork. The About fixture checks regular body weight and semibold headings with and without release tabs.

The accent picker fixture checks equal treatment of the default blue swatch and a square preview matched to the hex field at each window width.

- **Depends on** the desktop settings builders, isolation and screenshot helpers, real profile persistence, artwork state, and shared theme resources.
- **Used by** `Launcher.Verification.cs` during the migration smoke pass.

[Settings smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Settings.Verification.cs) · [Preferences](settings.md)

## `avalonia/LGLauncher.Desktop/Launcher.Verification.Modals.cs`

The Windows apps fixture enumerates the shell without starting an app, then uses sample entries to check the narrow Add dialog, saved AppUserModelID, unavailable file actions and Edit cancellation.

Exercises Edit game against an injected Steam genre lookup. It checks that the modal blocks the shell, fields are centred, invalid ID input leaves the genre value alone, and a successful lookup updates form fields before confirmation. It verifies nested focus and cancellation behaviour, including opening the internal executable picker from Browse, preserving the parent draft on cancel, and inserting the confirmed path. The automatic-update prompt fixture verifies both choices, safe dismissal, and persistence, and captures the dialog at narrow, typical, and wider sizes.

The game picker fixture checks that all three script types appear alongside executables and selects a batch script into the draft.

Playtime coverage checks that untouched fields retain the exact saved seconds. It also checks invalid minute input, rollback while the profile file is locked, and a successful retry with the original launch timestamp. The Windows return-from-play fixture tracks a process after changing its total in the editor and verifies that the session adds to the saved duration.

The fixture opens Manage metadata from Edit game and captures its five file controls at 730, 1230, and 1600 pixels wide. At each width it checks the game title’s alignment with the modal heading and the vertical centring of the recommendations beside their field labels. At 730 pixels it captures the lower fields after vertical scrolling. It checks that pending Edit game fields survive dismissal.

The theme audio URL fixture captures the nested prompt at the same widths, rejects a file URI, and stages an HTTPS address before switching back to a local fixture track. It does not download media in desktop smoke. The bundled Opus tone exercises the managed playback reader through its first pass and its rewind, and the core fixture checks that stored Opus names resolve inside the profile.

The game save fixture locks the profile’s temporary save file to exercise a failed Add game and Edit game. It checks the draft, the stored and in-memory library, discovery and Steam retry state, and the successful Edit game retry after release of the lock. It captures the error at all three widths.

The game editor fixture saves and resets a per-game colour override and checks that the nested picker leaves the saved game alone until the editor commits. The artwork menu fixture opens More and compares its actions with the three-dot menu. The Social fixture checks that the tinted backdrop spans the artwork and friend panels and respects the artwork accent preference and the manual override.

The notification history fixture opens the footer bell over the current page and checks the empty state, unread count, live row entry with keyboard focus retained, update-row navigation, and the mark-all-as-read action. It checks that rows fit and captures the launcher and the flyout at 730, 1230, and up to 1600 DIPs within the work area. The narrow capture also shows the last row after scrolling. The optional Windows shell check exercises both single-event and summary callbacks.

- **Depends on** `ShowGameEditor`, `Confirm`, the shared modal host, test event dispatch, and the fixture game and preview helpers.
- **Used by** the main migration verifier to protect the modal and game editor flow.

The executable picker checks that its address field, **New Directory** button, and confirmation fit and are available at the three supported fixture widths. It creates a directory from the path bar and then selects the executable to confirm that the picker stays open and usable.

[Modal smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Verification.Modals.cs) · [Dialogs](settings.md)

## `avalonia/LGLauncher.Desktop/Launcher.Verification.CollectionRules.cs`

Drives the collection editor from old and new data. It verifies migration of a legacy genre filter, the narrow editor layout, validation, editing and removal of rule rows, and saved rule fields and match mode. It removes the temporary collection after exercising it.

`-CollectionRulesOnly` exercises Scale suggestions and persistence, the single-year operators, rejection of reversed ranges, inclusive range persistence and both responsive layouts.

The rule suggestion check covers case-insensitive deduplication, fuzzy matching with typos, keyboard selection and dismissal, and animated resizing. It captures the search results at three window widths.

The editor fixture opens its three shared pickers, verifies that their menus align to the left edge of the buttons, and checks that the full Steam tag label fits at narrow and regular sizes.

- **Depends on** `EditCollection`, the modal host and its named controls, profile persistence and rule data, and shared verifier helpers.
- **Used by** the main migration verifier to guard collection edit and persistence behaviour.

[Collection rule smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Verification.CollectionRules.cs) · [Collections](library.md)

## `avalonia/LGLauncher.Desktop/Launcher.Verification.CollectionIcons.cs`

Parses the pinned Lucide geometries and checks rule-derived and fallback icons. It opens the picker from a realized sidebar row, verifies virtualized rendering and search results, and checks that saving and resetting the override update the isolated profile. It verifies vertical-only overflow and captures the picker at widths 730, 1230, and 1600 and on a compact viewport at 200% interface scale.

- **Depends on** the collection icon resolver, sidebar row and context menu, shared Lucide data and modal controls, and migration fixture.
- **Used by** `Launcher.Verification.cs` alongside the collection card and sidebar checks.

[Collection icon smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Verification.CollectionIcons.cs) · [Collections](library.md)

## `avalonia/LGLauncher.Desktop/Launcher.Verification.GameMetadata.cs`

Uses a generated logo and a test game to verify cache reuse, title fallback, metadata refresh controls, complete genres, and tag layout and visibility. It checks the Steam App ID button's placement, accessible name, and SteamDB destination, then captures matched and unmatched game details at narrow, typical, and wider sizes.

Generated artwork checks verify height-limited thumbnails, the resolution of a 2:3 portrait, and rejection of a source over the dimension limit. The Steam cache validator accepts the generated image and rejects truncated and oversized inputs. An isolated shared-header fixture cancels the Game Details wait while a card is waiting and verifies that the card receives the image.

The import fixture uses generated images and WAV, MP3, Ogg Vorbis, and Opus files. It checks the recommended image sizes, filename persistence after reopening, that compressed imports preserve the track length, and that a failed import removes staged files from read-only sources. The unmatched game’s custom portrait refreshes both manual and dynamic collection mosaics on Home. Its ICO updates an already-bound Library row and clearing it restores the automatic icon. Clearing the portrait restores the mosaics' normal fallbacks. A local Steam album fixture checks duplicate library paths and exact and ambiguous track matches.

The theme playback fixture uses a silent WAV to check the selection delay, intermediate fade volumes in both directions, and cancellation when the user skips a game or playback stops before the delay elapses.

The `-RawgOnly` fixture uses an injected HTTP handler and disposable Windows-protected key. It verifies rejected credentials, locking, fallback, changing the preferred provider, caching, manual matching, saved data and removal at narrow width and high scaling. It simulates a restored key, rate limiting, manual retry, temporary unavailability and a missing record. It checks that the status bar stays free of attribution and the matched game links to RAWG. No real key is required.

The SteamGridDB fixture opens the picker from Manage metadata using generated artwork and an injected transport. It checks highest-score selection, three- and four-column reflow, pagination, and the managed import of a portrait and game icon when metadata is saved. It also checks automatic exact title selection and keyboard selection from fuzzy title suggestions. It captures the portrait and icon grids at 730, 1230, and 1600 window units wide and the open suggestions dropdown at 1230.

- **Depends on** `Launcher.GameLogos.cs`, genre and tag helpers, the game detail controls and menu builder, profile fixtures, SkiaSharp image creation, and verifier helpers.
- **Used by** the main migration verifier to protect metadata rendering and the refresh affordance.

[Game metadata smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Verification.GameMetadata.cs) · [Steam and artwork](steam.md)

## `avalonia/LGLauncher.Desktop/Launcher.Rss.Verification.cs`

Tests RSS settings, file and OPML import, enablement, automatic refresh-interval saves, persisted browser and transfer routing, offline reuse, the Home shelf, article history, rendering, and image viewport loading. Local data and injected HTTP responses exercise Atom and RSS parsing, conditional requests, restricted web links, and bounded markup.

The RSS identity fixture migrates a previous cache and cursor to publisher IDs. It covers a changed permalink, a new entry at a previously observed URL, an edited body, distinct notifications for articles sharing a URL, and navigation from older history. Opening an article from the RSS list or Home clears its matching unread notification and preserves notices for the same headline in another feed or for another entry at the same URL. The history fixture verifies that Mouse Forward also marks the restored article as read. The body limit fixture places an emoji across the text cutoff and verifies matching on the retained text. Core fixtures verify matching with old malformed text and retention of history after an oversized RSS baseline.

The transfer fixture covers HTML and Atom XHTML anchors, primary links, deduplicated enclosures, offline cache compatibility, and cancellation of the existing destination picker. It validates safe redirects, the descriptor size limit, and the temporary .torrent file provided to an injected association handler. No torrent app is launched.

The image fixture opens game details from a scrolled article, checks that the decoded image detaches, then returns to the article through history and captures it at narrow, typical, and wider widths.

The Home shelf fixture checks its two empty messages, the settings link, the shared refresh request, and header alignment at narrow, typical, and wider window widths.

The RSS interval field verifies matching horizontal and vertical step-button insets on either side, including on a taller field, and captures the hover appearance.

- **Depends on** the RSS UI and navigation, `RssReader`, `RssMarkup`, `RssArticleImage`, fixture storage, shared menu theme and verifier helpers, and the bundled artwork used by the image fixture.
- **Used by** `Launcher.Verification.cs` in the desktop migration smoke check.

[RSS smoke source](../../../avalonia/LGLauncher.Desktop/Launcher.Rss.Verification.cs) · [RSS and Atom](rss.md)

## `avalonia/LGLauncher.Desktop/UpdateInstallVerification.cs`

Adapts the real updater for the smoke harness. It reads a fixture from the isolated executable directory through an injected HTTP handler, verifies rejection of the wrong checksum, starts the update worker, and records the new launch. Portable cases exercise rollback after early exit, another-instance activation, and readiness timeout. A separate case verifies restart when the outcome message cannot be written. The custom-directory Setup harness supplies a unique app ID at build time and accepts the previous and current installed executable names. It records the restarted executable's filename.

- **Depends on** `Program.cs` verification and restart arguments, `UpdateInstaller` and `UpdateFeed`, .NET hashing and process APIs, and the PowerShell harness's reserved test executable and report filenames.
- **Used by** the `--verify-update-install` and test restart branches and by both updater harnesses.

[Update smoke source](../../../avalonia/LGLauncher.Desktop/UpdateInstallVerification.cs) · [Portable harness](../../../tests/Verify-AvaloniaUpdate.ps1) · [Setup harness](../../../tests/Verify-AvaloniaSetupUpdate.ps1) · [Official updates](updates.md)
