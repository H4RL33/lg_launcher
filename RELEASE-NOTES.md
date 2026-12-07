# Loosey Launcher v0.2.0

This release brings game archiving, Social Tools, and qBittorrent routing to the Stable channel.

## Added

- Archive an installed game with lossless LZMA2 or Zstandard compression. Choose the effort, store the archive beside the game folder or in a separate directory, and decide whether to keep launcher-managed mods. **Settings ? Storage ? Game archives** sets the defaults.
- Archived games stay in your library with desaturated artwork and an archive badge. **Restore** returns the game to its original folder and restores any managed mods you kept. Storage shows the original and compressed sizes and offers a Restore button.
- New archives preserve supported Windows access rules. For folders owned by a different account, you can choose to make your Windows account the owner on restore. Set that choice per game or as a default in Storage. Open archives containing this permission information with v0.2.0 or later, or with v0.2.0-next.6.
- Operations keeps archive and restore progress, estimated time remaining, and Cancel in the footer. The optional **Pause archives during gameplay** setting saves progress to disk and resumes after the last launcher-tracked game closes.
- Social Tools lets you sign in with a private number, edit your profile, add friends by shareable code, and see shared play activity on Steam-matched Game Details. Loosey Launcher can remember your sign-in on the same Windows account and launcher profile.
- The Loosey Overlay can capture screenshots with F12. My captures keeps full-size originals, and Community Hubs can share copies with friends or other signed-in players.
- Save and test a qBittorrent WebUI connection in **Settings ? Transfer Manager**. Enable **Use qBittorrent** to route new torrents through it, with an optional launcher category and download path mapping.
- Enable **Depth Parallax** in **Settings ? Appearance ? Motion** for interactive depth on Game Details artwork. The first opt-in downloads the model and the launcher generates and caches depth maps locally.

## Changed

- Notifications and Operations open as footer fly-outs and slide in and out when motion is enabled. Use Operations to manage the watched library folder, rescan it, or cancel a scan.
- Storage separates installed games, archives, game assets, and other launcher data in the profile volume bar.
- Windows downloads use the Loosey Launcher name. If updating manually, run **Loosey-Launcher-Setup-0.2.0.exe** for an installed copy or replace your portable executable with **Loosey-Launcher.exe**. Existing profiles and installs are preserved. To switch from the preview channel, choose **Stable** in **Settings ? About ? Version & Updates**.

## Fixed

- Home and the Library sidebar prepare extra rows while scrolling to reduce artwork and row pop-in.
- Popups use the selected interface font. Dynamic collection suggestions use the shared picker animation and padding.
- Removing a game from your library also removes its managed-installation entry while keeping the files on disk. At startup you can review and remove entries whose executables are missing. Archived games and games awaiting setup stay in the library.
