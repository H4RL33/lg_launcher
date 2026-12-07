# Loosey Launcher v0.2.0-next.5

To receive this release, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Choose the compression algorithm, effort, and destination each time you archive a game. **Settings → Storage** sets the defaults, including whether to archive beside the game folder.
- Restore archived games from **Settings → Storage → Game archives**, where each entry shows its original size and compressed file size.
- Enable **Pause archives during gameplay** to pause Archive and Restore at disk checkpoints and resume when the last launcher-tracked game closes. Operations shows the paused state and keeps Cancel available. Older archives remain readable. Restore archives created by this preview with this version or later.
- At startup, review missing game executables and choose whether to remove their library and managed-installation entries. The review skips archived games and games awaiting setup.

## Changed

- **Restore** replaces **Unarchive** in game actions.
- Profile volume usage separates Installed games, Game archives, Game assets, and Other launcher data.
- Notifications and Operations slide into and out of view when motion is enabled.
- Windows Setup and the portable download use Loosey Launcher names. Compatibility downloads keep updates working for existing installations.

## Fixed

- The Library sidebar prepares an extra row above and below the viewport where available, reducing pop-in while scrolling.
- Removing a game from the library also removes its matching managed-installation entry while preserving the files on disk.
