# Game Archives and qBittorrent Implementation Plan

> Implement each task against the approved design. Run its regression before and after the change.

**Goal** — Save and use qBittorrent WebUI connections and archive installed games with optional launcher-managed mods.

**Architecture** — Keep provider-specific torrent persistence inside the Web transfer service. Coordinate archive transactions from Desktop and use a verified streaming archive service for file contents.

**Tech stack** — .NET 10, Avalonia, the qBittorrent Web API, TAR with XZ or Zstandard.

**Spec** — [Approved design](../specs/2026-12-07-archives-and-qbittorrent-design.md)

## Constraints

- Preserve existing profiles, credentials, game artwork, and transfer jobs.
- Use archived state to preserve game IDs, collection membership and history.
- Verify a durable copy before retiring either source. Keep all fixture files under the build workspace.
- Use catalogued controls and run visual checks at 730, 1230 and 1600 DIPs where the display allows.

## Tasks

### qBittorrent settings and transfers

- [x] Extend the loopback fixture in `Launcher.Web.Verification.cs` to verify Save, restart persistence, backend choice, magnet and file submission, category creation or reuse, and rejected duplicate ownership.
- [x] Implement authenticated jobs in the web transfer service and protect credentials in its profile store. Bind Save, Use qBittorrent and category/path settings in `Launcher.Web.Settings.cs`.
- [x] Verify existing jobs stay with their backend and only launcher-owned jobs receive remote commands.
- [x] Update the web source documentation and run Transfers-only and focused qBittorrent fixtures. The broader Web fixture hit the same Files column-resize assertion on the unchanged development baseline.

### Archive codecs

- [x] Test lossless round trips, executable validation, corrupted archives and unsafe entries with disposable files.
- [x] Implement `GameArchive.CreateAsync` and `GameArchive.ExtractAsync` for both supported algorithms and all three settings. Include optional staged managed-mod data.
- [x] Verify unsupported Windows file features are detected before the original can be retired.

### Managed mod archive data

- [x] Test packaging and restoring rollback records and edited files, and removing managed additions from a staged game.
- [x] Add mod transaction helpers that prepare archive input, retire or restore per-game state and run existing uninstall rules on staging.
- [x] Verify failure and retry with the live game and existing installation records.

### Archive transactions and library UI

- [x] Add archive round-trip and interruption coverage to the migration fixture. Exercise Archive availability, retained game identity, collision handling and original contents.
- [x] Add optional archive settings and state in `src/Library.cs`. Coordinate staged moves and startup recovery from `Launcher.Archives.cs` and the archive transaction helper.
- [x] Add settings, menu actions and archived states to Storage, the game menu, details and shared game cards. Guard launching, file changes and active torrent payloads.
- [x] Update the source articles and UI catalog. Capture and inspect settings, dialogs and cards at three widths.
- [x] Run lint with changed C# paths, the core checks and desktop fixtures. Review the full diff and keep the branch unslated.

### Footer fly-out

- [x] Share one anchored footer surface between Notifications and Operations. Preserve content focus, scrolling, Escape dismissal, and native browser layering.
- [x] Move the bell history from full-page navigation into the fly-out. Keep existing notification routing and the unread count.
- [x] Run archive and restore work in the background. Show progress, ETA, cancellation and recent results, and protect active paths from launcher-controlled file actions.
- [x] Verify cancellation with real archive fixture files, notification routing, live refresh, and narrow-width scrolling. Capture both fly-outs and update their source and catalog entries.
