# Avalonia desktop application

[Source reference index](../README.md)

The Windows production build enters through `Program.Main`, then Avalonia's classic desktop lifetime constructs `App` and opens the splash or the main `Launcher` window. `Launcher` is one partial class. Its feature files share selection, profile, and window lifetime state, and coordinate through named controls and the methods listed in these articles.

| Chapter | Start here when changing |
| --- | --- |
| [Application shell and startup](app.md) | Project references, entry point, splash, window chrome, profile startup, game launch, discovery scanning, and the main view. |
| [Library views and navigation](library.md) | Home shelves, browsing or editing collections, history, and search. |
| [Game artwork and metadata providers](steam.md) | Artwork framing, managed media cleanup, persistent depth maps, shared glass, icons, logo cache, genres, tags, or Steam refresh. |
| [Preferences and dialogs](settings.md) | Storage, artwork optimization, Appearance, settings dependencies, app behaviour, edit game, and modal workflows. |
| [Game archives](archives.md) | Library moves, archive settings, archive and restore actions, [codecs](archive-codec.md), and recovery. |
| [Managed mods](mods.md) | Package cache, OptiScaler compatibility, ReShade setup and upgrades, game-folder transactions, and verification. |
| [Web workspace](web.md) | Windows browser tabs, bookmarks, downloads, Magnet links, local files, and the shared file and folder picker. |
| [RSS and Atom](rss.md) | Subscriptions, imports, parsing, article views, caching, and images. |
| [Notifications](notifications.md) | History, event deduplication, and Windows delivery. |
| [Operations](operations.md) | Shared status-bar fly-out, operation progress, estimates, and cancellation. |
| [Loosey Overlay](capture.md) | App Behaviour opt-in, foreground shortcut, and local SDR and HDR screenshots. |
| [Community Hub and captures](community.md) | Full-page game hubs, catalogue matching, post composer, reviews, and local captures. |
| [Social Tools](social.md) | Optional account enrollment, sign-in, profile editing, and isolated verification. |
| [Official updates](updates.md) | Feed validation, download, Windows executable replacement, or rollback. |
| [Desktop verification](verification.md) | Isolated profile fixtures, visual smoke tests, the updater test worker, and the [controlled torrent fixture](web.md#avalonialglauncherdesktoptorrentpauseverificationcs). |

Keep the main-window constructor and rendering paths in mind when adding an asynchronous operation. The launcher cancels background work at shutdown, pauses automatic scans and metadata work during play, and resumes pending work when play ends. Use the surrounding methods to check that the originating game, view, or subscription still exists before applying a result.
