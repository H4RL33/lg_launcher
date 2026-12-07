# Game archives and qBittorrent transfers

## Transfers

Add **Save** to the existing WebUI connection dialog. Saving requires a successful authenticated test of the current address and credentials. Keep the password in Windows-protected storage. An older profile starts with the built-in torrent engine selected. Disable **Use qBittorrent** until a working configuration has been saved. When enabled, submit new magnets and torrent files to qBittorrent from every launcher entry point. Persist the backend, server association and torrent hash for each launcher-owned job so it can reconnect after restart. Keep status, progress, and Start, Stop and Remove available through Transfers. Changing engines applies to future submissions. Keep browser transfers on their existing path.

Add an optional category field to the connection form. Start with an empty field and suggest `Loosey Launcher` as the category name. If a name is provided, reuse the category or create it during the first submission. Keep existing category settings intact. Apply it only to new launcher-owned torrents and use explicit save paths so category-based automatic management cannot move the files out of the mapped download location. If categorization fails, surface the reason and let the user retry. Use torrent hashes to prevent duplicate submissions and to limit controls to launcher-owned jobs.

For a remote server, let the user pair a server-side download root with a Windows-accessible folder. Use the mapping for completed downloads, Open Folder and game registration. Preserve transfer status when the share is disconnected and make local file actions unavailable until the path can be reached.

Retain the original connection association for existing jobs if the user edits the default server. Pause during gameplay applies only to launcher-owned jobs. General limits that affect an entire qBittorrent server belong in its own settings. Allow the existing Remove and delete files action only after explicit confirmation and validation that the server and payload path still match the launcher-owned job.

## Storage and game actions

Storage gets an **Archive directory** folder picker, an **Algorithm** picker and an **Effort** picker. Offer **LZMA2** as the default for smaller archives and **Zstandard** for faster archival and restoration. Use standard `.tar.xz` and `.tar.zst` containers. Map **Fast**, **Balanced** and **Maximum** to XZ presets 1, 6 and 9 and Zstandard levels 3, 10 and 19. Default to Balanced. Run the codec off the UI thread with bounded memory and concurrency and show progress during compression and verification. The codec and archive version travel with the archive so a change to Storage settings never affects how an existing archive is read.

The shared game menu offers **Archive** once a directory is configured and a dedicated install folder can be identified safely. Never infer a folder from a common executable parent when doing so could capture another title or the library root. Block archiving while the title is running, its download is active, or another operation is changing its files. Use the existing dialog layout to show the source and archive location, algorithm and effort, and the managed-mod choice where relevant. Use a cancellable progress dialog and the existing operation status as appropriate.

If an install root is absent, open the existing folder picker and let the user confirm the dedicated folder containing the executable. Apply the same ownership and overlap checks to chosen and recorded roots. An active seed is still using its payload, so it must be stopped before the title can be archived.

An archived title remains in its collections and retains its artwork, metadata and history. Display its artwork in grayscale, retain normal text contrast, and use the existing Lucide archive glyph with the portrait badge styling. Apply the state across portrait and landscape cards and game details. Label the indicator **Archived** for accessibility. Offer **Unarchive** where the title would otherwise launch, and expose the same action in its game menu. Restore to the recorded original install folder. Stop with a clear conflict message if that destination has been reused.

## Managed mods

Default to **Keep managed mods**. Include the installed files and edited configuration with the game, plus the per-game installation record and rollback files the launcher needs for future management. Leave shared package caches and machine-wide dependencies in place. Resume management on restore and report a missing shared dependency through the existing mod verification flow.

**Remove managed mods** uses the current uninstall rules to restore original files and exclude launcher-managed additions. Apply those rules to staged archive inputs and keep the live game and its managed installation records recoverable until the archive has verified. Treat ambiguous ownership or a failed uninstall preflight as an error and leave the operation retryable. User-managed files outside the launcher's mod records are part of the game folder and follow the ordinary archive path.

## File safety and verification

Write a temporary archive on the destination volume. Record relative file paths, contents and the metadata needed to reconstruct the supported Windows game folder. Reject directory overlaps, unsafe paths, reparse points and destination collisions. Read the archive back and verify file contents and the game executable before publishing it and retiring the installed folder. Use staging and persistent recovery state so interruptions can preserve or recover a verified copy. Recheck that the live installation has not changed before committing the move.

Preserve regular files, directories, timestamps and attributes needed by the installation. Detect filesystem features the selected archive implementation cannot faithfully restore, including alternate data streams, hard links and non-inherited security metadata. Report the affected path and stop before retiring the source if those features cannot be preserved.

Unarchive into staging on the original games volume, validate the archive and content, and publish the restored game and any managed-mod records together. Retire the archived copy only after restoration and the library save succeed. Use fixture profiles to check both codecs, mod choices, interrupted operations, collision handling, and persistence. Exercise the qBittorrent WebUI through fixture and local-server checks, including category reuse, authentication, backend switching and restart. Verify the settings, dialogs and archived cards visually at narrow, typical and wide supported widths. Record the checks in the developer documentation and keep both changes unslated.

## Approaches considered

The prototype round-tripped a 64 MiB synthetic fixture with SHA-256 comparisons. XZ preset 6 produced 23.28 MiB in 8.44 seconds. Zstandard levels 10 and 19 produced 24.70 MiB and 24.25 MiB in 0.09 and 3.37 seconds. Gzip level 9 produced 64.02 MiB in 1.12 seconds. These measurements calibrate the effect of effort and algorithm for the fixture. Commercial game assets may already be compressed, and actual savings depend on the title.

Offer both LZMA2 and Zstandard so the user can choose the time and output size trade-off. A single Zstandard option would reduce implementation work, while a single LZMA2 option would give users fewer fast choices when moving large games. Standard TAR containers share archive structure, validation and restore behavior across the two codecs. Verify the codec packaging on the supported Windows versions instead of assuming a version of the system `tar.exe`.
