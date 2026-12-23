# Loosey Launcher v0.2.2-hotfix.2

## Added

- Queue game and archive moves alongside archiving in **Operations**. Drag waiting jobs to reorder them or cancel an individual job.
- Follow copies and verification with per-stage byte counts, overall progress and estimated time remaining.

## Fixed

- Moving a game between libraries keeps its ignored executables and pending discoveries with it. Folder watches wait until the move finishes.
- Library scans keep the same progress bar height and accent as they update.
- Move game uses the Windows ownership default from **Settings → Storage**. You can override it for each move.
