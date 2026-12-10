# Loosey Launcher v0.2.1

## Added

- Open full-page Game Community Hubs and profiles for text posts, galleries, polls, and reviews. Share a post or review with an accepted friend through launcher notifications.
- Profiles show up to six active game communities with game icons and links to their hubs. The Community activity audience controls who can see this section.
- Reviews support verdicts, optional system specs, tracked playtime, and expandable revision history.
- Queue game archives and reorder them in Operations. Choose a compression memory budget globally or per game, and move completed archives from Storage after the copy is verified.
- Add Windows command, batch, and PowerShell scripts as games. The picker and watched folders recognise .cmd, .bat, and .ps1.
- Browse SteamGridDB for portraits, backdrops, logos, and game icons in Manage metadata. Open SteamDB from a matched game's Steam App ID.
- Filter Home to Ready to play and set tile columns and minimum widths for Collections. Create folders from the Files and picker toolbars.

## Changed

- Archive compression, verification, and restore process independent frames in parallel. Operations reports progress and supports pausing, resuming, and cancelling archive work.
- Archived games appear in their own sidebar section with grayscale artwork. Downloading games show progress as colour returns to their portraits.
- Linked downloads show when qBittorrent is unavailable. The launcher can offer to start the local qBittorrent client when its Web UI is unreachable. New transfers save directly to their chosen destination.

## Fixed

- Home and the sidebar scroll more smoothly through artwork-heavy libraries.
- Files and Downloads keep table headers aligned when columns are resized or auto-fitted.
- Compact profiles fit better, and an accepted friend can open the correct profile directly.
- Game archives preserve Windows download markers. Archives that contain these markers require Loosey Launcher v0.2.1 or later to restore.
