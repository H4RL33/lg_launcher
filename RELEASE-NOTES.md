# Loosey Launcher v0.2.0-next.4

To receive this release, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Archive games from their action menu after choosing an archive folder in **Settings → Storage**. Choose LZMA2 or Zstandard and Fast, Balanced, or Maximum effort. Archived titles stay in the library with desaturated artwork and an archive badge. **Unarchive** restores the original install folder.
- Choose whether to keep or remove launcher-managed mods when archiving. Kept mods, their settings, and their rollback files are restored with the game.
- Open **Operations** beside the notification bell to see archive or restore progress, estimated time remaining, and Cancel.
- Save an authenticated qBittorrent WebUI connection in **Settings → Transfer Manager**. Turn on **Use qBittorrent** to submit new torrents through it. You can set an optional category and map the server's download root to a Windows folder.

## Changed

- The notification bell opens a history fly-out above the status bar and keeps the current page in place.

## Fixed

- The selected interface font now applies to detached pickers and other launcher popups. Dynamic collection suggestions use the shared picker padding and animate when motion is enabled.
