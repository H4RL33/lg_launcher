# Library views and navigation

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.Navigation.cs`

History entries also store community game, post, composer, and profile destinations. Unavailable signed-out community entries are skipped when traversing history.

Keeps up to 64 in-process view entries for games, collections, and RSS articles. It drops the oldest entry when adding a view at the limit. It records the outer page scroll position and pagination offset, discards forward history on a new route, skips removed entries, and restores focus-related UI state by closing search and cancelling artwork edits or animation as appropriate. Opening game details from an article detaches the reader so its image requests and decoded bitmaps are released. The history entry keeps the article data for a return visit. Navigation refreshes the selected game's [mod status](mods.md). When Browser or Files is active, the same mouse handler directs Back and Forward to the current tab’s or folder view’s history. The folder view also records jumps from Downloads, so Back returns to the transfer list and Forward reopens the destination. [Web navigation](web.md)

Opening an RSS article through navigation or history updates its unread notification after the reader renders.

- **Depends on** the main window's page and profile state, `Game`, `GameCollection`, RSS article and subscription types, Avalonia mouse buttons, the shared renderer, and search, artwork, and RSS notification helpers.
- **Used by** the main window and page actions, search results, settings navigation, RSS reader, and collections. Desktop history checks exercise mouse Back and Forward and restoration of the saved position.

[Navigation history source](../../../avalonia/LGLauncher.Desktop/Launcher.Navigation.cs) · [RSS](rss.md) · [Verification](verification.md)

## `avalonia/LGLauncher.Desktop/Launcher.Home.cs`

Recently played landscape cards and library portrait cards use grayscale artwork and the archived badge for archived games. The same cards still open their Game Details. [Game archives](archives.md)

Builds Home from profile data. It places the optional RSS shelf ahead of Recently played, the collections shelf, and the sorted library. The Library heading uses the shared sort picker and synchronizes its order with the sidebar. Its saved Ready to play toggle hides archived games and download-linked games still awaiting setup. Sorting and filtering update the virtualized library rows in place, preserve the Home scroll position, and move visible cards with the shared card transition when motion is enabled. Each portrait row applies movement to a tile wrapper so the card's hover transform can run independently. The number of columns uses the row's available width, including gaps, up to the saved limit. The row retains fractional layout coordinates so rounding each portrait's width cannot push the last portrait beyond the row.

The Home library starts loading portraits for one additional row above and below the visible rows, where available. Portrait cards and Recently played cards attach the shared context menu immediately. They create its action rows and icons on first open, avoiding that work during card realization. The menu checks archive eligibility on each open. Realized library tiles cache their rendered contents for scrolling up to the decoded portrait width (420 physical pixels). The cache uses the current interface scale to preserve text and artwork detail. Larger tiles draw directly to avoid creating oversized cache surfaces. It also prepares the first row as the Library approaches the bottom of the Home viewport.

While a pointer-opened Library portrait menu is active, including when it flips above the pointer, Home prevents automatic scrolling when focus changes. Clicking away can return focus to an earlier control without pulling the viewport to its row. Keyboard-invoked menus and explicit scroll requests continue to use normal focus and scrolling behaviour.

Recently played lists every game whose launch timestamp falls within the saved time window, newest first. Its 16:9 cards use up to 268 DIP of the available width and show the artwork at full brightness. For non-Steam games, the card layers the saved logo over the saved backdrop. The left-aligned logo honours Use Game Logos and the position saved in Manage metadata. The fallback title stays centred vertically. The shelf requests and retains bounded artwork near the horizontal viewport, cancels requests when a card leaves that range, and releases artwork when the shelf closes. All three shelves hide horizontal scrollbars and support scrolling with accessible arrows or a horizontal input gesture when a row overflows. RSS supplies header settings and refresh actions.

The Profile recent-games rows reuse the bounded artwork and logo loaders on compact landscape cards. Only Home supplies archived styling to the shared loader. [Profile recent games](social.md#avalonialglauncherdesktoplaunchercommunityprofilecs)

- **Depends on** the main window's page body, card factory and UI helpers, the recent RSS and collection card builders, the shared `LandscapeGameCard` and `SmoothScroll`, and the bounded artwork and logo decoders.
- **Used by** the main view dispatcher, the RSS partial for its Home shelf, and the smoke tests for overflow, row sizing, and scroll behaviour.

[Home source](../../../avalonia/LGLauncher.Desktop/Launcher.Home.cs) · [RSS](rss.md) · [Verification](verification.md)

## `avalonia/LGLauncher.Desktop/HomeLibraryPanel.cs`

Virtualizes Home's portrait rows inside the shared page scroller. It calculates the extent from the column width, row margins, and visible playtime captions. The extent stays stable as portraits arrive or rows are realized. On effective viewport changes, the panel translates the page scroll presenter into row coordinates so interface scaling cannot shorten the visible range. It prepares the first row during initial layout and while the grid is below the viewport, even when clipping suppresses notifications. Scrolling only requests a new measure when the buffered range changes. A row with keyboard focus stays attached until focus leaves it and the range next updates.

- **Depends on** Avalonia's `VirtualizingPanel` and item container generator, and on Home's portrait row sizing.
- **Used by** Home's Library grid. The desktop fixture checks portrait preloading in both scroll directions, sort-position preservation, and fractional tile widths.

[Home library panel](../../../avalonia/LGLauncher.Desktop/HomeLibraryPanel.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Collections.cs`

