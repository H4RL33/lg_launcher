# Loosey Launcher v0.2.1-next.4

To receive this release, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Game Community Hubs and player profiles open as full pages. Hubs support text posts, galleries, polls, and reviews. Profiles can show friends, recent games, and community activity according to Social sharing settings.
- Reviews support Recommended, Mixed, and Not Recommended verdicts, optional detected hardware and OS information, tracked playtime, and expandable revision history.
- Open **Browse SteamGridDB** in **Manage metadata** to search for portraits, backdrops, logos, and game icons. Local icon files are supported too.
- Home has a **Ready to play** filter. Collections have their own tile column and minimum width settings.
- Storage can report archives on other drives and clear cached optimised Steam artwork so it can be fetched again.

## Changed

- Downloading games use their matched Steam title and icon when available. Colour reveals the completed portion of their artwork, with a progress bar along the portrait edge. Adjust or disable blur under **Settings → Library → Game Tiles**.
- Archived artwork, logos, and icons use grayscale. Game Details keeps the original artwork-derived accent when enabled.
- Community cards open from anywhere on the card. Full-page posts show the author's avatar and an accent Back button. Reviews put specs and playtime beside the review at wider sizes.
- New qBittorrent transfers save directly into the chosen destination folder.

## Fixed

- Community Hub image posts work with the hosted Social service.

- Home keeps the Ready to play movement separate from the hover effect, shows the full playtime pill, and hides the controller placeholder when artwork is present.
- Library scrolling reuses prepared archived and downloading artwork and defers the executable check until the game menu opens.
- Collections, Library, and Archived prepare sidebar rows before they enter view so the bottom edge stays populated while scrolling.
