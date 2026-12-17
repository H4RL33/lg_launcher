# Loosey Launcher v0.2.2-next.2

## Added

- Manage several game and archive libraries in Settings → Storage. Name each folder, choose defaults and see a storage breakdown for each location. Existing folders carry over automatically.
- Launch packaged Microsoft Store games through Windows. In Add game or Edit game, choose Microsoft Store app under Game source and select the installed app.
- Add a personal RAWG API key to fetch genres and tags and choose Steam or RAWG as the preferred source. Games without a Steam match can also use RAWG release dates, developers and publishers.
- Build dynamic collections with Scale and Release year rules, including year ranges.
- Choose an image format, quality and resolution preset for each type of fetched artwork.
- Explore more colourways and variants, including Fluent / Mica light and dark. Preview palettes and fonts directly in their menus.

## Changed

- Recently played defaults to two weeks. Choose from seven days, two weeks, one month, three months, six months or one year.
- Depth maps persist for unchanged artwork without a count limit. Loosey cleans up unused maps and cached media, keeping imports needed by the recovery backup.
- Menu highlights follow the configured corner radius. Lists and menus fade between hover and selection states, and menus near the bottom of the window reveal upwards.
- The backdrop audio visualiser is stronger, and the volume slider keeps the game accent on hover.
- Archived games use a compact Restore icon in Storage.

## Fixed

- Reduced smearing along moving edges in depth parallax. Archived artwork stays monochrome and the backdrop keeps its framing as depth loads.
- Fixed a seam above friend activity, late rendering of the first Home library row, profile community alignment and missing Steam logos for some games.
- Removing a launcher-managed torrent in qBittorrent clears the corresponding transfer after repeated successful checks. Downloaded files stay in place.
