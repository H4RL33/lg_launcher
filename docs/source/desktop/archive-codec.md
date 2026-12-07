# Game archive format and Windows filesystem checks

[Desktop source](README.md)

## `avalonia/LGLauncher.Desktop/GameArchive.cs`

Builds and verifies version 1 game archives. Version 1 starts with `loosey-archive.json`, a manifest of regular files and directories under `game/` and optionally `managed-mods/`. The manifest records the algorithm, executable path, creation, last write and last access timestamps, Windows attributes, file lengths, and SHA-256 digests. The reader detects the codec from the stream header. It checks the declared version, entry order, entry types, lengths, names, and digests before a staged folder can be published.

The archive can contain empty directories and Unicode names. Paths are relative and case-insensitive for collision detection. Extraction creates each file exclusively, flushes verified contents to disk, and restores directory metadata after its children. It checks the restored timestamps and attributes against the manifest. The installation recheck compares file digests, timestamps and attributes. It excludes last access time from its comparison because verifying a file can update that timestamp.

A single archive codec operation runs at a time on a background worker. The existing archive transaction supplies temporary paths for the compressed output and extraction directories, handles persistent recovery and publishes the result. The codec uses bounded buffers to hash, compress and verify file contents and reports progress as it reads the files.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchive.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveCompression.cs`

Writes standard PAX TAR inside an XZ or Zstandard stream. Fast, Balanced and Maximum select XZ presets 1, 6 and 9 or Zstandard levels 3, 10 and 19. The portable executable includes Lzma.Net 5.8.4.3 for XZ and SharpCompress 0.50.12 for Zstandard. Both are managed .NET codecs. The project embeds the pinned XZ package's 0BSD license and upstream notice. [Lzma.Net package](https://www.nuget.org/packages/Lzma.Net/5.8.4.3) · [Lzma.Net source](https://github.com/zcsizmadia/Lzma.Net) · [0BSD license](https://licenses.nuget.org/0BSD)

The XZ writer uses one worker, 16 MiB blocks and CRC64. The XZ reader validates the index, block boundaries and block sizes, and bounds dictionaries at 64 MiB before decoding. The Zstandard writer enables the frame checksum, and its reader limits the frame window. Verification round-tripped all effort levels and used Windows bsdtar 3.8.9 on build 26100 to list and extract both formats. The independently extracted 18 MiB payloads matched their originals by SHA-256.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveCompression.cs) · [XZ format](https://tukaani.org/xz/format.html)

## `avalonia/LGLauncher.Desktop/GameArchiveFileSystem.cs`

Checks that the Windows source can be reconstructed from the archive. Files and directories with unsupported attributes, reparse points, alternate data streams, explicit access permissions or an owner the process cannot reproduce fail preflight. Open file handles provide length, attributes and link count checks for regular files. A hard-linked file fails preflight. The error names the affected path.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveFileSystem.cs)

## `avalonia/LGLauncher.Desktop/GameArchiveTarStream.cs`

Bounds PAX extended metadata before it reaches the .NET TAR reader. Verifies header checksums, limits each extended header to 256 KiB, rejects repeated extended headers and allows the regular-file and directory records used by the archive format. Manifest lengths govern the boundary for large files whose size is carried in a PAX field.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveTarStream.cs) · [.NET TAR extraction considerations](https://github.com/dotnet/docs/blob/main/docs/standard/io/zip-tar-best-practices.md)

## `avalonia/LGLauncher.Desktop/GameArchiveVerification.cs`

Runs archive codec checks against a disposable game and managed-record directory. Exercises both codecs, a Unicode executable, empty directories, original file timestamps and attributes, collision rejection, damaged content, live-file changes, alternate data streams, hard links and traversal rejection.

[Source](../../../avalonia/LGLauncher.Desktop/GameArchiveVerification.cs)
