# Game artwork and metadata providers

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.Artwork.cs`

Owns the artwork lifecycle in the main window. It selects custom or Steam backdrops, decodes and samples images off the UI thread, calculates framing, and maps a sampled bitmap onto the title, sidebar, status, and search glass. It also owns artwork drag/zoom editing and pointer parallax, card/header caching, and icon loading for the Library and Archived sidebar lists, including the Windows executable icon fallback. Game cards prefer their saved custom portrait and fall back to the Steam portrait and header.

Light palettes darken the accent indicator for contrast. The sampled accent also updates the volume slider thumb, fill and remaining rail. The desktop decoder checks source dimensions before rasterising artwork. It accepts up to 16,384 pixels per side and 40 megapixels in total. Each view also limits both decoded dimensions. Card portraits keep their 2:3 resolution within 420 × 630 pixels. The same source limits apply during import, backdrop sampling, and validation of downloaded Steam artwork. Steam downloads require a successful Skia decode before they replace a cache entry. The renderer can retry unreadable cached artwork when fetching is available.

Recently played bounds decoded landscape art to 640 × 360 pixels and logos to 320 × 152 pixels. Cards try custom backdrops, cached Steam detail backdrops, standard Steam Library Heroes cached under `artwork/shelf-backdrops/`, and Steam store headers. On a cold cache, Home requests the standard Hero asset. Game details manage the high-resolution cache separately.

Steam card artwork requests are shared by App ID and image type. The launcher's background token controls the download and decode, so gameplay and shutdown can still pause artwork work. Leaving Game Details cancels that view's wait and lets cards awaiting the same header receive the result.

The card cache retains the last 32 decoded sources used by the game and collection cards. This keeps prepared artwork available when Home scrolls a virtualized row out of view and recreates it later. The cache releases the strong reference when an entry ages out or its Steam artwork is invalidated. Archived and download cards apply a prepared image directly when it is already cached. Decode, grayscale and blur work for new images still run off the UI thread.

Archived game backdrops and logos render in grayscale. The flat bitmap and depth texture share the same dimmed grayscale conversion. Accent sampling uses the original backdrop colours so the game retains its artwork-based accent. Move Artwork resets the Game Details scroll position and hides the friend panels until framing ends. The editor still pans and zooms within the artwork viewport. [Game Details social layout](social.md#avalonialglauncherdesktoplaunchersocialgamedetailscs)

Modded tiles show a white wrench on a small bordered surface above the artwork. The shared `GameCard` template draws the indicator independently of the artwork crop or colour.

Download tiles pair the cached portrait or header with a grayscale copy. With blur enabled, the launcher softens the copy once during preparation at the saved strength. Successful changes to either blur setting replace the prepared portrait cache. The tile samples the original art for the progress bar accent. Sidebar icons use the same colour reveal and archived icons stay grayscale. Library rows and the shared settings game details prefer a custom icon when available. Saving or clearing it refreshes existing bindings, and an unreadable override uses the automatic fallback. Steam-matched games can load a square Valve app icon before an executable is available. The launcher fetches missing icons by App ID through Steam store asset metadata and falls back to the game's Steam Community header icon. [Steam icon downloads](../core.md#srcsteamcatalogcs)

The artwork sample supplies an optional accent alongside framing and glass. On Game Details the main window applies it to the accent and selection resources when the preference is enabled. A game-to-game switch holds the previous palette until the next artwork supplies an accent or its load finishes without one. The configured default accent applies everywhere else and returns immediately when leaving Game Details. The built-in blue, custom and artwork accents tint input focus and enabled switches. Without a custom or artwork accent, selection uses the active colourway's selection colour. The switch knob and track adapt to each palette and use paired contrast colours in each interactive state.

When motion is enabled, an artwork-to-artwork palette change uses the artwork fade's duration and easing. On every animation frame, the launcher updates the text and icon contrast against that frame's fill. An interrupted transition starts from the displayed colour, and reduced motion applies the target palette immediately.

The per-game accent selected in Edit game takes precedence over the detected artwork colour and remains active when artwork accents are turned off. Reset uses the artwork preference and the launcher default as a fallback. In the artwork context menu, **More** follows a separator and opens the shared game actions in a nested popup.

- **Depends on** the main window artwork and search hosts, `ArtworkFraming`, profile framing and custom artwork paths, `SteamCatalog` downloads, Avalonia bitmap APIs and SkiaSharp, `WindowsDesktop`, and the shared frosted menu and artwork toolbar components.
- **Used by** the main window, navigation, settings, game and collection cards, logo decoding, Steam refresh, and artwork smoke checks. The main window disposes images at shutdown, and artwork requests recheck cancellation and target state before applying results.

[Artwork source](../../../avalonia/LGLauncher.Desktop/Launcher.Artwork.cs) · [Application shell](app.md)

## `avalonia/LGLauncher.Desktop/Launcher.Artwork.Depth.cs`

Prepares the model on opt-in and queues analysis for the visible Game Details artwork. It follows Interactive Artwork Shift, Reduce Motion, and the hardware rendering preference. It cancels work when the artwork changes, a game starts, or the window closes. Regular artwork shift stays available while a map is pending or if GPU inference fails. When a map arrives, the artwork keeps the current host transform and eases in the depth difference over 145 ms.

[Depth lifetime](../../../avalonia/LGLauncher.Desktop/Launcher.Artwork.Depth.cs)

## `avalonia/LGLauncher.Desktop/ArtworkDepth.cs`

Downloads the pinned 49.6 MB Depth Anything V2 Small ONNX model on opt-in and verifies the size and SHA-256 before publishing it. ONNX Runtime uses DirectML with fixed dimensions for the current backdrop and CPU inference fallback disabled. The input keeps the artwork's aspect ratio to within a model patch. It uses up to 518 pixels on the short edge and 1022 on the long edge. A 16:9 backdrop uses 924 × 518.

The profile's `artwork/depth/` directory holds the model and full-image depth maps keyed by the SHA-256 of the original bytes under a versioned cache path. The same key survives restarts and is shared by identical images. Live maps have no count limit. Map hits skip inference and work without opening the model. Cropping and zooming reuse the same map. Artwork optimisation can save disk space independently. Archived titles use the original colour input for inference and convert only the display buffer after the map is ready.

[Inference and cache](../../../avalonia/LGLauncher.Desktop/ArtworkDepth.cs) · [Pinned model](https://huggingface.co/onnx-community/depth-anything-v2-small/blob/709283e53fbd1183571e606f5cb37beae681336d/onnx/model_fp16.onnx) · [Depth Anything V2 license](https://github.com/DepthAnything/Depth-Anything-V2#license)

## `avalonia/LGLauncher.Desktop/ArtworkDepthFrame.cs`

On the background loader, resize the cached map to the decoded artwork dimensions and use the original colours to align steep depth transitions before applying archived grayscale. With Background Reconstruction off, a horizontal and vertical pass limits the depth drop away from near objects to seven byte values per artwork pixel. This lets the adjacent background move with fine outlines and gradually restores relative motion. Only the in-memory texture changes. The model, saved maps and cache keys stay the same.

The audio visualiser applies a luminance mask to the final colour from flat or parallax artwork before the detail shades and controls. It preserves alpha, leaves luma through 0.55 unchanged and smoothly reaches full effect at 0.85. Flat artwork uses a single Skia copy while the effect is active. Replacing the picture, installing depth or stopping the visualiser releases that copy.

Uses a Skia shader to sample the display artwork and depth map with the same crop. The host supplies the same eased scale and translation as flat artwork. The shader offsets distant pixels against that translation by up to 80%. It searches front to back at one eighth of the travel per step. It looks up to twice the travel ahead (16 steps total) to ease the displacement near receding edges when the artwork is scaled down. This avoids reflecting foreground details into gaps, though straight background lines can still bend near silhouettes. The shader draws on the GPU compositor and uses a flat artwork draw on a software surface. Pending draw operations own their shader references so the window can release the frame on navigation.

With Background Reconstruction enabled, the frame builds [two layers](#avalonialglauncherdesktopartworkdepthlayerscs) from the same refined map. The frame owns the additional background texture and the draw operation holds its shader reference. The optional path shares the existing cancellation, archived colours, flat fallback and map cache.

[Depth renderer](../../../avalonia/LGLauncher.Desktop/ArtworkDepthFrame.cs)

## `avalonia/LGLauncher.Desktop/ArtworkDepthLayers.cs`

Builds foreground coverage and separate depth fields for the [parallax frame](#avalonialglauncherdesktopartworkdepthframecs). A split at 110 of 255 identifies near and far regions. The foreground initially expands by seven pixels. In a narrow band at steep depth changes, four alternating sweeps propagate depth from nearby regions along paths of similar colour. A penalty on background spread protects thin details. This uses original colours before any archived grayscale conversion.

The visible outline stays separate from a two-pixel margin that keeps mixed edge colours out of the background fill. Four-connected rings extend the depth of each layer up to 24 pixels across the boundary. The background fill also averages completed diagonal neighbours to reduce streaks. The shader samples the visible outline with linear filtering and caps relative travel at small display sizes to stay inside the fill. The original artwork is unchanged at rest.

After the neighbour fill, [texture matching](#avalonialglauncherdesktopartworktexturefillcs) improves repeated patterns. The [layer cache](#avalonialglauncherdesktopartworkdepthcachecs) skips both stages on a hit. Thin details and textured backgrounds can still show seams because the hidden colour is estimated.

[Layer preparation and shader](../../../avalonia/LGLauncher.Desktop/ArtworkDepthLayers.cs)

## `avalonia/LGLauncher.Desktop/ArtworkTextureFill.cs`

[Texture matching](../../../avalonia/LGLauncher.Desktop/ArtworkTextureFill.cs) runs during layer preparation on a cache miss. Up to three CPU workers search a six-pixel grid along the silhouette for patches with similar visible background. Overlapping matches vote on colour within the existing fill radius. Low contrast, insufficient evidence, poor scores and transparency leave the original neighbour fill in place. The shader and model stay unchanged.

## `avalonia/LGLauncher.Desktop/ArtworkDepthCache.cs`

[Layer cache](../../../avalonia/LGLauncher.Desktop/ArtworkDepthCache.cs) stores a versioned `.layers` file beside each reconstructed `.depth` map in `artwork/depth/maps-v1/`. The source SHA-256 names both files. A compressed payload contains the coverage and depth channels plus the bytewise XOR between the background and decoded artwork. Reads validate the version, dimensions, map hash, compressed size and payload checksum before using fixed-size output buffers. A miss rebuilds only the layers if the map is available. Temporary writes are published by replacement. A read-only cache can still display a generated frame.

The frame uses the colour cache for both archived and active games, applying grayscale after loading. Switching reconstruction off bypasses the cache. [Asset cleanup](#avalonialglauncherdesktopgameassetcleanupcs) retires a background when its last artwork reference disappears. Bump the format version if layer generation changes.

## `avalonia/LGLauncher.Desktop/GameAssetCleanup.cs`

[Asset cleanup](../../../avalonia/LGLauncher.Desktop/GameAssetCleanup.cs) snapshots managed custom images and theme music at startup. Successful saves add committed imports. Staged imports and original files outside the managed folders are excluded. Removal checks every game, including archived games, and the recovery copy before deleting an unused import. A subsequent save rotates the backup and triggers another check. Inaccessible files can be retried on restart.

The background worker pauses during gameplay. It uses the optimizer's Steam publication lock to retire obsolete numeric downloads and their receipts, preserving fresh community downloads for the session. It checks full SHA-256 filenames in `depth/maps-v1` against custom backdrops, Steam backdrops and fallback headers. A size and modification time cache avoids repeated hashing within a session. Only the current library protects regenerable maps and reconstructed layers. The shared model stays installed. The worker skips reparse points and leaves unknown filenames alone.

## `avalonia/LGLauncher.Desktop/ArtworkOptimizer.cs`

Processes numeric Steam cache entries with the desktop decoder's pixel limits. Each cache folder has its own format, quality and maximum dimensions. JPEG at quality 84 and Balanced sizing are the defaults except for lossless PNG logos. PNG ignores quality. JPEG skips transparent images. WebP and AVIF support transparency. The optimizer maintains aspect ratio and never enlarges images.

| Image | Smallest | Balanced | Largest |
| --- | --- | --- | --- |
| Backdrop | 1280 × 720 | 1920 × 1080 | 3840 × 2160 |
| Portrait | 300 × 450 | 600 × 900 | 1200 × 1800 |
| Logo | 400 × 192 | 800 × 384 | 1600 × 768 |
| Icon | 128 × 128 | 256 × 256 | 512 × 512 |
| Recently played | 320 × 180 | 640 × 360 | 1280 × 720 |
| Store header | 460 × 215 | 920 × 430 | 1840 × 860 |

Steam cache filenames remain stable. Skia decodes PNG, JPEG and WebP by content. The bundled Magick.NET codec encodes AVIF and decodes it through a bounded in-memory PNG for display, validation, sampling and depth generation. Animated, rotated or unsupported input stays intact. Imported media and Steam's own installation cache are outside the eligible directories.

The worker decodes each smaller staged candidate before atomically replacing the original. A receipt in the profile's `artwork-optimization` folder records the original length and the stored length and modification time before replacement. Receipts include the encoding settings. A new pass skips matching files, treats legacy receipts as default settings and preserves the original size when reprocessing a smaller copy. Savings include only receipts matching current files. Percentage reduction divides the bytes saved by the total original bytes for those processed files, including entries where conversion saved no space.

Storage's delete action removes matching entries that saved bytes and their receipts under the shared Steam artwork publication lock. A file replaced by a fresh download, an image processed without savings, and a custom import are preserved. Entries that fail to delete can be retried.

[Optimizer source](../../../avalonia/LGLauncher.Desktop/ArtworkOptimizer.cs) · [Storage settings](settings.md#avalonialglauncherdesktoplauncherstoragecs)

## `avalonia/LGLauncher.Desktop/ArtworkAccent.cs`

Scores neighbouring hues in the existing downsampled artwork, weighting visible coloured pixels and ignoring mostly transparent and low-chroma pixels. The window uses the same contrast helpers for artwork and custom accent fills. It chooses the higher-contrast black or white for text and icons on the fill and uses a brighter accent for text drawn directly on dark surfaces. [Contrast ratio](https://www.w3.org/WAI/WCAG22/Understanding/contrast-minimum.html)

[Accent source](../../../avalonia/LGLauncher.Desktop/ArtworkAccent.cs)

## `avalonia/LGLauncher.Desktop/Launcher.GameLogos.cs`

Shows the custom or Steam logo in place of the game title when enabled and available. It tries the custom file first, then the launcher cache and local Windows Steam cache before fetching. The Steam catalogue resolves versioned logo filenames even during the initial download. An unreadable launcher-cached logo can be replaced if the fetch succeeds. It uses a bounded cache for recently used Steam logos and retains an accessible title fallback. It discards decoded images for games that are no longer selected.

- **Depends on** the game's Steam ID and logo preference, `SteamCatalog`, the artwork bitmap decoder, the Windows Steam install location lookup, and `GameLogo` and `GameTitle` in the main window.
- **Used by** game detail rendering and window cleanup, Recently played logo loading, `Launcher.SteamRefresh.cs` for refreshed logos, and `Launcher.Verification.GameMetadata.cs`.

[Game logo source](../../../avalonia/LGLauncher.Desktop/Launcher.GameLogos.cs)

## `avalonia/LGLauncher.Desktop/Launcher.GameMedia.cs`

Builds the Manage metadata dialog. It uses the internal file picker for local backdrop, portrait, logo, and game icon images and for MP3, Ogg Vorbis, Opus, or WAV theme music. It recommends 1920 × 1080 px for backdrops, 600 × 900 px for portraits, a wide transparent PNG for logos, and a 256 × 256 px transparent PNG for icons. The icon field accepts ICO as well as PNG, JPEG, and BMP. Each field displays the saved original basename and can clear its override and restore its automatic fallback. Imports stage and validate media off the UI thread, save asset IDs and names together, and remove new copies if the operation is cancelled or fails. Backdrop changes reset artwork framing. Earlier overrides without a saved basename show “Custom file”. The current recovery backup protects replaced imports until its next rotation.

Artwork imports use the same dimension limits as the desktop artwork decoder and report validation errors in the dialog.

When RAWG applies to the game, Find on RAWG offers a title search. The current or staged match includes a RAWG link. The selected match is staged with the media choices. Save changes commits it with the other edits and restores the previous match if the write fails.

The four image fields also offer on-demand SteamGridDB browsing. Choosing a result stages its address and attribution in the dialog. Saving downloads the complete image into the same launcher-managed artwork store as a local import and validates it before committing the metadata. Cancelling the dialog discards the pending choices.

The theme music field also offers **Use audio URL** on Windows. It stages a single HTTP(S) address until **Save changes** downloads and encodes it. A successful import stores the new Opus asset and a source-host label. Cancelling or failing the import keeps the existing media.

Below the four image fields, **Recently played logo position** adjusts that game's logo within its landscape card. The scale runs from 0 at the top through 50 at the centre to 100 at the bottom. The setting saves with the media overrides, and existing profiles use the centre.

The game title sits at the right of the dialog heading and shows the full name on hover. Image recommendations are centred vertically beside their field labels when there is room on the same line.

- **Depends on** — `MediaFileField`, the modal and storage helpers, `LibraryStore`, the bitmap decoder, `ThemeAudioImport`, `ThemeAudioUrlImport`, and `ThemeMusicPlayer` for audio validation.
- **Used by** — The game context menu and the Edit game footer. Desktop smoke exercises the nested modal and import transaction.

[Game media source](../../../avalonia/LGLauncher.Desktop/Launcher.GameMedia.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Rawg.cs`

