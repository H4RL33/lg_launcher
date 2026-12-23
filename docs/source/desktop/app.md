# Application shell and startup

The footer's Notifications and Operations icons open a shared fly-out while the current page stays in place. Items for review opens Discoveries. Manage game and archive libraries in Storage. [Footer fly-outs](operations.md)

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/LGLauncher.Desktop.csproj`

The Windows build bundles ONNX Runtime and DirectML for the opt-in artwork depth feature and embeds their licenses and notices directly from the pinned NuGet packages. The model file is fetched on demand into the user profile. [Artwork depth pipeline](steam.md#avalonialglauncherdesktopartworkdepthcs)

Defines the desktop executable, assembly version, linked core sources, and embedded resources. It embeds the OptiScaler catalog, references the 7z reader, the Markdig release-notes parser, and the experimental web and transfer packages, and marks single-file publishes as eligible for the in-app updater. The Setup upgrade smoke harness uses `SetupFixtureAppId` to build disposable bundles for its unique per-user registration.

NAudio.Wasapi `3.3.0` provides Windows media decoding and playback, with its sample processing dependency included in single-file builds. [Theme music player](steam.md#avalonialglauncherdesktopthememusicplayercs)

The project embeds its MIT license as `LGLauncher.LICENSE.txt`, so the portable executable and the executable installed by Windows Setup carry the notice. [Project license](../../../LICENSE)

The project enables unsafe blocks for the Windows Graphics Capture and Windows Imaging Component ABI calls. It links the Community Hub HTTPS client and pins Magick.NET for AVIF publication and previews. [Loosey Overlay](capture.md) · [Community Hub](community.md)

- **Depends on** `avalonia/Directory.Build.props` for target framework and Avalonia version, the shared component project, Avalonia Desktop and Fluent packages, `Library.cs`, `GameSessions.cs`, `SteamCatalog.cs`, `ArtworkFraming.cs`, the app manifest, and the icon and splash artwork.
- **Used by** the root build script, desktop executable and smoke checks, Windows installer packaging, and update code that reads the bundle marker and assembly version.

[Project file](../../../avalonia/LGLauncher.Desktop/LGLauncher.Desktop.csproj)

Desktop uses Avalonia `12.2.0` and SkiaSharp `4.157.1` for image decoding. The managed SkiaSharp package and explicit Linux and Windows native references share `SkiaSharpVersion` so Dependabot can propose the update together. The managed package also resolves its matching macOS native dependency. [Dependency maintenance](../build-and-tests.md#githubdependabotyml)

SharpCompress `0.50.12` handles 7z mod packages and Zstandard game archives. Lzma.Net `5.8.4.3` handles XZ game archives. Both managed codecs are published inside the single-file executable. [Game archive codecs](archive-codec.md#avalonialglauncherdesktopgamearchivecompressioncs)

### Windows x64 Expat assessment

The v0.1.19 Windows x64 build resolved SkiaSharp and its Windows native assets at `3.119.4` with Avalonia `12.1.6`. The extracted single-file `libSkiaSharp.dll` matched the NuGet asset by SHA-256. Its matching debug symbols recorded Expat `2.7.5` tokenizer code, with no executable section contributions from Expat's `xmlparse.c` or Skia's `SkXMLParser.cpp`. [SkiaSharp 3.119.4 component manifest](https://github.com/mono/SkiaSharp/blob/v3.119.4/cgmanifest.json)

The affected Expat parsing path is unreachable in this build. RSS and OPML use .NET's `XmlReader`, with DTD processing prohibited and the resolver disabled. Imported artwork, Steam artwork and RSS article images use Skia's bitmap codecs. The Windows DLL's JPEG gain-map hook returns false without parsing XMP, and the pinned DNG SDK build disables XMP. Ordinary JPEG and DNG fixtures successfully exercised native pixel decoding in the matching DLL. [Steam and artwork](steam.md) · [RSS](rss.md) · [Pinned JPEG codec](https://github.com/mono/skia/blob/7dbfc07dd33181f84e0958afb7ee805c6c769f0b/src/codec/SkJpegCodec.cpp) · [Pinned DNG build](https://github.com/mono/skia/blob/7dbfc07dd33181f84e0958afb7ee805c6c769f0b/third_party/dng_sdk/BUILD.gn)

SkiaSharp `4.157.1` pins Expat `2.8.1`, which fixes CVE-2026-45186. The related CVE-2026-66046 and CVE-2026-76641 were fixed in `2.8.4`. The updated Windows x64 bundle's extracted `libSkiaSharp.dll` matches the NuGet asset by SHA-256. The packaged symbols again show executable contributions from the Expat tokenizer and zero from `xmlparse.c` and `SkXMLParser.cpp`. Recheck the native asset when changing SkiaSharp or adding a Skia-backed XML or image input path. Use the upstream component manifest and Skia source pin alongside the NuGet advisory audit, which covers package identities. [SkiaSharp 4.157.1 component manifest](https://github.com/mono/SkiaSharp/blob/v4.157.1/cgmanifest.json) · [Expat change history](https://github.com/libexpat/libexpat/blob/master/expat/Changes)

## `avalonia/LGLauncher.Desktop/Markdig.LICENSE.txt`

Retains the upstream notice for Markdig. The Desktop project embeds it alongside the markup parser dependency used for [About release notes](settings.md).

[Markdig license](../../../avalonia/LGLauncher.Desktop/Markdig.LICENSE.txt)

## `avalonia/LGLauncher.Desktop/ThemeAudio.LICENSE.txt`

Bundles the upstream license notices for NVorbis, Concentus.Oggfile, Concentus, NAudio.Wasapi, and NAudio.Core in the portable launcher. The Desktop project includes these dependencies for Ogg Vorbis and Opus import and Windows theme music playback.

[Theme audio licenses](../../../avalonia/LGLauncher.Desktop/ThemeAudio.LICENSE.txt)

## `avalonia/LGLauncher.Desktop/Program.cs`

Provides the desktop process entry point. It separates a normal single-instance launch from early update worker, restart, and verification arguments, including the mod fixture runner. The worker and restart modes retain whether the package is Windows Setup or a portable executable so they can find the correct staging directory. Both Setup and portable launches resolve the running account's Local Application Data known folder and keep the existing `%LOCALAPPDATA%\LG Launcher` profile directory. An existing Windows instance receives an activation signal. Smoke modes, including `--verify-windows-apps`, `--verify-profile-links`, `--verify-appearance`, `--verify-rawg`, `--verify-home-row`, `--verify-libraries`, `--verify-audio`, `--verify-artwork`, `--verify-collection-rules`, `--verify-setup` and `--verify-web`, take an explicit fixture directory and preview path.

The entry point loads the profile before platform initialization and passes it to the window. Windows uses Avalonia's default Direct3D 11 renderer through ANGLE with software fallback. If the saved preference disables hardware rendering, startup selects the software renderer and redirection-surface composition. The `--verify-capture` mode uses an isolated profile, while its `--verify-capture-game` child mode opens only the test game window. [Avalonia Windows rendering modes](https://docs.avaloniaui.net/docs/platform-specific-guides/windows#rendering-mode) · [Capture smoke](capture.md#avalonialglauncherdesktoplaunchercaptureverificationcs)

The renderer restart launches a replacement process that waits for the single-instance mutex before opening the profile. A normal second launch still asks the existing instance to come forward immediately. Archive compression and decompression workers dispatch before Avalonia, the mutex, and profile loading. [Archive codecs](archive-codec.md)

- **Depends on** Avalonia's desktop builder and Win32 platform options, `LibraryStore`, the platform profile directory, the Windows named mutex and activation event, `App`, `UpdateInstaller`, and `UpdateInstallVerification`.
- **Used by** the generated executable entry point, `App.axaml.cs` for profile and preview settings, `Launcher.axaml.cs` for update restart acknowledgement, and the PowerShell verification scripts for the isolated launch modes.

[Program source](../../../avalonia/LGLauncher.Desktop/Program.cs) · [Updates](updates.md) · [Verification](verification.md)

## `avalonia/LGLauncher.Desktop/App.axaml`

Application-level font styles read the selected interface font resource for controls and text, including controls hosted in a separate popup. Explicit local fonts continue to take precedence.

Assembles the application's dark Fluent theme and shared Loosey Launcher styles. It also makes the window decoration template available to the compositor-frame bridge.

- **Depends on** the Avalonia Fluent theme, the `WindowDrawnDecorations` template contract, and the shared component stylesheet.
- **Used by** `App.axaml.cs` when loading the application and by the launcher and splash at runtime. `WindowsDesktop.UseCompositorFrame` uses the decoration resource by key.

[Application markup](../../../avalonia/LGLauncher.Desktop/App.axaml)

## `avalonia/LGLauncher.Desktop/App.axaml.cs`

Owns the application lifetime so the splash can hand off to the launcher after startup work. It connects the second-instance activation signal, dispatches desktop verification including focused Windows app and library checks and capture smoke when requested, and gives recoverable profile-load failures an error window.

- **Depends on** `App.axaml`, Avalonia's desktop lifetime and dispatcher, `Program` startup state, `LibraryStore`, `Launcher`, and `StartupWindow`.
- **Used by** `Program.Run` for real and test launches. The migration harness depends on its preview and error-report hooks and exit status.

[Application lifetime source](../../../avalonia/LGLauncher.Desktop/App.axaml.cs) · [Verification](verification.md)

## `avalonia/LGLauncher.Desktop/Launcher.axaml`

The Windows titlebar places the Social account button immediately before the caption buttons. It opens the sign-in form or the signed-in account menu. **Settings → Social** controls whether the button appears. Its interactive area uses the titlebar's user role. [Social Tools](social.md)

Declares the main-window visual tree shared by the feature partials. It owns the sidebar and navigation buttons, title/status chrome, the game detail and artwork hosts, the Web workspace host, page heading with the Mods request action and scope note, page body and scroll viewer, search results panel, and modal host. `SidebarScroll` scrolls the navigation, Library, Collections, Archived, and Settings together. [SidebarRowPanel](library.md#avalonialglauncherdesktopsidebarrowpanelcs) prepares one adjacent row above the viewport and buffers two standard row heights below for Library, Collections, and Archived. The shared viewport clips the buffered rows, and row automation peers use the clip to report when they are offscreen. Game and collection rows and buttons use the standard 32-dip row height, with extra space for linked transfer status. The window styles tie frosted surfaces to the artwork state. Fluent uses lighter page titles, borderless chrome, raised fields and an accent on selected navigation. The search panel uses the shared search frame, result row, and height transition styles.

The launcher activates the RAWG source from the protected profile setting before rendering and keeps the status bar independent of provider configuration. About and views displaying RAWG metadata link to RAWG. On game details, the matched Steam App ID button appears beside Last Launched and Modded in the wrapping stats row. It opens the matched app's SteamDB page in the default browser. `RenderDetails` hides the button and clears its destination for unmatched games. Last Launched uses the Library date-format preference. The tooltip and other date displays keep the standard local date format.

Game Details uses its own vertical viewport. The hero artwork fades into the canvas above the signed-in friend panels. The existing game actions and Windows **My captures** stay available for unmatched titles. [Game Details social activity](social.md#avalonialglauncherdesktoplaunchersocialgamedetailscs)

The collection list wires realized rows to the shared context menu so users can open the icon picker directly from the sidebar.

The Profile heading uses the full-width title style with a compact pencil action immediately beside the label. Community posts show an accent Back action above the page heading. The render dispatcher clears that action when rendering other destinations. [Profile page](social.md#avalonialglauncherdesktoplaunchercommunityprofilecs) · [Community navigation](community.md#avalonialglauncherdesktoplaunchercommunitynavigationcs)

- **Depends on** Avalonia window, chrome, and layout types, the application theme tokens and shared controls, `SidebarRowPanel`, and the generated `Launcher` partial.
- **Used by** `Launcher.axaml.cs` and the other `Launcher.*.cs` files that render or handle events on named controls. Desktop visual tests also resolve these controls by name.

[Main window markup](../../../avalonia/LGLauncher.Desktop/Launcher.axaml) · [Library](library.md) · [Preferences](settings.md)

## `avalonia/LGLauncher.Desktop/Launcher.axaml.cs`

Coordinates the main window. Startup and successful saves pass current game media references to [asset cleanup](steam.md#avalonialglauncherdesktopgameassetcleanupcs). Its constructor wires the shared shell and initializes services from the loaded profile. The window title displays Loosey Launcher and the installed Stable, Next, or Hotfix tag. It owns startup and disposal hooks. When the usage notice is pending, startup runs the first-usage prompts before allowing automatic installation. The render dispatcher selects page content, updates the sidebar lists and their selections, builds game cards and collection member grids, and updates Discoveries and game details. It shares the compact icon button helper between RSS and RAWG. Shutdown disposes Storage watches. It also starts folder watches, scans local executables, matches games to Steam, and records play sessions. During an installed game move it defers watcher scans until the move finishes or rolls back.

Home hosts the complete library in a virtualised grid. Home and collection member grids fit the available width up to the saved tile column limit and use the minimum tile width and gaps. The sidebar exposes Home, Collections, Web, and RSS. It displays each archived game in Archived and every other game in Library. The selected game is highlighted in its current section. The status bar leads to Discoveries. The window stops transfers and releases browser controllers when it closes. Game details display playtime according to the saved setting and show Modded status from managed installations.

When the last tracked game exits, `EndSession` saves the game-return count with playtime and uses the normal tray restore path to show and activate the launcher. It then checks whether a contribution reminder is due.

When the player quits while a tracked game is still running, the launcher saves the elapsed duration to the lifetime total and records its interval for the local 14-day playtime view. If saving fails, it restores both values before offering to discard the unsaved changes.

When the window opens minimised after an update, it acknowledges the restart before awaiting library discovery. It shows the update result once the launcher is ready to display status.

Startup queues the missing-executable review after initialisation and file recovery. A minimised launch presents the review after the window is restored. [Library maintenance](#avalonialglauncherdesktoplauncherlibrarymaintenancecs)

Startup also checks whether to offer to start a local qBittorrent desktop instance. The check waits for a visible, restored window with no other modal open. [Downloads startup offer](web.md#avalonialglauncherdesktoplauncherwebtransferscs)

The Settings index uses the shared navigation rows. Storage uses the Lucide hard-drive icon, and File Viewer uses the folder icon.

The status bar bell opens the profile's notification history. The main window disposes Windows notification delivery when it closes. [Notifications](notifications.md)

`Launch` passes the profile's process priority opt-in to `GameSessions` for the selected executable. Successful launches and exits update Social presence. Successful launches stage a game milestone when the account is sharing activity. An exact asynchronous Steam match wakes publication for a game that was previously unmatched. [Social presence](social.md#avalonialglauncherdesktoplaunchersocialpresencecs) · [Game activity publisher](social.md#avalonialglauncherdesktoplaunchersocialgameactivitycs)

Starting or ending a tracked game updates the optional gameplay pause for archive operations. [Game archives](archives.md)

Each available game library gets a watcher. Startup, folder changes and watcher events scan the available folders together and deduplicate discoveries by path. Offline folders remain configured and activation retries missing watchers. Storage saves directory changes before restarting discovery and restores the previous configuration on failure. Discoveries keeps rescan and restore-ignored actions. Scans wait while a tracked game is running and restart after the last game exits unless canceled. Operations shows one current or most recent library scan. A canceled or superseded scan preserves the last completed discovery list. [Operations](operations.md)

`SortCollection` captures each visible page member's position by game before rebuilding the sorted grid. A wrapper applies the resulting translation so `GameCard` keeps its own hover feedback. New grid members appear in place, and changing pages cancels the motion when the old tile hosts detach.

- **Depends on** the named controls in `Launcher.axaml`, `LibraryStore`, `Discovery`, `LibraryWatcher`, `GameSessions`, `SteamCatalog`, the shared UI components, and the feature partials.
- **Used by** `App` when creating the window, the modal and navigation code for shared rendering and persistence, the artwork and Steam partials for session and cancellation state, and the desktop verification entry point.

[Main window source](../../../avalonia/LGLauncher.Desktop/Launcher.axaml.cs) · [Library](library.md) · [Steam and artwork](steam.md)

## `avalonia/LGLauncher.Desktop/Launcher.Startup.cs`

About uses the shared preference picker for Stable, Next preview, and Hotfix. Startup checks the saved channel and applies the existing automatic-install preference to all three.

Coordinates the initial library scan, update check, and splash progress. The splash progress indicator uses the profile's default accent. Startup honours the usage acknowledgement before scanning and allows slow startup tasks to finish after the splash closes. About’s version and update group uses the shared animated picker for **Stable** and **Next preview**. Changing the channel refreshes the check and its release notes. About offers **Install update** for a verified package on a per-user installation and the release page for an earlier machine-wide installation.

- **Depends on** the profile and background cancellation state, `StartupWindow`, `WindowsDesktop`, the main-window watcher and scan methods, `UpdateFeed`, and update action methods.
- **Used by** `App` on splash startup, `Launcher.axaml.cs` for the path that opens without a splash and after the usage notice, and `Launcher.Settings.cs` for About.

[Startup source](../../../avalonia/LGLauncher.Desktop/Launcher.Startup.cs) · [Updates](updates.md) · [Preferences](settings.md)

## `avalonia/LGLauncher.Desktop/Launcher.LibraryMaintenance.cs`

Removes library entries and their matching managed-installation records by full executable path. Duplicate library references keep the shared record until the final reference is removed. The shared game menu confirms explicit removal and then returns Home. The original executables, installed mods, archives and user-selected originals stay on disk. Launcher-managed media follow the asset cleanup policy.

Startup checks recorded executable paths in the library and managed installations. It skips packaged Windows apps with no executable path, archived games and their mod records, titles awaiting setup, paths that cannot be checked, and entries with pending file recovery. The scrollable confirmation lists each missing path once and identifies the entries it represents. Before applying the confirmed batch it rechecks executable availability and the saved references. A save failure restores the library ordering, ignored paths and any retired mod records. A successful removal adds library paths to the discovery ignore list and refreshes the affected views.

- **Depends on** the shared modal and menu helpers, library store, mod transactions, archive and transfer state, and the window lifecycle.
- **Used by** main-window startup, the shared game context menu, and the Mods-only desktop fixture.

[Library maintenance source](../../../avalonia/LGLauncher.Desktop/Launcher.LibraryMaintenance.cs) · [Managed mods](mods.md) · [Desktop verification](verification.md#avalonialglauncherdesktoplaunchermodsverificationcs)

## `avalonia/LGLauncher.Desktop/StartupWindow.axaml`

Defines the splash window's Loosey Launcher title, artwork, contrast gradients, operation text, and progress bar. The splash owns a small independent visual surface so startup can report progress before the main window opens.

- **Depends on** Avalonia window and panel controls, theme brush and font tokens, the shared `lg-progress` style, and the paired `StartupWindow` code-behind.
- **Used by** `StartupWindow.axaml.cs` to display the embedded artwork and update progress, and by `Launcher.Verification.cs` for splash layout checks.

[Splash markup](../../../avalonia/LGLauncher.Desktop/StartupWindow.axaml)

## `avalonia/LGLauncher.Desktop/StartupWindow.axaml.cs`

Loads the splash artwork and updates the operation label and progress bar. It applies the chosen font, optional progress motion, and native window frame support, and disposes the artwork bitmap on close.

- **Depends on** `StartupWindow.axaml`, the embedded `LGLauncher.Welcome.jpg` resource, Avalonia imaging, the shared motion styles, and `WindowsDesktop`.
- **Used by** `Launcher.Startup.cs` to construct and update the splash, `App.axaml.cs` for its lifetime, and the splash verification checks.

[Splash source](../../../avalonia/LGLauncher.Desktop/StartupWindow.axaml.cs)

## `avalonia/LGLauncher.Desktop/WindowsDesktop.cs`

Keeps Windows platform work outside the page code. It manages the existing `LG Launcher` startup registry entry, native window frame and animation settings, non-client pointer tracking, and executable icon extraction with Win32 resource cleanup. It reports the desktop session's input idle duration to Social Tools for the Away status. [GetLastInputInfo](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-getlastinputinfo)

The Windows app picker enumerates packaged Start menu entries through the Shell AppsFolder. It identifies each by [AppUserModelID](https://learn.microsoft.com/en-us/windows/configuration/store/find-aumid). Play calls [IApplicationActivationManager.ActivateApplication](https://learn.microsoft.com/en-us/windows/win32/api/shobjidl_core/nf-shobjidl_core-iapplicationactivationmanager-activateapplication) with the saved arguments and passes the returned process to GameSessions.

The qBittorrent startup check uses this adapter to look for the desktop process and to find `qBittorrent\qbittorrent.exe` under Program Files, Program Files (x86), or the current user's Local Programs directory.

- **Depends on** Avalonia's window, compositor, and imaging APIs, `LG.CustomWindowDecorations` from `App.axaml`, the current-user registry, and the Win32/DWM/GDI/Shell interop APIs.
- **Used by** the main and splash windows for chrome, `Launcher.Behaviour.cs` for the startup registration, `Launcher.Settings.cs` for motion preferences, `Launcher.Artwork.cs` for pointer tracking and icon fallback, and the smoke tests for native captions.

[Windows platform bridge](../../../avalonia/LGLauncher.Desktop/WindowsDesktop.cs)
