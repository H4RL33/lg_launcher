# Loosey Launcher v0.2.1-next.2

To receive this release, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Queue multiple game archives. Drag their handles in **Operations** to change the order, or use the arrow keys on a focused handle. You can cancel a waiting job before it touches the installation.
- Set a custom compression memory budget in MiB, globally or for an individual game. The launcher warns when a custom value would leave less than 4 GiB available. **Use system memory** sizes the worker pool with a 4 GiB reserve.
- Open a Steam-matched game in SteamDB by selecting its **Steam App ID** in Game Details.

## Changed

- Archived games move into a sortable, collapsible **Archived** section below **Collections** in the sidebar. Restoring a game returns it to **Library**.
- The **Archived games** list in Storage shows game icons, a bordered **Move** button, and an accent **Restore** button with an archive icon.
- Compression starts workers sooner and can use more than 16 workers when the CPU and memory budget allow.
