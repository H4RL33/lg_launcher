# Loosey Launcher v0.2.1-next.3

To receive this release, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Archive, Restore, and Move in Operations have icon buttons for Pause, Resume, and Cancel. Pause waits for a safe checkpoint.

## Changed

- Restore and archive verification decode independent frames in parallel within the memory budget. Older single-stream archives use the sequential reader.
- **Use system memory** can add compression workers during an archive when you free up RAM. It accounts for the existing workers and keeps a 4 GiB reserve.
- Operations estimates the time left to compress using the last ten seconds of completed frame throughput and the remaining bytes.
- Archiving skips a redundant directory scan on the standard path and reuses the verified manifest for the staged source check.
- Move archive keeps the source through the SHA-256 comparison and library save. The copy and checksum stages report progress, and interrupted moves can recheck the destination before deleting the original.

## Fixed

- Operations and Notifications use equal left and right insets.
