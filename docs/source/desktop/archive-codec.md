# Game archive format and Windows filesystem checks

[Desktop source](README.md)

## `avalonia/LGLauncher.Desktop/GameArchive.cs`

Builds and verifies the TAR payload used by both single-stream and framed game archives. The payload starts with `loosey-archive.json`, a manifest of regular files and directories under `game/` and optionally `managed-mods/`. Version 1 records the algorithm, executable path, creation, last write and last access timestamps, Windows attributes, file lengths, and SHA-256 digests. Version 2 adds an optional `AccessControl` field on files and directories with supported explicit or protected Windows permissions. Version 3 adds `ZoneIdentifier`, the exact Windows download marker encoded as Base64. A missing field means the stream is absent. An empty string represents an existing zero-length stream. Creation uses the oldest version that can represent the source. Creation writes the serialised manifest to a temporary file so the writer does not retain a serialized copy in memory across a gameplay pause. The reader detects the codec from the stream header and checks the declared version, entry order, entry types, lengths, names, and digests before a staged folder can be published.

The archive can contain empty directories and Unicode names. Paths are relative and case-insensitive for collision detection. Extraction creates each file exclusively, flushes verified contents to disk, and restores directory metadata after its children. It creates and reads back any recorded marker before restoring timestamps and attributes. Restore checks one metadata snapshot and retries a changed directory access time once in case of concurrent enumeration. All timestamps and attributes still have to match. A destination that cannot preserve the marker fails during staging. The installation recheck compares file digests, access permissions, download markers, timestamps and attributes. It excludes last access time from its comparison because verifying a file can update that timestamp.

Before creating staging files, Restore verifies the SHA-256 of the Windows metadata against the saved `AccessControlDigest` field. The digest binds each canonical ACL descriptor and download marker to its exact manifest path and file or directory type in manifest order. The version 2 digest encoding is unchanged, and version 1 archives have no metadata digest. Restore applies permissions from parents to children after verifying every entry and the archive trailer.

A single archive transaction runs at a time. Its hashing and verification phases report bytes checked. Compression reports completed frames as they are written. Creation returns the verified manifest and staged archive identity so the quarantined source can be hashed against the same manifest without a second archive decode. The archive transaction supplies the temporary paths and publishes the verified result.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchive.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveCompression.cs`

Compresses the PAX TAR payload with XZ or Zstandard and selects the reader from the file header. New archive jobs pass a gameplay checkpoint and write the Loosey Launcher frame container. The reader also accepts the original plain XZ and Zstandard streams. Fast, Balanced and Maximum select XZ presets 1, 6 and 9 or Zstandard levels 3, 10 and 19. The portable executable includes Lzma.Net 5.8.4.3 for XZ and SharpCompress 0.50.12 for Zstandard. Both are managed .NET codecs. The project embeds the pinned XZ package's 0BSD license and upstream notice. [Lzma.Net package](https://www.nuget.org/packages/Lzma.Net/5.8.4.3) · [Lzma.Net source](https://github.com/zcsizmadia/Lzma.Net) · [0BSD license](https://licenses.nuget.org/0BSD)

Each XZ frame uses one encoder with 16 MiB blocks and CRC64. The XZ reader validates the index, block boundaries and block sizes, and bounds dictionaries at 64 MiB before decoding. Zstandard enables the frame checksum and limits the frame window. The scheduler uses the budget, codec, effort and logical processors to size the pool, leaving one logical processor available when possible. The default is 2 GiB. System memory mode uses the smaller of currently available physical memory and available commit, less 4 GiB, when a pool starts or resumes. While every slot is busy, the writer can add one worker at a frame boundary once per second when the latest estimate covers the existing workers' unused allowances and one new worker above the reserve.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveCompression.cs) · [XZ format](https://tukaani.org/xz/format.html)

## `avalonia/LGLauncher.Desktop/CheckpointGameArchiveStream.cs`

Stores new `.looseyarchive` files as a sequence of independent XZ or Zstandard frames. After the eight-byte `LooseyA1` magic, one byte identifies XZ (1) or Zstandard (2). Each frame starts with three little-endian 32-bit fields containing the expanded length, compressed length, and CRC-32 of the compressed bytes. An all-zero header ends the container. XZ frames expand to at most 16 MiB and Zstandard frames to at most 32 MiB. The reader verifies frame bounds and checksums before decoding and rejects premature endings, inconsistent sizes, and data after the terminator.

The writer starts workers at the beginning of compression based on the estimated number of frames and configured budget. A single bounded frame buffer combines TAR writes before sending a frame through each worker's pipe. Workers compress independently and the writer writes completed frames in TAR order. It seals a partial frame, flushes pending frames, and releases the workers and staging buffer before waiting for gameplay. The reader closes any live decoder and retains the file position of the verified frame and its decoded cursor. The existing transaction owns the staged archive and recovered files.

[Source](../../../avalonia/LGLauncher.Desktop/CheckpointGameArchiveStream.cs)

## `avalonia/LGLauncher.Desktop/ParallelArchiveFrameReader.cs`

Decodes independent framed archive blocks concurrently during Restore and full archive verification. The launcher walks the bounded headers and streams frame payloads by file offset from the same open handle into worker processes. Each worker validates the compressed checksum, applies the codec limits, and verifies the expanded length before writing bytes to its output pipe. The queue delivers frames to the TAR reader in order, where manifest and SHA-256 checks still apply. The reader allows 192 MiB per slot for frame buffers and codec memory and leaves one logical processor free when possible. Archive verification uses the selected budget and Restore uses the default budget from Storage. System memory mode reserves 4 GiB when sizing the decode pool. A one-slot budget runs one isolated worker. Metadata-only reads and older single-stream archives use the sequential reader.

At a pause, the reader cancels the pending writes, stops the workers, and retains the next frame header and its consumed byte count. It validates that frame again after resuming and skips the bytes already delivered. End-of-stream and disposal join outstanding work and reap the workers before the owning file stream closes its handle.

[Source](../../../avalonia/LGLauncher.Desktop/ParallelArchiveFrameReader.cs) · [Positional file reads](https://learn.microsoft.com/en-us/dotnet/api/system.io.randomaccess?view=net-10.0)

## `avalonia/LGLauncher.Desktop/ArchiveCodecWorker.cs`

Runs compression or decompression in launcher child processes with redirected binary pipes. Compression requests carry a raw length and return a compressed length and payload. Decode requests carry the raw length, compressed length, and checksum. Each decode worker reuses bounded frame buffers and returns the validated raw length and bytes. A managed heap limit reserves part of each worker's allowance for runtime overhead. To estimate the unused compression allowance, the writer credits the smaller of the worker's working set and private commit. If counters are unavailable, it reserves the full allowance. Worker exit releases their managed heap and native codec allocations after the operation, including on pause and cancellation. The launcher manages the recovery journal and validates the archive's manifest and file hashes. Launcher memory and filesystem cache are separate from the codec budget.

[Source](../../../avalonia/LGLauncher.Desktop/ArchiveCodecWorker.cs) · [XZ memory usage](https://tukaani.org/xz/man/xz.1.html) · [Zstandard memory estimation](https://facebook.github.io/zstd/doc/api_manual_latest.html#Chapter9)

## `avalonia/LGLauncher.Desktop/ResumableGameArchiveStream.cs`

Restarts an archive decoder at a previously returned byte count. XZ seeks through its existing index. Zstandard replays with a bounded buffer and checks for another pause during replay. The original Zstandard format replays from the beginning of the archive. The framed format replays within the active frame.

[Source](../../../avalonia/LGLauncher.Desktop/ResumableGameArchiveStream.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveFileSystem.cs`

