# Loosey Launcher v0.2.2-next.3

## Added

- Move installed games between libraries from the game menu. Launcher-managed mods, edited settings and the ability to restore original files move with the game.
- Choose a game or archive library by name, check its free space in GiB or add a library directly from the destination picker. Moves check for enough space before copying. New archives warn if the uncompressed game might not fit and let you continue.
- Enable Background Reconstruction under Appearance → Motion to reduce stretching around moving subjects in Depth Parallax. Loosey reuses the reconstructed background on subsequent visits.

## Changed

- Drag queued operations to preview their new position. Operations and Notifications now slide rows in and out as their lists resize. Reduce Motion makes these transitions immediate.
- Storage reuses library usage breakdowns during the session and refreshes them when files change.
- The theme music visualiser now pulses the highlights of the backdrop.
- Find RAWG attribution, third-party licences and information about AI-assisted development in About.

## Fixed

- RAWG searches include all platforms and prioritise exact game titles. Loosey retries temporary connection failures and offers a refresh button in Settings.