Builds collection cards and artwork mosaics and implements the searchable picker for manual membership. The picker edits a working selection and changes game memberships only after confirmation. Dynamic cards derive their members from collection rules and expose the rule summary in their tooltips.

The Collections overview fits as many columns as the available page width and the saved **Collection Tiles** minimum width allow, up to the saved column limit. Cards keep a 5:4 aspect ratio and retain their column width in the final row. Fractional cell widths keep the rightmost edge aligned while resizing. Home's collection shelf and the manual membership picker use their own layouts. Collection member pages use **Game Tiles** settings.

Home and the collection browser draw up to four mosaic tiles from the collection’s current games. Games with custom portraits take priority. Each tile uses the same custom portrait, Steam portrait, and Steam header fallback as its game card. Saving or clearing a portrait refreshes visible mosaics and applies to later visits.

- **Depends on** `GameCollection.Includes` and `Game.CollectionIds`, the collection layout preferences and shared tile-fitting calculation, the collection rule editor, shared card and context menu controls, the modal helpers, and artwork loading for the mosaics.
- **Used by** the collection browser, `Launcher.Home.cs`, the game context menu, and smoke verification for membership, filtering, and artwork mosaics.

[Collection view source](../../../avalonia/LGLauncher.Desktop/Launcher.Collections.cs) · [Preferences and dialogs](settings.md) · [Steam and artwork](steam.md)

The collapsible Library, Collections, and Archived lists each have a sort control. Library and Collections offer Add new actions. Home’s Library, Collections, and collection members use the shared choice picker. Games support title in either direction, playtime, last launched, newest added, and newest released. Collections support name in either direction, cumulative playtime, newest created, and quantity of games. Unknown dates sort after known dates. The Home library and collection browser share their sort choices with the corresponding sidebar list. Archived has its own game sort. Discoveries remains available through the status bar.

The sidebar headings use the same semibold title style and a smaller, light-weight sort label on the same vertical centre. An open section takes the height of its complete list and any Add new button. Opening or closing animates that height with the Mods warning panel’s easing. Reduced Motion applies it immediately. The shared scroll area follows the resulting height, including when all sections are collapsed. Visible headings can anchor the scroll position when a section expands below them.

With motion enabled, games on a collection member page that were also visible on the previous page move from their former positions. Changing the sort order still returns to page one. Reduce Motion applies the new order immediately.

## `avalonia/LGLauncher.Desktop/SidebarRowPanel.cs`

Realizes game and collection rows that intersect the shared sidebar viewport, one adjacent row above where available, and rows up to two standard row heights below. It always prepares at least one adjacent row below a visible row, including when a wrapped transfer row spans the bottom buffer. This lets a usual 50-DIP wheel step reveal prepared rows and starts game icon requests before the rows enter view. Collection rows prepare their bound icon and context menu when realized. The buffer also covers the first rows of an approaching section that is still entirely below the viewport. The panel keeps a focused row available during scrolling and reuses other containers as they leave the buffer.

The panel estimates row positions with the shared standard row height and uses the measured heights of realized rows to account for wrapped transfer status. It stores those measurements for the current list order and available width. Visible rows can anchor the scroll position. Each list uses the shared scroll clip, so the panel can measure its distance from the viewport before the list enters it. The shared viewport clips drawing and pointer input, and rows clip their own bounds so their automation peers report when they are offscreen. Each section also clips its content while opening or closing.

- **Depends on** Avalonia’s item container generator, focus tracking, and effective viewport, and the standard sidebar row-height resource supplied by `Launcher.axaml`.
- **Used by** the `LibraryGames`, `LibraryCollections`, and `ArchivedGames` lists. The unified sidebar fixture checks buffered realization, wrapped transfer status, and access to each section in the shared scroll area.