Storage → Game metadata validates a personal key against RAWG before storing a Windows DPAPI blob. The desktop disables cookies and redirects. Key entry is masked, errors omit credentials and request URLs, and `RawgLink` provides a browser link in About and alongside RAWG metadata on game details, in editors, in search results within Find on RAWG, and on community pages using a local RAWG release date. Removing the key resets the default to Steam. An absent, unreadable or rejected key disables the source selector. Cached matches remain in the profile.

The automatic queue retries timeouts, transport failures and HTTP 5xx responses after two and ten seconds. Detail retries keep a successful title lookup. Cancellation stops pending retries. Bad requests, missing games, unprocessable titles and malformed records skip that title for the current source session. Other failures show a credential-free message. The refresh icon next to Configure uses the Home RSS button style. Its Retry RAWG action resumes the queue with the saved key, except when RAWG has rejected the key and requires configuration.

For non-Steam matches, the queue and manual picker load details by RAWG ID. Cached matches from older profiles can fetch missing details without searching by title again.

The background queue follows the startup and gameplay fetch gates. It prioritises the selected game, searches by title, skips valid cache entries, deduplicates attempts within the session and spaces requests by at least half a second. Changing the key or source cancels outstanding work. HTTP failures stop the pass. A new session or a configuration change permits retry. The manual picker lets the user compare names and release dates, then select a result for Manage metadata.

