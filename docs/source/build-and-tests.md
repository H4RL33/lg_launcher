# Build, packaging, tests, and assets

[Source map](README.md) · [Coding style and lint](../coding-style.md) · [Desktop](desktop/README.md)

Run commands from the repository root. For UI changes prefer a focused fixture covering the changed behaviour. Review only affected states at actual layout boundaries. Use the full integration suite when the change warrants broader coverage. The default Windows product is `build/Loosey Launcher.exe`. Smoke fixtures and staging files belong under `.build-work/`. Create that directory before running the standalone gallery smoke on a fresh checkout. The source tree can be used without release credentials.

| When | Command |
| --- | --- |
| After changes | `pwsh -NoProfile -File ./lint.ps1` |
| Shared model, parsers, process tracking, or discovery | `pwsh -NoProfile -File ./build.ps1 -Test` |
| Game and archive library management | `pwsh -NoProfile -File ./tests/Verify-AvaloniaMigration.ps1 -LibrariesOnly -Launcher "./avalonia/LGLauncher.Desktop/bin/Release/net10.0/Loosey Launcher.exe"` after the Release build |
| Appearance and list menus, profile links, RAWG integration, Home first row, artwork encoding and depth parallax, title-bar volume and visualiser, or dynamic rule options | Use the library management command above with `-WindowsAppsOnly` for packaged app targets, or `-AppearanceOnly`, `-ProfileLinksOnly`, `-RawgOnly`, `-HomeRowOnly`, `-ArtworkOnly`, `-AudioOnly` or `-CollectionRulesOnly` in place of `-LibrariesOnly`. |
| Full desktop regression, migration, or update handoff | `pwsh -NoProfile -File ./build.ps1 -Smoke` |
| Library editor, Home shelves, Collections overview, and Library preferences | Build the Windows executable, then run `pwsh -NoProfile -File ./tests/Verify-AvaloniaMigration.ps1` to check the isolated desktop fixture and capture the layouts. |
| Web workspace | Build the Windows executable, then run `pwsh -NoProfile -File ./tests/Verify-AvaloniaMigration.ps1 -WebOnly` with the WebView2 Runtime installed. |
| Social Tools accounts | Build the Windows executable, then run `pwsh -NoProfile -File ./tests/Verify-AvaloniaMigration.ps1 -SocialOnly` with the in-memory account service fixture. |
| Loosey Overlay native screenshots | Build the Windows executable, then run `pwsh -NoProfile -File ./tests/Verify-AvaloniaCapture.ps1` on an interactive Windows desktop with Graphics Capture. |
| Community Hub and screenshot sharing | Run the Social-only desktop fixture for AVIF encoding, local original preservation, and hub viewing and moderation. Run [disposable service checks](social-service.md#supabasetestscommunity_screenshotsts) for visibility, quotas, and notification permissions. |
| Hosted Social Tools service | Run the [Deno handler and disposable database checks](social-service.md#supabasetestsaccountsts). |
| Windows Mods UI only | `pwsh -NoProfile -File ./tests/Verify-AvaloniaMigration.ps1 -Launcher './build/Loosey Launcher.exe' -ModsOnly` |
| Windows mod package and transaction fixtures | `pwsh -NoProfile -File ./tests/Verify-AvaloniaMods.ps1 -Launcher './build/Loosey Launcher.exe'` |
| OptiScaler catalog importer | `python -B -m unittest discover -s tests -p 'test_import_optiscaler_catalog.py'` |
| Shared UI preview and control smoke | `dotnet run --project avalonia/LGLauncher.Gallery/LGLauncher.Gallery.csproj -- --smoke .build-work/gallery.png` |
| Windows Setup changes | `pwsh -NoProfile -File ./build-installer.ps1 -Launcher './build/Loosey Launcher.exe' -Smoke` |
| In-app Windows Setup upgrade | `pwsh -NoProfile -File ./tests/Verify-AvaloniaSetupUpdate.ps1` |

## Stable Windows releases

1. Select changes for `next`, set `Version` in the [Desktop project](../../avalonia/LGLauncher.Desktop/LGLauncher.Desktop.csproj) to the approved three-part version, and commit `RELEASE-NOTES.md` for the stable tag. Review the notes in the `next` → `main` pull request after Windows integration passes. [Development and release workflow](../workflow.md#publish-from-main)
2. After Release integration passes, run any additional fixtures relevant to the release. With release authorization, push the matching `vX.Y.Z` tag from the resulting `main` commit.
3. Wait for the read-only verification job to build the Setup payload and installer from the tagged source. It verifies the Windows product version, runs desktop and Setup smoke tests, and uploads the installer and its identical compatibility copy under the previous `LG-Launcher-Setup` name. A separate write-enabled job downloads the artifact by ID, validates it, and publishes the installers and reviewed notes. It checks that the public release body matches the tagged notes and that each installer is downloadable. Installed updaters verify the selected asset with its GitHub SHA-256 digest.

Packaging-only `verify-packaging-vX.Y.Z` tags can build and verify Setup for a candidate from `next` without publishing it. Add a numeric suffix such as `-2` to repeat the check.

[Project releases](https://github.com/H4RL33/lg_launcher/releases) · [Updater contract](desktop/updates.md)

## Next preview Windows releases

The publication workflow starts when a maintainer pushes `vX.Y.Z-next.N` for a first-parent commit on `next`. It checks the base against the Desktop project version, builds with `-PreviewRevision N`, and runs desktop and Setup smoke. A second job runs lint, Windows core fixtures, and the preview-to-stable Setup upgrade on the tagged commit in parallel. Both jobs must succeed and identify the same commit before publication. Next previews are GitHub prereleases and stay out of the Stable feed.

For local Setup packaging, run `pwsh -NoProfile -File ./build.ps1 -PreviewRevision 1` and then `pwsh -NoProfile -File ./build-installer.ps1 -Launcher './build/Loosey Launcher.exe' -Smoke`. The preview tag and About use `X.Y.Z-next.N`. Windows product metadata and the Setup asset filename use the numeric form `X.Y.Z.N`. The preview uses the base Windows file version so Setup can replace successive previews and promote to the stable build. GitHub publishes the verified Setup downloads with the reviewed notes from the tag. [Preview release procedure](../workflow.md#publish-a-next-preview)

## Hotfix Windows releases

The workflow accepts `vX.Y.Z-hotfix.N` on the first-parent history of `hotfix/vX.Y.Z`. The tagged source must descend linearly from the exact Stable tag on `main`. One runner packages and smoke-tests Setup. Another runs lint, core fixtures, and the same-version Stable-to-Hotfix Setup upgrade. Both must pass for the tagged commit before publication. [Hotfix procedure](../workflow.md#publish-a-hotfix)

For local packaging, run `pwsh -NoProfile -File ./build.ps1 -HotfixRevision 1` and then `pwsh -NoProfile -File ./build-installer.ps1 -Launcher './build/Loosey Launcher.exe' -Smoke`. The tag and launcher display `X.Y.Z-hotfix.1`. Windows product metadata and Setup filenames use `X.Y.Z.32768`. The fourth component is 32767 plus the Hotfix revision. Next revisions use 1–32767 directly. Both use the base Windows file version so Setup can apply same-version updates.

## `.github/workflows/publish-release.yml`

Runs Windows packaging and Setup smoke in a read-only job. The tag’s base version must match the Desktop project. Stable tags must point to the first-parent history of `main` and Next tags must point to the first-parent history of `next`. Hotfix tags must descend from the exact Stable tag on the matching maintenance branch. The packaging job builds Setup and stages the notes from the tag. The dependent write-enabled job waits for the parallel verification when publishing Next or Hotfix. It verifies the artifact handoff, tag commit, and notes blob, then publishes the installers and checks the GitHub API body and public downloads.

[Stable release workflow](../../.github/workflows/publish-release.yml) · [Stable Windows releases](#stable-windows-releases)

## `scripts/Test-ReleaseNotes.ps1`

Checks that `RELEASE-NOTES.md` starts with the specified release tag heading, includes a visible bullet in Added, Changed, or Fixed, and stays within the 65,536-character limit in About. Release preparation pull requests and publication for all channels use this check. To check a preview locally from the repository root, run `pwsh -NoProfile -File ./scripts/Test-ReleaseNotes.ps1 -Tag vX.Y.Z-next.N` with the intended tag.

[Release notes check](../../scripts/Test-ReleaseNotes.ps1) · [Release templates](../workflow.md#commit-pull-request-and-release-templates)

## `.github/workflows/publish-installer.yml`

Attaches Setup to a previously published stable release. Stage `Loosey-Launcher-Setup-X.Y.Z.exe` and its GNU-format checksum on `installer-assets/vX.Y.Z`, then push `installer-vX.Y.Z` from `main`. The workflow verifies the checksum and attaches Setup under the current and compatibility asset names.

[Historical installer workflow](../../.github/workflows/publish-installer.yml)

## `build.ps1`

[Source](../../build.ps1)

- **Purpose** — Publishes the Windows x64 Avalonia single-file executable and stages it before replacing the normal build artifact. The executable requires the installed x64 .NET 10 Runtime. `-PreviewRevision N` builds a Next preview of the Desktop project’s base version. Use `-HotfixRevision N` to build a Hotfix. `-Smoke` runs migration and updater checks against the staged file. `-Test` runs the Windows core fixtures and keeps their outputs under `.build-work/core-tests/`.
- **Depends on** — PowerShell, the .NET 10 SDK, the Desktop and core fixture projects, bundled assets, and the appropriate smoke harnesses.
- **Used by** — Development builds and verification. `build-installer.ps1` and official release staging use its verified executable as an input.

## `build-installer.ps1`

[Source](../../build-installer.ps1)

- **Purpose** — Builds `Loosey-Launcher-Setup-X.Y.Z.exe` from a versioned launcher executable. The optional smoke run gives Setup a unique identity, default folder name, and application mutex. It checks that new installs use `Loosey Launcher.exe` under the account's Local Programs directory, with a matching Start menu shortcut and HKCU display icon. It checks the installed executable hash, the installed update controls, uninstall, and that the fixture library hash survives launch and uninstall.
- **Depends on** — PowerShell, Inno Setup’s `ISCC.exe`, `installer/LGLauncher.iss`, and a built Windows executable. Installer smoke runs under the current user's permissions and writes its log, isolated profile, and captures to `.build-work/installer-smoke/`.
- **Used by** — Local packaging and the Stable, Next, and Hotfix release workflow. The Setup file is written to `build/`.

## `lint.ps1`

[Source](../../lint.ps1)

- **Purpose** — Provides a single lint command. Checks authored source whitespace, PowerShell syntax, XML markup, and developer documentation before compiling. Builds the Avalonia projects with warnings treated as errors. When given changed C# paths, it verifies their full Roslyn formatting.
- **Depends on** — PowerShell 7, `scripts/Test-DeveloperDocumentation.ps1`, the .NET 10 SDK and package restore, the Avalonia project files, and `.editorconfig`. Lint prefers the SDK in `.build-work/.avalonia-sdk` when present and otherwise uses the first `dotnet` executable on `PATH`.
- **Used by** — Agents and contributors before completing source changes and the GitHub Actions pull-request workflow. It leaves the main release executable and installed profile untouched.

## `scripts/Test-DeveloperDocumentation.ps1`

Checks the repository files discovered by `lint.ps1`. It uses PowerShell's Markdown renderer to resolve local links, image paths, and heading fragments in developer documentation. It requires unique source articles for root scripts and authored files in the documented source trees, including checked-in test fixtures and packaged assets. It checks that UI catalog paths, IDs, cross-references, source names, and style references still resolve. It emits diagnostics for lint to report and runs without network access.

[Documentation checks](../../scripts/Test-DeveloperDocumentation.ps1) · [Documentation maintenance](../README.md#maintain-the-documentation-with-the-code) · [GitHub's Markdown link rules](https://docs.github.com/en/get-started/writing-on-github/getting-started-with-writing-and-formatting-on-github/basic-writing-and-formatting-syntax#section-links)

## `.github/workflows/pull-request-lint.yml`

Checks pull request titles and routing for `dev`, `next`, and `main`, then runs lint and core fixtures on Windows. Pull requests to `next` and `main` also run desktop and Setup smoke. Pushes to `next` run lint and core fixtures, and the preview tag runs the full release verification. A pull request into `next` titled `chore(release): prepare vX.Y.Z-next.N` checks the title and notes against the Desktop project base version. On a pull request into `main`, GitHub tests the proposed merge as **Release integration**. The job requires this repository's `next` branch as the source and checks the title and notes against the stable version in the Desktop project. The `main` ruleset requires this GitHub Actions check. Other runs report **Lint**. New commits cancel earlier runs for the same pull request or push branch.

[Pull-request workflow](../../.github/workflows/pull-request-lint.yml) · [GitHub required status checks](https://docs.github.com/en/pull-requests/reference/status-checks)

## `.github/dependabot.yml`

Checks NuGet project manifests and GitHub Actions weekly and targets version update pull requests at `dev`. The default branch still holds the configuration. GitHub handles security updates against the default branch. Review any resulting security pull request on `main` and carry the selected fix through `dev` and `next`. The graphics group proposes Avalonia and SkiaSharp updates together. For the Expat follow-up, check the SkiaSharp component manifest for the proposed Windows native asset.

[Dependabot configuration](../../.github/dependabot.yml) · [SkiaSharp assessment](desktop/app.md#windows-x64-expat-assessment) · [GitHub version update setup](https://docs.github.com/en/code-security/how-tos/secure-your-supply-chain/secure-your-dependencies/configure-version-updates)

## `.editorconfig`

[Source](../../.editorconfig)

- **Purpose** — Shares indentation, whitespace, and compatible C# layout preferences between editors and the SDK formatter.
- **Depends on** — EditorConfig-aware tools and root-relative file matching.
- **Used by** — `lint.ps1 -ChangedPath` through `dotnet format`, and the IDEs used to edit project files.

## `installer/LGLauncher.iss`

[Source](../../installer/LGLauncher.iss)

- **Purpose** — Installs `Loosey Launcher.exe` for the current account without elevation. The default destination for new installs is `%LOCALAPPDATA%\Programs\Loosey Launcher`, the shortcut goes in the current user's Start menu, and uninstall is registered in HKCU. Setup checks for the x64 .NET 10 Runtime and adds a `Scope=User` marker in `LG-Launcher.install.ini` beside the executable. Upgrades retain the application ID and installation directory. A previous per-user `LG-Launcher.exe` is refreshed so an older updater can verify and restart the build at the path it started from. The new shortcuts and uninstall icon use the branded executable. An existing startup command targeting the previous executable moves to the branded path if Windows can store it without exceeding its 260-character limit. Setup and uninstall preserve the separate `%LOCALAPPDATA%\LG Launcher` profile. Inno treats the former machine-wide installation as a separate installation. The [Windows installation instructions](../../README.md#install-on-windows) describe the one-time transition.
- **Depends on** — Inno Setup, preprocessor values from `build-installer.ps1`, the launcher icon, and the Desktop app’s Windows mutex and startup registration conventions.
- **Used by** — The installer builder for local and official Windows releases.

## `avalonia/Directory.Build.props`

[Source](../../avalonia/Directory.Build.props)

- **Purpose** — Sets shared MSBuild defaults for .NET, nullable annotations, implicit usings, and the pinned Avalonia package version.
- **Depends on** — MSBuild’s automatic ancestor property imports and the .NET SDK. Individual projects can override defaults.
- **Used by** — All three Avalonia projects and any build, lint, or gallery command loading them.

## `src/app.manifest`

[Source](../../src/app.manifest)

- **Purpose** — Provides Windows application identity, compatibility, DPI awareness, and an as-invoker execution level.
- **Depends on** — Windows manifest schemas and the compiler/publisher application manifest options.
- **Used by** — `LGLauncher.Desktop.csproj`.

## `tests/LGLauncher.CoreTests.csproj`

[Source](../../tests/LGLauncher.CoreTests.csproj)

- **Purpose** — Builds the Windows core fixture runner as a .NET 10 console application. It links the model and services that the Desktop project uses.
- **Depends on** — The .NET 10 SDK, `CoreTests.cs`, `QbittorrentConnectionTests.cs`, and the linked C# files from `src/`.
- **Used by** — `build.ps1 -Test` and the pull-request workflow.

## `tests/CoreTests.cs`

[Source](../../tests/CoreTests.cs)

- **Purpose** — Exercises the shared code without a UI or a live Steam feed. Fixtures cover discovery, RAWG title matching and provider precedence, exact Steam matching, metadata and artwork URL parsing, versioned Steam logo resolution, Steam icon downloads from store metadata when discussions are gated, per-directory storage accounting and cached capacity checks, offline libraries, library defaults and nickname persistence, Steam cache publication, replacement and cancellation, collection rules, preference and library round trips, backup recovery and subsequent saves, watcher events, process completion for executable and activated targets, and the actual priority class of a launched process with the setting both on and off.
- **Depends on** — `Library.cs`, `SteamCatalog.cs`, `GameSessions.cs`, and Windows for the process fixtures.
- **Used by** — `build.ps1 -Test`, which builds and runs the .NET 10 fixture project. Process tests launch the fixture's executable app host and use disposable data beneath the test output.

The script fixtures verify discovery, watcher events, saved arguments with literal percent signs, each script's working directory, and session completion. Run the PowerShell fixture in a Windows session whose execution policy permits locally created scripts.

The SteamGridDB fixture covers title lookup, ranking, portrait filtering, square icon results by Steam App ID and SteamGridDB game ID, image URL validation, key isolation, and download size limits through injected HTTP responses.

## `tests/CommunityClientTests.cs`

Verifies the authenticated catalogue and review command transport with HTTP fixtures, including a created catalogue submission and a successful empty playtime acknowledgement. Run with the Windows core fixtures.

[Community client fixtures](../../tests/CommunityClientTests.cs)

## `tests/ReviewSystemSpecsTests.cs`

Checks review-spec formatting using Windows CIM and Linux system-file and PCI samples. The fixture covers OS versions, kernel packages and release flavour fallbacks, CPU and GPU names, installed or reported memory, unavailable hardware, and cancellation. Run with the Windows core fixture runner. [Review system-spec fixtures](../../tests/ReviewSystemSpecsTests.cs)

## `tests/QbittorrentConnectionTests.cs`

Uses an isolated local HTTP fixture to verify address validation, form encoding, WebUI path prefixes, current and older login responses, cookie reuse, version checks, logout, redirects, cancellation, optional category reuse, explicit save paths, magnet and descriptor submission, and hash-scoped commands. Run with the core fixtures.

[qBittorrent fixture source](../../tests/QbittorrentConnectionTests.cs) · [Connection service](core.md#srcqbittorrentconnectioncs)

## `tests/SocialAccountsFixture.cs`

Implements the account wire contract as an in-memory HTTP message handler for the core and desktop fixtures. It generates private numbers, friend codes, and session tokens and tracks verifiers, token digests, admission limits, deadlines, and profile revisions in one process. It serves fixture requests without opening a socket. Its local counters exercise throttling and expiry. Production shared admission, persistent storage, and avatar handling are specified separately in the [account design](../superpowers/specs/2026-11-29-v0.2-social-accounts-design.md).

[Fixture source](../../tests/SocialAccountsFixture.cs)

## `tests/SocialAccountsFixture.Friends.cs`

Extends the in-memory account transport with friend requests, participant avatars, accepted-friend presence and game starts, and recent incoming or accepted request events. The core and Windows fixture suites use separate disposable accounts to exercise the relationship and sharing rules.

[Friends fixture](../../tests/SocialAccountsFixture.Friends.cs)

## `tests/SocialAccountsFixture.Proof.cs`

Adds opt-in proof challenges to the in-memory account transport. The fixture verifies the chained hashes and enforces one submission per challenge. Its held submission lets the Windows fixture capture the verification state before the account request completes.

[Proof fixture](../../tests/SocialAccountsFixture.Proof.cs)

## `tests/SocialAccountsClientTests.cs`

Exercises the account wire contract against the in-memory service. Checks HTTPS validation, both UIN formats, activation, throttling, profile edits, authenticated avatar reads, and sign-out. Proof-of-work checks cover the shared hash vector, both protected operations, cancellation, validation and compatibility. Friends checks cover pending avatar access and revocation, request event recipients and expiry, accepted presence, and compatibility with older snapshots. The core fixture runner invokes these checks.

[Account contract checks](../../tests/SocialAccountsClientTests.cs)

## `tests/Verify-AvaloniaCapture.ps1`

Creates a fresh profile and Pictures directory under `.build-work/capture-smoke/<run>/` and runs the built launcher with `--verify-capture`. The fixture opens the launcher and a separate native windowed test game. Keep them free to change foreground focus during the run. A timeout stops the fixture launcher, and the test game closes when its parent leaves. The run folder contains numbered UI and game PNGs, actual originals, a synthetic HDR sample, and `capture-report.txt`.

[Capture smoke script](../../tests/Verify-AvaloniaCapture.ps1) · [Fixture behaviour](desktop/capture.md#avalonialglauncherdesktoplaunchercaptureverificationcs)

## `tests/Verify-AvaloniaMigration.ps1`

[Source](../../tests/Verify-AvaloniaMigration.ps1)

- **Purpose** — Drives the Windows launcher with an isolated legacy-format library. Verifies a read-only open, runs the integrated UI/migration suite including Storage and resumable artwork optimization, captures screenshots, checks what the library saves, and reopens the fixture with software rendering selected. The full migration run allows 240 seconds for timed music and UI checks on Windows CI. A timeout reports the verification mode and the most recent captures. `-LibrariesOnly` runs isolated library management, discovery and storage checks. `-ModsOnly` runs the Mods UI fixture alone. The optional existing library input is copied into a test folder first. Reports and screenshots go under `.build-work/smoke/`.

`-SocialOnly` exercises the account and friend flows and captures the top and scrolled Game Details at narrow, typical, and wide sizes supported by the current display. [Game Details fixture](desktop/social.md#avalonialglauncherdesktoplaunchersocialgamedetailsverificationcs)
- **Depends on** — A built Avalonia executable, the Desktop verification entrypoints, and sample artwork.
- **Used by** — `build.ps1 -Smoke` and direct smoke runs against a specific portable executable.

## `tests/fixtures/theme-audio/tone.mp3`

Synthetic 220 Hz mono tone for checking MP3 theme import and Windows decoder availability. The migration harness copies it into the fixture profile.

## `tests/fixtures/theme-audio/tone.ogg`

The same generated tone encoded as Ogg Vorbis. It exercises decoding and validation without network or OS codec downloads.

## `tests/fixtures/theme-audio/tone.opus`

The same generated tone encoded as Ogg Opus. It checks that a supplied Opus track can be converted into a playable profile asset.

## `tests/Verify-AvaloniaUpdate.ps1`

[Source](../../tests/Verify-AvaloniaUpdate.ps1)

- **Purpose** — Tests the in-app update worker’s executable replacement, rollback, and restart acknowledgement with disposable executable copies. Rollback cases cover early exit, another-instance activation, and a running process that never confirms readiness. A restart without an outcome message also checks cleanup.
- **Depends on** — A single-file Avalonia executable exposing the verification-only CLI, `UpdateInstallVerification.cs`, and `UpdateInstaller.cs`. Uses a fixture package and temporary paths.
- **Used by** — `build.ps1 -Smoke` and direct smoke runs against release candidates.

## `tests/Verify-AvaloniaSetupUpdate.ps1`

[Source](../../tests/Verify-AvaloniaSetupUpdate.ps1)

- **Purpose** — Builds and installs two versions under a unique per-user Setup identity. It restores the previous executable and shortcut layout, checks that a copied marker cannot apply an upgrade, and runs the real Setup update worker from the registered custom directory. It checks both executable hashes, the branded shortcut, uninstall registration, restart from the branded path, and staging cleanup. `-PreviewPromotion` exercises promotion from `0.0.2-next.17` to stable `0.0.2`. `-HotfixUpgrade` exercises the same-base upgrade from Stable `0.0.2` to `0.0.2-hotfix.1`. It uninstalls the fixture and stores outputs under `.build-work/setup-update-smoke/`.
- **Depends on** — Windows, the x64 .NET 10 SDK and runtime, Inno Setup, the Desktop project's `SetupFixtureAppId` build property, and `UpdateInstallVerification.cs`.
- **Used by** — Direct verification when changing the installed update or setup handoff.

## `tests/Verify-AvaloniaMods.ps1`

Runs catalog, mod package, deployment, and recovery checks under `.build-work/mods-smoke/`. The default run uses synthetic fixtures, including the RenoDX index and release metadata and a test x64 DLL. Optional `-Archives` points to a directory containing the fixed official assets listed in the [reviewed package table](desktop/mods.md#avalonialglauncherdesktopmodsmodpackagescs) under their original filenames. Supply both the full add-on `ReShade_Setup_6.8.0_Addon.exe` and the standard `ReShade_Setup_6.8.0.exe` to exercise the upgrade. Optional `-Catalog` checks a generated OptiScaler wiki catalog through the launcher's downloader and cache. Both inputs can be used in the same run.

The same fixture checks both managed mod staging paths used by game archives, including saved configurations and an uninstall preflight failure.

The selected executable supplies the embedded fixtures. Any failed fixture fails the script, with the launcher report included in the error. The published v0.1.17 executable embeds an older DXGI spoofing fixture that can encounter a sharing violation after closing its disposable game process.

[Mod harness](../../tests/Verify-AvaloniaMods.ps1)

Use `tests/Verify-AvaloniaMigration.ps1 -TransfersOnly` to exercise transfer actions, linked library entries and explicit executable setup independently of the native browser. It verifies the portrait progress bar and the colour reveal in cached Steam portraits and icons at three window widths. The harness reopens the fixture in a second launcher process and checks that a published download is still awaiting setup.

Use `tests/Verify-AvaloniaMigration.ps1 -ArchivesOnly` to exercise both archive codecs, the round-trip and collision paths, and the archive journal using isolated data. Use an NTFS workspace for the Windows download marker and hard link fixtures. The codec fixture verifies that decode workers exit on completion, mid-frame pause, and cancellation. The desktop fixture captures Storage, Home and Game Details at three window sizes. [Game archive verification](desktop/archives.md#avalonialglauncherdesktoplauncherarchivesverificationcs)

Use `tests/Verify-AvaloniaMigration.ps1 -QbittorrentOnly` to check connection saving, category and queue operations, recovery from a transient empty poll and external removal against a disposable WebUI fixture. It also checks loopback startup eligibility and the confirmation actions, and captures the prompt and sidebar outage status at three window widths. Run it in a Windows sign-in session so current-user credential protection is available. [Web workspace](desktop/web.md)

## `tests/verify_torrent_pause.py`

Run `python -B tests/verify_torrent_pause.py "build/Loosey Launcher.exe"` against a local development build. The Python standard-library fixture serves a private torrent through a loopback tracker and a single throttled seed. It starts the launcher's headless pause check, verifies the entire published 8 MiB payload, and writes its descriptor and output under `.build-work/torrent-pause/`. The fixture takes about 45 seconds to publish the payload. Stopping a resumed published seed can take another minute in MonoTorrent 3.0.2. [Fixture source](../../tests/verify_torrent_pause.py) · [Transfer measurements](desktop/web.md#controlled-transfer-measurements)

## `scripts/import_optiscaler_catalog.py`

Reads the committed tables from a local checkout of the official OptiScaler wiki and produces versioned advisory JSON. With `--previous`, it preserves the published file when the entries are unchanged and rejects large unexpected losses. To check upstream data locally, clone the wiki into `.build-work/optiscaler-wiki`, then run `python -B scripts/import_optiscaler_catalog.py --wiki-dir .build-work/optiscaler-wiki --output .build-work/optiscaler-v1.json`.

[Importer](../../scripts/import_optiscaler_catalog.py) · [OptiScaler wiki repository](https://github.com/optiscaler/OptiScaler.wiki.git)

## `tests/test_import_optiscaler_catalog.py`

Exercises the Markdown importer and its publication guards with checked-in sample tables and in-memory catalog documents. The workflow runs these Python tests before fetching upstream content.

[Importer tests](../../tests/test_import_optiscaler_catalog.py)

## `tests/fixtures/optiscaler-compatibility.md`

Provides representative wiki tables for the importer tests, including entries and table structures used to exercise parsing and validation.

[Markdown fixture](../../tests/fixtures/optiscaler-compatibility.md)

## `.github/workflows/optiscaler-catalog.yml`

Runs in the public Loosey Launcher repository on `main`. The job runs at 04:37 UTC daily, on changes to the publisher or its fixtures, and when dispatched manually. It runs the tests and fetches the wiki on each run. It publishes changed entries as `optiscaler-v1.json` on `mods-support/compatibility-catalog`. When the entries are unchanged, it normally exits without a commit and makes an empty keepalive commit if the branch's last commit is at least 30 days old. A failed import or validation leaves the previous catalog available.

[Workflow](../../.github/workflows/optiscaler-catalog.yml) · [Launcher catalog cache](desktop/mods.md#avalonialglauncherdesktopmodsmodcatalogstorecs)

## `assets/welcome.jpg`

[Source](../../assets/welcome.jpg)

- **Purpose** — Supplies the 1200 × 800 branded splash and preview artwork and a deterministic image fixture for desktop checks. The flat frosted-glass controller sits on the right so the splash can place its title and status over the darker areas.
- **Depends on** — Avalonia's JPEG decoding and the embedded-resource names in the project files.
- **Used by** — The Desktop splash, Gallery preview, migration fixtures, and RSS image fixtures.

## `assets/launcher.ico`

[Source](../../assets/launcher.ico)

- **Purpose** — Supplies the Windows application and setup icon. It uses the controller cropped from `assets/welcome.jpg`, centered on a rounded navy tile with transparent outer corners. The ICO contains ten 32-bit sizes from 16 × 16 to 256 × 256 pixels.
- **Depends on** — Windows ICO support and build-time icon embedding.
- **Used by** — The Desktop executable and window and `installer/LGLauncher.iss`.

## `.gitignore`

[Source](../../.gitignore)

- **Purpose** — Keeps build products, intermediate files, and scratch release work out of the source tree’s tracked changes.
- **Depends on** — Build and test outputs following the documented directory conventions.
- **Used by** — Git when the source workspace is a checkout.
