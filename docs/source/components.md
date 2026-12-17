# Shared Avalonia controls and theme

[Source map](README.md) · [UI catalog](../ui/README.md) · [Gallery](gallery.md)

Desktop and Gallery load `Theme/Components.axaml` after Fluent. Shared components own rendering, input, and generic control state. Feature views supply commands, domain data, and persistence.

## `avalonia/LGLauncher.Components/LGLauncher.Components.csproj`

[Source](../../avalonia/LGLauncher.Components/LGLauncher.Components.csproj)

- **Purpose** — Builds the reusable control assembly and packages its Avalonia themes, pinned Lucide icon data, and attribution.
- **Depends on** — `avalonia/Directory.Build.props`, the Avalonia package, the component C# and XAML files in this folder, `Lucide.0.468.0.tsv`, and `Lucide.LICENSE.txt`.
- **Used by** — The Desktop and Gallery project references. Both hosts resolve its shared styles through `avares://LGLauncher.Components/`.

## `avalonia/LGLauncher.Components/Widgets.cs`

`GameCard.IsModded` toggles a white wrench in an opaque, bordered badge at the portrait's top-right corner. The `:compact` state reduces the badge size and playtime padding below 64 DIP. The playtime pill fits within the card and overlaps the portrait's bottom edge. Home's virtualized rows use the complete portrait height, including its 1 DIP insets, and add the caption's reserved height when the row has a visible pill.

`GameCard.IsArchived` and `LandscapeGameCard.IsArchived` display the archive box using the same badge styling. The desktop host supplies desaturated artwork and selects the applicable portrait badge.

The portrait placeholder is visible while `GameCard.DisplayedArtwork` is empty, including during a download without artwork. The `:has-artwork` state hides it as soon as a portrait or download reveal is displayed.

When `GameCard.DownloadProgress` has a value, the card draws its colour and monochrome artwork with `ArtworkColourReveal`. The desktop can soften the monochrome preview at the saved strength. The same proportional clip can render icons in the existing `LibraryRow` image slot. The portrait frame anchors the shared progress bar at the bottom with even insets, independent of the size or shape of the source artwork. Its default fill follows the theme accent and the host can supply an artwork accent with `DownloadProgressBrush`.

`LandscapeGameCard` is a native button that sizes to 16:9 at the width set by its host. The theme uses the shared artwork clip, inset outline, and hover motion. `LogoVerticalPosition` distributes the free space above and below the left-aligned logo on a 0–100 scale. When a logo is unavailable, the title stays vertically centred with a small dark backing for contrast on bright artwork. The title supplies the accessible action label in both display states. The host owns the media and command.

[Source](../../avalonia/LGLauncher.Components/Widgets.cs)

- **Purpose** — Defines the bindable contracts for `StatusIndicator`, `LibraryRow`, `GameCard`, `CollectionCard`, and `ArtworkToolbar`. Library rows accept a bitmap or a symbolic icon in the same rounded icon slot. Game cards derive portrait height from their tile width. Home supplies the known column width before measurement, and every card updates when its arranged width changes. Library rows derive the icon radius from its bounds. Feature actions belong to the host.
- **Depends on** — Avalonia styled properties, rendering types, and `ICommand`. Visual templates live in `Theme/Components.axaml`.
- **Used by** — The Desktop window and its home, collections, search, artwork, and status views. Gallery also demonstrates the shared controls.

## `avalonia/LGLauncher.Components/SocialAvatarView.cs`

Displays a square account image clipped to the user's widget corner radius. When the account has no image, the same frame holds the existing user icon. Profile and titlebar callers supply their display size and share the same clipping and surface style.

[Avatar view](../../avalonia/LGLauncher.Components/SocialAvatarView.cs)

## `avalonia/LGLauncher.Components/FooterFlyout.cs`

The status-bar fly-out is a headered content control with an optional Close command. Its shared theme uses the existing raised surface, rounded border, popup shadow, and quiet icon button. The host chooses the anchor and height limit. The body scrolls below the fixed header and uses equal side insets.

