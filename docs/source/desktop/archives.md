# Game archives

[Desktop source index](README.md)

Storage sets the archive directory, algorithm and effort for future archives. LZMA2 is the default and uses XZ presets 1, 6 and 9. Zstandard uses levels 3, 10 and 19. Balanced is the default effort for either algorithm. The resulting file records its format and can be restored after changing any of these settings. [Archive codecs](archive-codec.md)

## `avalonia/LGLauncher.Desktop/Launcher.Archives.cs`

Builds the Storage settings and game archive actions using the shared preference, path picker and dialog controls. The dedicated folder must contain the executable and be separate from the profile, archive destination, other registered titles and library root. The operation checks active transfers, game sessions and mod transactions before moving files. It stages the verified archive or restored files off the UI thread, saves the updated game through the existing library store, and reconciles the transaction. Archived games retain their ID, original executable path, metadata, artwork and collections. The game details action changes to Unarchive, and portrait and landscape cards display grayscale artwork with an Archived badge.

Once confirmed, archiving and unarchiving run in the background. The Operations fly-out shows progress, estimated time remaining and cancellation. [Operations](operations.md)

If the installation has managed mods, the confirmation offers an opt-in to remove them. Keeping mods archives their profile records and rollback files alongside the game. Removing mods applies the uninstall rules to a folder copy and retains edited managed configurations through the usual mod recovery data. [Managed mod transactions](mods.md#avalonialglauncherdesktopmodsmodtransactionsarchivescs)

[Desktop archive actions](../../../avalonia/LGLauncher.Desktop/Launcher.Archives.cs) · [Storage](settings.md#avalonialglauncherdesktoplauncherstoragecs)

## `avalonia/LGLauncher.Desktop/GameArchiveFiles.cs`

Checks directory boundaries and reparse points. Copies staged inputs with timestamps and attributes, compares game and mod trees using SHA-256, and retires scratch or quarantined trees without following links.

[File helpers](../../../avalonia/LGLauncher.Desktop/GameArchiveFiles.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveTransaction.cs`

Records one pending transaction in the active profile before publishing anything. Stages archives alongside their destination and game files alongside the original install. Rechecks quarantined source files and keeps displaced files until the profile and its backup record the new state. Recovery decides whether to finish or roll back based on that saved state. Markers identify directories the transaction published. The journal records archive identity so cleanup can keep recoverable files when an archive is replaced or its drive is unavailable.

[Transaction source](../../../avalonia/LGLauncher.Desktop/GameArchiveTransaction.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Archives.Verification.cs`

The Archives-only desktop fixture uses an isolated profile and game folder. It archives and restores a game, checks persistence in both profile copies and collision handling, exercises interrupted publication recovery, and inspects grayscale card artwork and the Unarchive action. It requests widths of 730, 1230 and 1600 DIPs for Storage, Home, a collection, and Game Details, capped by the display's working area. The fixture also runs the codec round-trip checks.

[Desktop archive fixture](../../../avalonia/LGLauncher.Desktop/Launcher.Archives.Verification.cs) · [Build and test guide](../build-and-tests.md)
