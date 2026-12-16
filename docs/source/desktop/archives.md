# Game archives

[Desktop source index](README.md)

Storage sets defaults for new archives. LZMA2 uses XZ presets 1, 6 and 9, while Zstandard uses levels 3, 10 and 19. LZMA2 and Balanced are the initial defaults. The default destination can be a chosen folder or in-place storage alongside the selected game folder. Each archive uses its own codec, effort and destination, and future default changes leave existing archives alone. [Archive codecs](archive-codec.md)

## `avalonia/LGLauncher.Desktop/Launcher.Archives.cs`

Builds the Storage settings and game archive actions using the shared settings rows, preference pickers, folder picker and dialogs. Archive opens the options directly. It uses the enclosing folder of the recorded executable or the known installation root when exactly one managed mod installation matches. The options show the source folder and let users override the defaults for that job. Archive and Move pickers include saved libraries. A new external destination joins the archive libraries in the same save as the archive record. Changing the default keeps other libraries available. The game folder must contain the executable and be separate from the profile and must not contain any configured library root. It cannot contain another registered title, another archive or the chosen archive destination. In-place storage writes to the game folder's parent and displays its full path in the disabled destination chooser without changing the row height. The operation checks active transfers, game sessions and mod transactions before moving files. Archive creation validates the source during its initial scan. Operations that stage managed mod changes validate the installation before staging begins. It stages the verified archive or restored files off the UI thread, saves the updated game through the existing library store, and reconciles the transaction. Archived games retain their ID, original executable path, metadata, artwork and collections. Their game details action is Restore, and portrait and landscape cards display grayscale artwork with an Archived badge.

The Archive and Restore actions run in the background and report progress, estimated time remaining and cancellation in Operations. A completed archive or restore refreshes the sidebar from any page. The game moves between Library and Archived while retaining its Home tile and collection membership. Bound game icons switch between colour and grayscale when the saved archive state changes. New library records store the selected codec and original game size. Restore checks the detected codec against that record. For older archives it detects the format from the file header. [Operations](operations.md)

**Archived games** is a separate Storage section between **Game archives** and **Artwork**. Rows use the same game icon and title layout as Managed installations. Each row shows its original and compressed sizes, matching icon buttons for Move and Restore, and a game-specific tooltip for each. Restore retains its accent fill. Move selects a directory with the file picker, copies the archive without changing the source, flushes and compares SHA-256 checksums, then updates both library copies before removing the old file. Recovery of a committed move rechecks the destination against the recorded SHA-256 before retiring the original. It rejects name collisions and can resume cleanup through archive recovery.

**Compression memory budget** sets the default for new archives. Choose a preset, enter a custom value in MiB, or select **Use system memory** in Storage or the Archive dialog. Custom values warn when the current memory estimate would leave less than 4 GiB available. System memory mode sizes the pool from available Windows memory with a 4 GiB reserve. While compressing, a busy pool can add workers as more memory becomes available. The codec and effort determine how many compression workers fit. Verification and Restore decode independent frames concurrently within their memory budget. Restore uses the global budget from Storage. The Operations row reports checking, compression, and verification separately. During compression it displays processed MiB and advances the progress bar with each frame written, including changes under one percentage point.

On Windows, **Use my Windows account as owner on restore** in Storage sets the initial choice for new archives. It starts off and the Archive dialog can override it for each game. Opting in leaves the live installation untouched while the archive is written, preserves supported access rules, and uses the restore process's Windows owner for the new files. Restore repeats the choice stored with that archive before extracting. The option applies to game files, while managed mod records follow their existing ownership rules.

If the installation has managed mods, the confirmation offers an opt-in to remove them. Keeping mods archives their profile records and rollback files alongside the game. Removing mods applies the uninstall rules to a folder copy and retains edited managed configurations through the usual mod recovery data. [Managed mod transactions](mods.md#avalonialglauncherdesktopmodsmodtransactionsarchivescs)

**Pause archives during gameplay** starts off. Turn it on in Storage to pause Archive and Restore when a game launched from Loosey Launcher is running. Work can finish its current block before it pauses. Jobs begun during gameplay wait before creating their staging files. The last game exit or turning the setting off resumes the operation automatically. Cancel stays available, and a library commit already in progress runs to completion.

Framed archives run compression and decompression in temporary worker processes. When the codec phase finishes or pauses, the workers exit and Windows releases their memory. The launcher retains the archive transaction and its verification state. Older single-stream formats remain readable.

[Desktop archive actions](../../../avalonia/LGLauncher.Desktop/Launcher.Archives.cs) · [Storage](settings.md#avalonialglauncherdesktoplauncherstoragecs)

## `avalonia/LGLauncher.Desktop/GameArchiveFiles.cs`

Checks directory boundaries and reparse points. Copies staged inputs with timestamps, attributes, supported Windows access permissions and Windows download markers. Compares game and mod trees using SHA-256 and retires scratch or quarantined trees without following links. Fingerprints include explicit permissions and download markers so a change to either can trigger recovery. Staging copies and fingerprints check for a gameplay pause between files and between chunks of a large file.

[File helpers](../../../avalonia/LGLauncher.Desktop/GameArchiveFiles.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveTransaction.cs`

Records one pending transaction in the active profile before publishing anything. Stages archives alongside their destination and game files alongside the original install. Rechecks quarantined source files and keeps displaced files until the profile and its backup record the new state. Recovery decides whether to finish or roll back based on that saved state. Markers identify directories the transaction published. The journal records archive identity and the final archive metadata so recovery can compare it with the saved profile and keep recoverable files when an archive is replaced or its drive is unavailable.

[Transaction source](../../../avalonia/LGLauncher.Desktop/GameArchiveTransaction.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Archives.Verification.cs`

The Archives-only desktop fixture uses an isolated profile and game folder. It changes the per-game defaults, archives alongside the installation, checks both profile copies, and restores from Storage. It verifies that the title moves between Library and Archived, and that selecting its Archived row opens the game page. It checks legacy size lookup, collision and codec mismatch handling, cancellation, and interrupted publication recovery. It also inspects grayscale card artwork and the Restore action. It scrolls to the Home Library before checking the archived badge on the virtualized portrait. It requests widths of 730, 1230 and 1600 DIPs for the options dialog, Storage, Home, a collection, and Game Details, capped by the display's working area. The fixture also runs the codec round-trip checks.

[Desktop archive fixture](../../../avalonia/LGLauncher.Desktop/Launcher.Archives.Verification.cs) · [Build and test guide](../build-and-tests.md)

The fixture also verifies that Storage saves the ownership default, an individual archive can override it, and changing it leaves existing archives governed by their recorded choice.

On Windows, the fixture archives an executable carrying a Windows download marker and checks its exact bytes after Restore from Storage.

## `avalonia/LGLauncher.Desktop/Launcher.ArchivePause.Verification.cs`

Uses the Archives-only desktop fixture to check the saved default-off preference, pausing while two games are running, resuming when the preference is disabled or the last game closes, and canceling a paused Restore without changing the archive. Also verifies pausing a large staging copy and canceling a staging fingerprint between chunks. Captures the Storage setting and paused Operations row at the supported test widths. [Desktop pause fixture](../../../avalonia/LGLauncher.Desktop/Launcher.ArchivePause.Verification.cs)