[Fly-out component](../../avalonia/LGLauncher.Components/FooterFlyout.cs) · [Status-bar host](desktop/operations.md)

## `avalonia/LGLauncher.Components/MediaFileField.cs`

[Source](../../avalonia/LGLauncher.Components/MediaFileField.cs)

- **Purpose** — Displays a named file selection, optional file guidance, a browse button, and a clear action. Guidance is vertically centred alongside the field label when both fit on one line. It shows the saved filename when available and exposes the pending file or reset for the enclosing form to validate and save.
- **Depends on** — Shared button and muted text styles. The caller supplies the file picker, saved filename, and fallback label.
- **Used by** — Desktop's Manage metadata dialog for backdrop, portrait, logo, game icon, and music.

An artwork or music field can include a labelled second source action and a display label for its pending selection. The actions wrap together in narrow dialogs. Callers that supply a local picker alone retain the inline filename and buttons.

## `avalonia/LGLauncher.Components/SymbolIcon.cs`

[Source](../../avalonia/LGLauncher.Components/SymbolIcon.cs)

- **Purpose** — Renders a stroke icon from geometry in a common 24-unit coordinate system. Uses the control foreground for colour so the same symbol can follow its host’s state and theme.
- **Depends on** — Avalonia drawing, geometry, and styled properties. The shared symbol resource keys are declared in `Theme/Icons.axaml`.
- **Used by** — Shared widget templates, both app shells, feature views, and menu builders.

## `avalonia/LGLauncher.Components/LucideIconCatalog.cs`

[Source](../../avalonia/LGLauncher.Components/LucideIconCatalog.cs)

- **Purpose** — Loads the bundled Lucide names, labels, and keywords once per process and parses each icon's geometry on first use.
- **Depends on** — The embedded icon pack, Avalonia's `StreamGeometry`, and the 24-unit convention shared by `SymbolIcon`.
- **Used by** — Desktop's collection icon picker, automatic sidebar icon resolver, per-mod symbols, and migration smoke checks.

## `avalonia/LGLauncher.Components/Lucide.0.468.0.tsv`

[Asset](../../avalonia/LGLauncher.Components/Lucide.0.468.0.tsv)

