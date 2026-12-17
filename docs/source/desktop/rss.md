# RSS and Atom

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.Rss.cs`

Owns feed settings, subscription persistence, refresh scheduling, and the RSS, article, and Home views. It refreshes enabled feeds with bounded concurrency, reconciles removed feeds and offline snapshots, and creates native text and image controls. About release notes reuse `BuildRssParagraph` for selectable text. The Home header uses the same quiet icon button as the RAWG retry action. The Home shelf refreshes in place when it can preserve the existing cards.

The refresh interval saves automatically when stepped or committed, accepts whole minutes from 1 to 1,440, and reschedules the refresh timer. Under External tools, Open links in internal browser opens the reader’s Open original action in the launcher. That switch defaults to off and the action then uses the system browser. Open transfers in internal download manager controls magnet links and HTTP(S) .torrent links independently. Click a transfer link in the article text, on a linked image, or in the article actions. With the switch on, the existing folder picker chooses a destination and the selected torrent engine queues the transfer in Downloads. qBittorrent receives the validated descriptor bytes for .torrent links. With the switch off, the system handler opens the magnet URI or a validated .torrent file saved under a random name in the system temporary directory. The descriptor stays available after the handoff so the associated app can read it.

The Home shelf header links to RSS feed settings and refreshes all enabled feeds through the shared scheduler. Its empty state distinguishes a library with no subscriptions from one with no articles. Refresh is disabled during a check and when all feeds are disabled or absent. Feed settings use compact switches beside the subscription actions.

Local imports use the internal picker filtered to RSS, Atom, XML, RDF, and OPML files.

Article cards on Home and rows in the RSS list show a **Mentions** line when a library game is found in the body supplied by the feed. The same matching applies to cached articles. After a refresh, the launcher compares article identities with those previously observed by the notification history. New notifications use the same body-text matching and wording as the cards. [Notifications](notifications.md)

The launcher records new notifications before the refreshed articles become available in the reader. Opening an article marks its matching RSS notification as read and updates the bell count. The read state follows the feed and article identity. Older link-based notifications use the same article resolution rules as the notification history.

- **Depends on** the profile's `RssSubscription` and refresh preferences, `RssReader`, `RssMarkup` block types, `RssArticleImage`, the launcher background work gates, the Downloads queue and folder picker, and the common field, menu, and Home shelf helpers.
- **Used by** the main window renderer and startup or game session handlers, `Launcher.Home.cs`, navigation history, and `Launcher.Rss.Verification.cs`.

[RSS view source](../../../avalonia/LGLauncher.Desktop/Launcher.Rss.cs) · [Home and navigation](library.md)

## `avalonia/LGLauncher.Desktop/RssReader.cs`

Imports local feeds or OPML outlines, reads RSS and Atom from files or HTTP, and exposes feed, snapshot, and article records. It bounds feed size, prohibits DTDs, resolves HTTP(S) article links and images, and caches snapshots by subscription ID. It validates magnet and .torrent destinations and resolves relative enclosures against the feed base. After deduplication, each article keeps up to 16 enclosure destinations, and the reader applies the same action limit to older snapshots.

Snapshots store optional RSS GUIDs and Atom IDs up to 4,096 characters for notification deduplication. The IDs identify entries and their links provide the navigation destination. Older snapshots remain readable offline. The first successful refresh of an older snapshot rebuilds its article markup and captures publisher IDs. Conditional requests then reuse the updated content. Both reads and writes limit the offline snapshot to 24 MiB. If a new snapshot exceeds that limit, the current articles remain available in the session and the previous offline copy stays on disk.

- **Depends on** the profile's `RssSubscription`, .NET HTTP, XML, and JSON APIs, the profile cache directory, `RssMarkup` for article body conversion, and the address validators in `WebTransfers`.
- **Used by** the RSS settings and refresh controllers, the article view's web address checks, `RssMarkup` and `RssArticleImage` for URL validation, and RSS smoke fixtures.

[Feed reader source](../../../avalonia/LGLauncher.Desktop/RssReader.cs)

## `avalonia/LGLauncher.Desktop/RssMarkup.cs`

Converts feed body markup into bounded native paragraphs, styled runs, headings, lists, quotes, code, and image records. It skips non-content sections, resolves eligible image URLs, and produces plain text for fallback display and cached snapshots. The text limit keeps supplementary Unicode characters intact. The parser preserves validated transfer destinations on HTML and XHTML anchor text and linked images. The reader renders these as focusable links while keeping the surrounding article text selectable. `ReadMarkdown` converts GitHub release bodies with Markdig and passes the result through the same bounded block parser. About displays the text blocks and links to the release page for supplementary content.

- **Depends on** XML nodes, .NET text processing and HTML entity decoding, Markdig for Markdown conversion, and `RssReader.ResolveWebAddress` for relative image addresses and `RssReader.ResolveTransferAddress` for transfer links.
- **Used by** `RssReader` when parsing entries, `Launcher.Rss.cs` when creating article controls, `Launcher.ReleaseNotes.cs` for release notes, and verification of markup handling and size limits.

[Article markup source](../../../avalonia/LGLauncher.Desktop/RssMarkup.cs)

## `avalonia/LGLauncher.Desktop/RssArticleImage.cs`

Displays an inline article image only when its placeholder is inside or near the viewport. It limits concurrent requests, response size and decoded dimensions, and cancels work or disposes the bitmap when the control detaches. Leaving the article for game details detaches the reader even though the content scroll host is retained.

- **Depends on** Avalonia viewport events and bitmap controls, SkiaSharp decoding, .NET HTTP and cancellation, and web address checking from `RssReader`.
- **Used by** the article renderer in `Launcher.Rss.cs` and the image-viewport smoke check. The check uses an injected HTTP fixture to exercise redirect handling without a live feed.

[RSS image source](../../../avalonia/LGLauncher.Desktop/RssArticleImage.cs) · [Desktop verification](verification.md)