[Sidebar row panel](../../../avalonia/LGLauncher.Desktop/SidebarRowPanel.cs) · [Sidebar template](app.md#avalonialglauncherdesktoplauncheraxaml) · [Verification](verification.md#avalonialglauncherdesktoplauncherverificationcs)

## `avalonia/LGLauncher.Desktop/Launcher.CollectionIcons.cs`

Assigns sidebar symbols and adds Change icon to the context menus on collection rows and artwork cards. A saved Lucide name takes priority. Manual collections use the library symbol by default. Dynamic collections take the first recognized positive genre or Steam tag rule, including migrated genre filters. Common rules have curated mappings and other rule values can match Lucide names. The brain symbol is the fallback.

The modal searches the bundled names, aliases, and keywords. Its virtualized rows take their column count from the scroll viewport and leave an inset for the vertical scrollbar, so every icon fits across the available width. Use Down from the search field to enter the grid, arrow keys or Home and End to move through results, and Enter or Space to select. Reset to default clears the pending override so the sidebar uses its default symbol. Save changes persists the choice and updates the sidebar. Save errors leave the modal open and preserve the previous collection value.

- **Depends on** `GameCollection.IconName` and `EffectiveRules`, the `LucideIconCatalog` and shared icon, button, and dialog components, Avalonia item virtualization, and the main window's profile store and sidebar renderer.
- **Used by** collection sidebar rows and artwork card menus, and `Launcher.Verification.CollectionIcons.cs`.

[Collection icon source](../../../avalonia/LGLauncher.Desktop/Launcher.CollectionIcons.cs) · [Shared components](../components.md)

## `avalonia/LGLauncher.Desktop/Launcher.CollectionRules.cs`

The dynamic rule editor links to RAWG when the library has active RAWG matches that can supply suggestions.

Rule value suggestions use the selected interface font and the same insets as the animated choice menus. They keep focus in the text field while users type or move through suggestions with the keyboard. Opening and updating the suggestion panel animates when motion is enabled.

Builds the create and edit dialog for manual or dynamic collections and displays readable rule descriptions. Dynamic rules select a genre, Steam tag, developer, publisher, Modded status, Scale or Release year, a comparison operator, and a value, with match-all or match-any behaviour. When RAWG is configured, the existing Steam tag attribute is labelled Store tag and suggestions use the active provider. Modded values are Yes and No. Scale offers Unspecified, Indie, AA and AAA. Release year replaces suggestions with a year field for is, before or after. Between adds an end field after “to” and validates the inclusive range. Both fields move together onto the next line in the compact layout. The editor converts legacy genre filters into rule rows and restores the original model if the save fails.

- **Depends on** `GameCollection`, `CollectionRule`, the shared modal and select controls, compact row layout, the common dialog field helpers, and the main window's save and navigation methods.
- **Used by** the main collection page, Home's collection actions, collection card menus and tooltips, and `Launcher.Verification.CollectionRules.cs`.

[Collection rules source](../../../avalonia/LGLauncher.Desktop/Launcher.CollectionRules.cs) · [Preferences and dialogs](settings.md)

The editor uses the shared choice picker for matching, rule attributes, and operators. Attribute and operator columns fit their content and align across rows. The value field moves below the pickers in a compact dialog.

Rule values offer searchable suggestions from the library or the Yes and No options. The list deduplicates casing variants, reuses the collection picker's fuzzy matcher, and uses the game search dropdown's frame, row sizing, and height animation. Picking a result fills the field with its stored spelling. Text attributes accept typed partials and previously saved values.

## `avalonia/LGLauncher.Desktop/Launcher.Search.cs`

Implements the main window's library search dropdown. It debounces typing and parses a query once per refresh. Plain text matches titles and genres. Year, Developer and Publisher use RAWG details for unmatched games when available. Genre and tag filters use the active metadata provider, with manual tags also searchable. A leading `genre:`, `tag:`, `developer:`, or `publisher:` filters by a partial name. `year:` and `scale:` use exact values. Results include archived games and follow Home’s Library sort order. The placeholder rotates every 30 seconds while the search box is empty and outside focus. The dropdown preserves selection on refresh and closes on outside clicks, focus loss, or page changes.

- **Depends on** named search controls in `Launcher.axaml`, Avalonia's dispatcher and input events, the title/genre matcher, `LibraryEntry` sidebar artwork, and `SelectGame` history navigation.
- **Used by** the main window constructor and render dispatcher, genre chips, navigation and artwork editing, and the search results and animation smoke checks.

[Search source](../../../avalonia/LGLauncher.Desktop/Launcher.Search.cs) · [Application shell](app.md) · [Steam and artwork](steam.md)