- **Purpose** — Bundles all 1,544 canonical icons from the [Lucide 0.468.0 release](https://github.com/lucide-icons/lucide/tree/0.468.0/icons) for offline use. Each tab-separated line holds the original icon name, upstream aliases and tags, and path data. The SVG basic shapes are converted to path commands in their original 24-unit coordinates.
- **Depends on** — The pinned release's SVG artwork and JSON metadata, with attribution in `Lucide.LICENSE.txt`.
- **Used by** — `LucideIconCatalog.cs` through the resource embedded by `LGLauncher.Components.csproj`.

## `avalonia/LGLauncher.Components/LauncherMenus.cs`

[Source](../../avalonia/LGLauncher.Components/LauncherMenus.cs)

- **Purpose** — Provides the standard construction path for context menus, actions, destructive styling, separators, and editable text menus. CreateChoice aligns the menu with its trigger and uses the available client space to choose left or right alignment and opening direction. Text editing delegates to the field’s clipboard commands and keeps platform shortcuts and enabled states.
- **Depends on** — `FrostedContextMenu.cs`, `SymbolIcon.cs`, Avalonia menu/clipboard APIs, and classes defined in `Theme/Inputs.axaml`.
- **Used by** — Desktop artwork, game, collection, mod cache, and RSS URL menus. Gallery demonstrates button-driven menu use.

## `avalonia/LGLauncher.Components/FrostedContextMenu.cs`

[Source](../../avalonia/LGLauncher.Components/FrostedContextMenu.cs)

- **Purpose** — Owns backdrop sampling and the reveal/collapse lifecycle for the launcher menu. The inner viewport subtracts the padding and stroke from the outer radius to keep the curves concentric. Menu highlights use the configured control radius up to half the shorter edge of the rendered row. The menu mirrors the host motion class for 140 ms hover and selection fades. Captures a small image of the owning window for frosted glass and releases its snapshot on close. Checks the native placement and the launcher client bounds before sampling the backdrop. Bottom and pointer menus that would cross the lower edge open above their trigger. The reveal and collapse use the same edge, and the original placement is restored on close. IsPointerPlacement preserves the input source for Home focus handling.
- **Depends on** — Avalonia popup and bitmap APIs and the shared easing in `ViewMotion.cs`. Its theme in `Inputs.axaml` supplies named template parts. `lg-motion` controls reveal motion. The host's `lg-opaque` or `lg-opaque-context-menus` class turns off the sampled backdrop.
- **Used by** — `LauncherMenus.Create`, Desktop artwork pointer handling, and menu smoke checks. Hosts should construct it through the shared factory.

## `avalonia/LGLauncher.Components/FrostedSubmenuItem.cs`

[Source](../../avalonia/LGLauncher.Components/FrostedSubmenuItem.cs)

- **Purpose** — Uses the native menu item's nested popup and keyboard navigation. It removes the extra Fluent presenter margin and applies the shared menu inset and blurred backdrop. The submenu shares the parent menu's inset radius calculation. The submenu uses the same reveal clip and easing as the parent, aligns its bottom edge with the trigger on overflow, and follows the parent collapse. Reduced motion skips the reveal.
- **Depends on** — Avalonia's Fluent menu item popup template and the shared backdrop sampler in `FrostedContextMenu.cs`.
- **Used by** — The More submenu in the Desktop artwork menu.

## `avalonia/LGLauncher.Components/ModalHost.cs`

[Source](../../avalonia/LGLauncher.Components/ModalHost.cs)

- **Purpose** — Defines `ModalHost` and `ModalDialog` so prompts remain inside the launcher window. Manages nested dialogs, underlay input, default and dismiss actions, focus restoration, and the accepted result. A dialog can show trailing content vertically centred beside the heading, additional header content below it, leading footer content alongside the actions, or a custom body control that manages its own scrolling. An empty title omits the heading. Callers can supply a border that wraps the footer and can name a titleless dialog for accessibility. The dialog clips its content to the inner edge of the themed frame, keeping its corner stroke and shadow visible.
- **Depends on** — Avalonia panels, focus, routed keyboard events, and UI dispatch. Backdrop and dialog shell styles come from `Theme/Components.axaml`.
- **Used by** — The Desktop window and its dialog, collection, settings, startup, and update flows. Desktop modal smoke checks call the host directly.

## `avalonia/LGLauncher.Components/ColourPicker.cs`

[Source](../../avalonia/LGLauncher.Components/ColourPicker.cs)

- **Purpose** — Edits an opaque RGB colour using icon-only preset swatches or a hex field with a square live preview sized to the field. The caller supplies the built-in and current colours. When blue is the default, the preset row offers Lavender alongside its single blue swatch. Preset names remain available to assistive technology and in tooltips. The picker accepts six hex digits with an optional leading `#`, reports invalid input on submission, and formats saved values as `#RRGGBB`.
- **Depends on** — Avalonia buttons, text entry, automation metadata, and the shared swatch and preset styles in `Theme/Inputs.axaml`.
- **Used by** — The default accent modal in Appearance and the per-game accent modal in Edit game. Desktop owns the dialog actions, persistence, and contrast adjustments.

## `avalonia/LGLauncher.Components/SmoothScroll.cs`

[Source](../../avalonia/LGLauncher.Components/SmoothScroll.cs)

- **Purpose** — Animates a scroll viewer toward a bounded offset and lets new input adjust a running animation. Reads Windows wheel line/character settings, handles zero and page-at-a-time settings, and respects the host’s motion policy and scroll chaining.
- **Depends on** — Avalonia routed input, popup roots, scroll viewers, animation-frame callbacks, plus a Windows-only `SystemParametersInfoW` call.
- **Used by** — Desktop shell and footer fly-out wheel handling, Home overflow arrows, motion settings, and desktop scroll smoke checks.

## `avalonia/LGLauncher.Components/ViewMotion.cs`

[Source](../../avalonia/LGLauncher.Components/ViewMotion.cs)

- **Purpose** — Provides a reusable easing curve for revealing a new view. Supports opacity alone or opacity with a small vertical translation. Reordered tiles update their temporary transform on animation frames using the same cubic ease-out as view translation. The helper clears the transform after it reaches zero offset or when the host cancels the movement. The artwork palette uses the same duration as the fade. Context menus, the warning expander, and the sidebar sections share a cubic ease-out for their 180 ms reveal and 105 ms collapse.
- **Depends on** — Avalonia keyframes, transforms, and cancellation. The caller owns when to animate and how to reset after a cancelled view transition.
- **Used by** — Desktop navigation, sidebar sections and collection sorting, dialogs, startup, artwork, context menus, and the warning expander.

## `avalonia/LGLauncher.Components/WarningExpander.cs`

[Source](../../avalonia/LGLauncher.Components/WarningExpander.cs)

- **Purpose** — Clips warning details and adjusts the visible height as the panel opens and closes. Uses the context menu motion and settles immediately when Reduced Motion is enabled.
- **Depends on** — The `LG.WarningPanel` template and `ViewMotion.cs`. The button preserves native expander state and supports click and keyboard input across the whole header.
- **Used by** — The game Mods dialog.

## `avalonia/LGLauncher.Components/Theme/Components.axaml`

[Source](../../avalonia/LGLauncher.Components/Theme/Components.axaml)

- **Purpose** — Serves as the shared theme entrypoint. Defines widget templates, the button variants, and common panels, list styles, labels, modal surfaces, and motion. `lg-game-icon` clips Library and Managed installations icons with a radius equal to 20% of the shorter side. `lg-muted` sets regular weight for supporting text, including inside controls with heavier labels. `lg-tabs` and `lg-tab` style native Avalonia tabs with the accent selection underline and shared focus treatment. The underline fades only under `lg-motion`. `lg-warning-panel` provides the amber shell, warning icon, title and count, and a chevron with an evenly inset hover face that uses `LG.ControlRadius`. `Button.lg.destructive` shares the filled red button treatment between mod uninstall and cached-package deletion.
- **Depends on** — `Widgets.cs`, `SymbolIcon.cs`, Fluent Theme, and the sibling `Tokens.axaml`, `Icons.axaml`, and `Inputs.axaml` resources.
- **Used by** — Desktop and Gallery application styles. Shared style changes can affect both hosts and several features at once.

The Web tables use `web-table-row` for the row background and select it with the accent tint. `LG.WebFileRowItem` gives the file viewer a plain item presenter so the table row owns the highlight.

Shared single-line text fields center text and placeholders vertically. Shared text boxes use the darker `LG.FieldHover` fill and a white border on pointer hover. Under `lg-motion`, both brushes transition over 150 ms. Focused fields retain their focus treatment. Desktop derives the hover fill from the canvas for each non-Classic colourway.

## `avalonia/LGLauncher.Components/Theme/Inputs.axaml`

[Source](../../avalonia/LGLauncher.Components/Theme/Inputs.axaml)

The `lg-card-progress` variant keeps the shared `lg-progress` sizing and motion and lets the card provide the fill brush.

The `lg-audio-slider` style uses Fluent's Slider interaction and the launcher accent and line brushes for the track and thumb. Desktop uses it for audio effect strength. The `caption-audio` variant matches the speaker button's 26 DIP height so their centres align, and uses a 10 DIP thumb.

- **Purpose** — Defines themed text fields, number spinners, preference rows and picker buttons, colour swatches, toggle motion, tooltips, context menus, and the shared `lg-progress` track. Number step buttons stretch inside a uniform inset on either side of the field. Appearance's list pickers and collection rule picker buttons open the shared context menu. The default accent uses the same trigger styling and opens a modal colour picker. Game search and collection rule suggestions share frame, row, and height transition styles. List items, navigation buttons and menu options fade their backgrounds over 140 ms with motion enabled. Progress and search result transitions run when the host enables motion.
- **Depends on** — Fluent control templates and named parts, `FrostedContextMenu.cs`, `SymbolIcon.cs`, and the sibling tokens and icons. Desktop supplies runtime font and motion values.
- **Used by** — Both theme hosts through `Components.axaml`. Consumer views opt in via control classes or the shared factories. When changing a Fluent template selector, verify it against the configured Avalonia version.

Caption-free `ToggleSwitch.lg-compact` controls lay the track and knob across Fluent's spacer column. This removes the trailing gap and aligns the track with neighbouring buttons without changing input handling or knob motion.

Tooltips fit short labels and multiline text independently. Long text wraps within the 480 DIP maximum width. The popup uses the selected interface font and scale and rounds its layout to screen pixels, including when anchored to a grid with fractional columns.

## `avalonia/LGLauncher.Components/Theme/Tokens.axaml`

Classic provides the directional gradient through `LG.MainBackground`. Other Desktop colourways supply palette brushes. Fluent can overlay a tinted canvas on Windows Mica. `LG.SelectionClear` is the transparent endpoint of selection fades and carries the selection hue. `LG.DetailShade` fades the game artwork vertically to the active colourway's solid canvas. The shared small, popup, and modal shadow resources and corner-radius tokens support live overrides from Desktop Appearance settings.

[Source](../../avalonia/LGLauncher.Components/Theme/Tokens.axaml)

- **Purpose** — Centralises shared colours, typography sizes, corner radii, padding, and common motion resources. `LG.DefaultAccentColor` is the built-in blue `#7BA2F1` for the initial palette and the default colour preset. `LG.Modified` supplies the blue foreground for in-place configuration edits in mod file previews.
- **Depends on** — Avalonia resource and primitive types. Desktop may replace runtime typography and motion resources to honour preferences.
- **Used by** — The other style files and feature XAML/code in Desktop and Gallery through dynamic resources.

## `avalonia/LGLauncher.Components/Theme/Icons.axaml`

[Source](../../avalonia/LGLauncher.Components/Theme/Icons.axaml)

- **Purpose** — Provides symbolic stroke geometry under the `LG.Icon.*` resource keys. Using keys keeps icon shapes consistent across navigation, actions, and menus.
- **Play** — `LG.Icon.Play` uses the Lucide 0.468.0 Play polygon. The game details button renders it through `SymbolIcon` with a round unfilled stroke. [Lucide Play source](https://github.com/lucide-icons/lucide/blob/0.468.0/icons/play.svg)
- **Mods** — The same `LG.Icon.Wrench` geometry appears in Settings navigation, on game details, and in the Mods list. The package actions use Lucide's refresh, download, and trash symbols. The warning panel uses `LG.Icon.Warning`. File previews use the plus, two-way replacement, and close symbols.
- **Depends on** — Avalonia geometry markup, the shared 24-unit drawing convention, and Lucide attribution.
- **Used by** — `SymbolIcon` consumers in control templates, Desktop and Gallery views, and `LauncherMenus.AddAction`.

## `avalonia/LGLauncher.Components/Lucide.LICENSE.txt`

[Source](../../avalonia/LGLauncher.Components/Lucide.LICENSE.txt)

- **Purpose** — Retains the upstream notices for the Lucide-derived symbols distributed with the launcher.
- **Depends on** — The upstream Lucide licence and attribution.
- **Used by** — `LGLauncher.Components.csproj` embeds the notice with the complete Lucide pack. `Theme/Icons.axaml` identifies its relationship to the geometry resources.