- **Depends on** [RawgClient](../core.md#srcrawgclientcs), WindowsProtectedSecret, the shared key reader, preference picker, dialogs and library persistence.
- **Used by** Storage, Manage metadata, the launcher metadata queue and the RAWG fixture.

[Source](../../../avalonia/LGLauncher.Desktop/Launcher.Rawg.cs) · [Verification](verification.md)

## `avalonia/LGLauncher.Desktop/Launcher.SteamGridDb.cs`

Provides the Storage → Artwork key setup and the nested SteamGridDB picker. The launcher protects a user-supplied key with Windows DPAPI before saving it to the profile. The picker opens directly by Steam App ID when available. An editable title field shows debounced, fuzzy-ranked suggestions in the launcher's animated dropdown. An exact title automatically loads its artwork. A longer misspelling with no results retries a shorter prefix and applies the same fuzzy ranking.

The responsive grid shows up to four columns, typically three in narrower launcher windows, with fewer only where space requires it. Game icons use square preview tiles where the viewport allows and retain their proportions in shorter windows. The grid starts with the highest-scoring artwork selected. The standard animated picker can sort by score or image area. Each page holds up to twelve thumbnails, with at most four image loads at a time. Changing pages or closing the picker cancels and releases the previous thumbnail work.

[Picker and key setup source](../../../avalonia/LGLauncher.Desktop/Launcher.SteamGridDb.cs) · [SteamGridDB client](../core.md#srcsteamgriddbclientcs)

## `avalonia/LGLauncher.Desktop/Launcher.ThemeMusic.cs`

Tracks the active game details and plays the profile's uploaded audio when Theme music is enabled. For a Steam-matched game without playable custom audio, it searches the local Steam libraries' `steamapps/music` folders after normalising and deduplicating the registered library paths. It plays a track only when exactly one MP3 or WAV filename matches a recognised theme name in an album named for the game. Steam supplies downloadable albums whose availability and filenames vary by game. [Steam soundtrack documentation](https://partner.steamgames.com/doc/store/application/soundtrackapp)

When the user switches games, the outgoing theme fades out and the incoming theme waits for the configured start delay and the outgoing fade. Choosing another game cancels the pending start or lookup. Playback continues while the visible details page loses focus. A tracked game launch, leaving Game Details, minimising, hiding to the tray, or turning off theme music fades the current theme. Closing releases it immediately. Start delay and both fade times are configurable in Library → Audio.

- **Depends on** the saved preference and media filename, the Windows Steam installation path, and `ThemeMusicPlayer`.
- **Used by** main-window rendering and lifetime events, the Library settings toggle, and the theme music smoke fixture.

[Theme music source](../../../avalonia/LGLauncher.Desktop/Launcher.ThemeMusic.cs)

## `avalonia/LGLauncher.Desktop/ThemeAudioImport.cs`

Chooses the profile extension for theme uploads and decodes uploaded mono or stereo Ogg Vorbis and Opus tracks to 16-bit WAV once at import. Opus conversion applies the header gain and trims codec padding. The decoder rejects oversized decoded tracks and checks cancellation between reads. The metadata transaction copies MP3 and WAV uploads and validates playable output for all formats before saving.

- **Depends on** — `NVorbis`, `Concentus.Oggfile`, and .NET binary I/O.
- **Used by** — The metadata audio field.

[Audio importer](../../../avalonia/LGLauncher.Desktop/ThemeAudioImport.cs)

## `avalonia/LGLauncher.Desktop/ThemeAudioUrlImport.cs`

Runs the installed `yt-dlp.exe` and `ffmpeg.exe` found on the Windows PATH. It downloads one item without expanding playlists or reading yt-dlp configuration, then explicitly re-encodes the audio to 128 kbps constant-bitrate Opus with FFmpeg's libopus encoder. The downloader accepts source items up to 64 MiB and 30 minutes. Staging bounds temporary storage and import time, terminates the worker on cancellation, and removes intermediate files. The validated compressed result moves into the profile's music directory before the existing metadata transaction commits it. [yt-dlp](https://github.com/yt-dlp/yt-dlp) · [FFmpeg libopus encoder](https://ffmpeg.org/ffmpeg-codecs.html#libopus)

- **Depends on** — Installed yt-dlp and FFmpeg with libopus, temporary file storage, and `ThemeOpusTrack` for validating the converted result.
- **Used by** — Saving an audio URL in Manage metadata.

[Audio URL importer source](../../../avalonia/LGLauncher.Desktop/ThemeAudioUrlImport.cs)

## `avalonia/LGLauncher.Desktop/ThemeOpusTrack.cs`

Streams persisted Ogg Opus into the shared playback path. The reader applies the Opus header gain and trims codec pre-skip and final padding. It restarts decoding for each loop and holds only a decoded packet at a time. Playback of imported tracks uses the existing bundled Concentus decoder.

- **Depends on** — `ThemeAudioImport.ReadOggHeader`, `Concentus`, `Concentus.Oggfile`, and NAudio's sample-provider interface.
- **Used by** — `ThemeMusicPlayer` for persisted Opus playback and `ThemeAudioUrlImport` to verify the result before saving.

[Opus track source](../../../avalonia/LGLauncher.Desktop/ThemeOpusTrack.cs)

## `avalonia/LGLauncher.Desktop/ThemeMusicPlayer.cs`

Uses a Windows Media Foundation reader to decode local MP3 and WAV tracks, or `ThemeOpusTrack` for persisted Opus. It sends processed samples to the shared-mode WASAPI output. Playback loops through the decoder, preserving effect state, master volume, and the current fade. The default master volume is 30%. The independent fade-in and fade-out envelopes default to 350 ms each. Zero milliseconds changes the envelope immediately. Media import checks that the reader decodes a sample without opening a playback device. [NAudio Windows audio backend](https://www.nuget.org/packages/NAudio.Wasapi/3.3.0)

- **Depends on** — NAudio's Windows audio backend, `ThemeMusicSamples`, and Avalonia's UI dispatcher. Playback notifications return to the UI thread before touching the current player.
- **Used by** — The theme music window lifecycle and metadata audio validation.

[Windows player source](../../../avalonia/LGLauncher.Desktop/ThemeMusicPlayer.cs)

## `avalonia/LGLauncher.Desktop/ThemeMusicSamples.cs`

Processes the decoded track in streaming buffers. The optional normalization gradually moves the signal toward the chosen RMS target, with a bounded gain adjustment. Quiet, Normal, and Loud use −19, −14, and −11 dBFS RMS targets. The optional room reverb blends its tail with the original signal according to the selected strength. The master volume and fade apply after the effects. The backdrop reads the resulting RMS level, which reaches zero when the output is muted.

- **Depends on** — NAudio's sample provider, gain control, and room reverb. The render thread owns the effects and reads the current playback settings for each buffer.
- **Used by** — `ThemeMusicPlayer` and the Windows metadata fixture. The fixture measures generated tones with normalization and mute and checks the reverb tail after an impulse. It also runs the player transition tests when a Windows rendering endpoint is present.

[Sample processing source](../../../avalonia/LGLauncher.Desktop/ThemeMusicSamples.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Genres.cs`

Coordinates automatic Steam genre backfill, parses commas in genre entry fields, and adds attribution for RAWG matches and builds the clickable genre chips on game details. Each pass plans one request per eligible Steam App ID. It saves completed results in batches of up to eight IDs and checks the current library before each write so manual edits, rematches, and removed games take precedence. Already-collected results are flushed when a pass pauses or the window closes with a clean profile. A successful batch refreshes the relevant view once, and an unsuccessful save restores the profile fields in memory.

- **Depends on** the `Game` genre fields and completeness marker, `SteamCatalog.GetGenres`, the background fetch gates and save methods, and named genre and search controls.
- **Used by** the Steam metadata queue, the game editor and manual Steam refresh, library search, game detail rendering, and metadata verification.

[Genre source](../../../avalonia/LGLauncher.Desktop/Launcher.Genres.cs) · [Search](library.md)

## `avalonia/LGLauncher.Desktop/Launcher.SteamTags.cs`

Starts the RAWG, genre, tag and Steam details queues together. Preferred RAWG lookups defer automatic Steam genre and tag requests until a fallback is needed. Steam details and explicit Steam refresh remain independent. It prioritises the selected game's missing tags and persists tags, developer, publisher, and release date against their Steam App ID. Changes refresh affected views and dynamic collections. Full Steam details also supply the canonical title for a downloading game that still uses its generated transfer filename. Selecting a Steam search result can fill that title in the game editor. The profile records whether the pending title is still a filename suggestion so backfill can finish after restart and preserve custom names. The display preference hides tag labels while saved tags remain searchable. Manual tags take precedence for display.

- **Depends on** `SteamCatalog.GetStoreTags`, the profile tag fields and rule evaluation, the genre queue, launcher save/cancellation state, and the `StoreTags` layout host.
- **Used by** the main window after startup or a game session, Edit game after saving, manual Steam refresh, game detail rendering, and the metadata smoke tests.

[Store tag source](../../../avalonia/LGLauncher.Desktop/Launcher.SteamTags.cs) · [Collection rules](library.md)

## `avalonia/LGLauncher.Desktop/Launcher.SteamRefresh.cs`

Implements the explicit refresh action for a matched game. It fetches genres, tags, Steam details, hero, header, portrait, icon, and logo data concurrently, then updates the corresponding caches and affected views. It guards duplicate refreshes for the same ID and preserves manual genres, manual tags, artwork selection, and framing.

- **Depends on** `SteamCatalog`, the genre and tag save helpers, artwork and logo cache methods, and the current window, selection, and game session state.
- **Used by** the game details refresh button, the game context menu, and the metadata verification that checks action availability.

[Steam refresh source](../../../avalonia/LGLauncher.Desktop/Launcher.SteamRefresh.cs) · [Game dialogs](settings.md)
