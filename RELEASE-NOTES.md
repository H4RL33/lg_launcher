# Loosey Launcher v0.2.2

## Added

- Manage multiple game and archive libraries in Settings → Storage. Give them names, choose defaults and see how much space each uses. Existing folders carry over automatically.
- Move installed games between libraries from the game menu, including games with launcher-managed mods. Edited settings and the ability to restore original files stay intact.
- Browse destinations by name and free space in GiB, or add a library directly from the picker. Moves check capacity before copying. New archives warn if the uncompressed game might not fit and let you continue.
- Launch packaged Microsoft Store games. In Add game or Edit game, choose Microsoft Store app and select the installed app.
- Use a personal RAWG API key to fetch genres and tags. Choose Steam or RAWG as your preferred source. RAWG can also supply release dates, developers and publishers for games without a Steam match.
- Build dynamic collections by Scale and Release year, including year ranges.
- Control theme music from the title bar. Settings → Library → Audio adds loudness normalisation, precise start and fade timings, reverb and a visualiser that pulses the highlights of game backdrops.
- Import theme music from a URL in Manage metadata. URL imports require yt-dlp and FFmpeg with libopus on PATH and save the track as 128 kbps Opus for offline playback.
- Choose a custom accent per game, browse new colourways including Fluent / Mica light and dark, and preview palettes and fonts in their menus.
- Adjust image format, quality and resolution for each type of fetched artwork. Enable Background Reconstruction under Appearance → Motion to reduce stretching around moving subjects in Depth Parallax.
- Choose the optional Hotfix channel in About to receive emergency fixes and newer Stable releases. Windows Setup installs keep your Automatic updates preference.

## Changed

- Drag queued operations to preview a new order. Operations and Notifications slide rows in and out as the list resizes. Reduce Motion makes these changes immediate.
- Storage reuses library breakdowns during a session and refreshes them when files change. Depth maps and reconstructed backgrounds for unchanged artwork are reused across restarts.
- Recently played defaults to two weeks and can cover seven days to one year. You can hide archive badges in Game Tiles and open Edit game from the backdrop menu.
- Theme music continues when the launcher loses focus and fades out when you start a game. Menus follow your corner radius and open upwards near the bottom of the window.
- Find RAWG attribution, third-party licences and information about AI-assisted development in About.

## Fixed

- RAWG searches include all platforms and prioritise exact titles. Loosey retries temporary connection failures and offers a refresh button in Settings.
- Home keeps your scroll position after dismissing a tile menu. The first library row appears sooner, and game backdrops keep their framing while depth loads.
- Fixed missing Steam logos for some games and alignment issues in profiles and friend activity.
- Removing a launcher-managed torrent in qBittorrent clears its transfer after repeated successful checks. Downloaded files stay in place.