Checks that the Windows source can be reconstructed from the archive. It reads `Zone.Identifier` streams on files and directories up to 64 KiB each. The source scan, handle checks, staging copies and snapshots omit only the Windows pinned preference (524288) from attribute comparisons and storage. The fixture checks that a pinned regular file remains valid while the reparse flag survives filtering. Other named data streams, unsupported attributes, reparse points and unsupported permissions fail preflight. By default, Windows owners that the process cannot reproduce also fail preflight. The per-archive owner option permits those owners only inside the selected game tree and leaves existing source ownership untouched. Restored entries receive the normal Windows owner for the restoring account. Supported explicit permissions are captured for the manifest. Open file handles provide length, attributes and link count checks for regular files. A hard-linked file fails preflight. The error names the affected path.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveFileSystem.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveAccessControl.cs`

Captures ordinary explicit allow rules and the protection flag from Windows discretionary access-control lists, including inheritable rules and generic file rights. Stores canonical, base64-encoded descriptors bounded to 16 KiB per path. Inherited entries follow the restored parent. Explicit deny rules, nonstandard entries, and protected ACLs that would prevent the account from maintaining the file or its directory tree fail preflight. The descriptor carries no owner, group or audit rules.

Restore combines the recorded explicit ACL with the staged object's inherited rules when inheritance is enabled. It verifies the applied explicit ACL and protection flag. Archive extraction calls this after content verification and only on newly created staging paths. Local game and managed-mod copies also use it to preserve permissions while data is being prepared for archiving.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveAccessControl.cs) · [Windows inheritance](https://learn.microsoft.com/en-us/windows/win32/secauthz/automatic-propagation-of-inheritable-aces)

## `avalonia/LGLauncher.Desktop/GameArchiveTarStream.cs`

Bounds PAX extended metadata before it reaches the .NET TAR reader. Verifies header checksums, limits each extended header to 256 KiB, rejects repeated extended headers and allows the regular-file and directory records used by the archive format. Manifest lengths govern the boundary for large files whose size is carried in a PAX field.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveTarStream.cs) · [.NET TAR extraction considerations](https://github.com/dotnet/docs/blob/main/docs/standard/io/zip-tar-best-practices.md)

## `avalonia/LGLauncher.Desktop/GameArchiveVerification.cs`

Runs archive codec checks against a disposable game and managed-record directory. The file-backed parallel fixture checks worker limits, pause and resume in the middle of a frame, cancellation, ordered output, and rejection of corrupt read-ahead data. Exercises both codecs, framed writes and reads across gameplay pauses, legacy reads after codec release, compressed corruption, truncated and trailing frame data, a Unicode executable, empty directories, original file timestamps and attributes, collision rejection, damaged content, live-file changes, alternate data streams, hard links and traversal rejection. The Windows ACL fixture checks protected and inheritable directory permissions, a generic Creator Owner rule, explicit file permissions, staging copies, manifest digest checks, and a corrupt payload that fails before its ACL can be applied. A synthetic owner descriptor checks the opt-in policy under any Windows account, and privileged test accounts can also exercise assigning a different owner on a disposable source file.

The Windows download marker fixture checks exact byte restoration on files and directories with both codecs, rejection without the saved metadata digest, detection of a marker edited during source hashing, and marker preservation and comparison in staging copies. Other named streams remain covered by the preflight rejection fixture.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveVerification.cs)
