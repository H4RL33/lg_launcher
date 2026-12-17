# Social Tools

[Desktop source index](README.md) · [Account design](../../superpowers/specs/2026-11-29-v0.2-social-accounts-design.md)

## `avalonia/LGLauncher.Desktop/Launcher.Social.cs`

**Settings → Social** places **Enable Social** in an **Account** panel using the same section style as Transfer Manager. **Enable Social** starts on. Turning it off saves the preference, hides the titlebar account button, clears the local session and its presence and alerts, and requests session revocation. Turning it back on restores the **Sign in** button. The default HTTPS endpoint is Loosey Accounts. Developers can override it through `LG_LAUNCHER_SOCIAL_URL`. [Hosted service and development configuration](../social-service.md)

The titlebar **Sign in** button opens the account form. It explains that signing in or creating an account solves a proof-of-work challenge and that the wait depends on the player's CPU. The service stays idle until the player selects **Create account** or **Sign in**. The launcher shows the progress of the local solve and submission. Closing the form cancels the operation. Account creation solves before requesting a number, activates the resulting enrollment offer, and displays the number with a **Copy** action. If the activation response is interrupted, the launcher tries signing in with the new number before showing it. The Profile view edits the username, bio, and avatar with the latest revision. A local avatar preview becomes part of the profile when the player saves.

Copy places the original grouped number on the clipboard, including leading zeroes. On Windows the launcher supplies the format that excludes it from clipboard history and cloud sync. [Windows clipboard formats](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats#cloud-clipboard-and-clipboard-history-formats)

On Windows, activation and sign-in save the bearer session in Credential Manager and request a remembered session from the service. Opening the launcher restores the saved session for the same Windows account, launcher profile, and service address. Portable and Setup updates reuse that scope. The first successful sync loads the account name and avatar. A temporary network failure leaves the saved session available. Explicit sign-out or disabling Social removes the saved session and attempts immediate service-side revocation. A rejected session is removed locally.

Closing the form cancels pending enrollment and profile requests and clears the private number. A stale edit or an interrupted save response refetches the current profile so the player can review it before submitting again. Account setup and profile edits leave the saved game library untouched.

- **Depends on** the shared modal controls, the main window lifetime, and the [HTTPS account client](../core.md#srcsocialaccountsclientcs).
- **Used by** Settings and the isolated desktop fixture.

[Social Tools source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.cs)

## `avalonia/LGLauncher.Desktop/SocialSessionStore.cs`

Stores a bounded bearer session and its wire expiry as a generic Windows credential. The credential target hashes the profile directory and configured account service address. Credential Manager keeps it for the current Windows account on this machine. The store deletes malformed or expired entries on read. The launcher keeps the saved credential on normal shutdown and clears it on sign-out or when the service rejects the session.

[Session store](../../../avalonia/LGLauncher.Desktop/SocialSessionStore.cs) · [Windows credential persistence](https://learn.microsoft.com/windows/win32/api/wincred/ns-wincred-credentialw)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Storage.cs`

Shows the signed-in account's measured remote storage usage in Profile and the screenshot upload dialog using the shared progress bar. Profile uses the standard section panel. The upload dialog uses a compact header so the editing controls have more room. Every account has exactly 1 GB (1,000,000,000 bytes) for its stored profile content, avatar, and published content. The usage tooltip shows exact byte counts. The launcher refreshes the server total when the view opens and when a profile save redraws the section. An unavailable usage response leaves the limit visible and hides the progress bar.

A quota rejection refreshes the total in the open form so it can reflect changes from another session.

[Account storage view](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Storage.cs) · [Community Hub](community.md)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Widget.cs`

Shows **Sign in** while signed out and the account beside the Windows caption controls while signed in. The username is optically centred against the avatar and menu chevron. The drop-down opens Profile or Friends and separates the sign-out action. Signing out clears the avatar, brings back **Sign in**, and requests session revocation. A saved profile updates the widget in the same session.

[Titlebar and Friends source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Widget.cs) · [Shared avatar view](../components.md#avalonialglaunchercomponentssocialavatarviewcs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Friends.cs`

Displays the player's nine-digit shareable code and an input that accepts numeric and previously shared friend codes. Incoming requests can be accepted or declined. Sent requests can be cancelled. All three lists span the dialog content width under their headings. Pending and accepted rows use the corresponding profile avatar when available. Accepted friends also show their current Online, Away, Offline, or Playing status. Removing a friend opens the shared confirmation dialog. **Share activity with friends** is enabled by default and can be turned off here. The private avatar cache follows the snapshot's relationship IDs and avatar revisions. The dialog discards it when it closes or the session ends.

[Friends dialog](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Friends.cs)

Accepted friends can open the other player's full profile from their row. The server resolves the peer from the accepted relationship.

## `avalonia/LGLauncher.Desktop/Launcher.Community.Profile.cs`

Renders account and peer profiles in the normal launcher page area. The pencil sits beside the signed-in player's Profile title and opens the existing username, bio, and avatar editor. Profile uses the full-width page title style to remove the inset reserved for search. The Friends panel has a symbolic Manage friends action at the right of its title. Friend rows align their shared avatar controls with the heading's left inset. The launcher requests visible avatars in order and cancels pending reads on navigation. The existing service permissions decide whether a viewer receives an avatar or sees the placeholder.

At content widths below 740 DIPs the sections stack as Recently played, Friends, and Active in these communities. Friends fills its panel in equal columns with at least 180 DIPs per column when space allows. At wider widths the Friends panel uses the right column beside Recently played and Active in these communities.

The Social fixture checks the compact section order and friend columns, plus the spacing between left-column sections next to a tall Friends panel in the wide layout. It opens a peer profile through an accepted relationship and checks that withheld and empty sections show different labels.

Active in these communities shows up to six links to game hubs in service rank order. Each row places the local game or Steam icon at the left and falls back to the shared game symbol when a title has no icon. The icon frame aligns with the section heading and the game title uses the primary text brush even though the containing button is quiet. The icon clip follows the launcher corner-radius setting. A shared, empty section reports that there were no active communities in the past 90 days. Earlier services can leave the ranking unavailable. [Profile ranking response](../social-service.md#supabasemigrations20261210130529_loosey_profile_active_communitiessql)

A profile shows up to three recently played games. Each row uses Home's landscape artwork, logo sources, and logo placement. Profile includes a separate game logo even when Home's logo preference is off. Steam header fallbacks use their embedded logos. Cards keep their full colour and omit the archive badge. The adjacent text shows tracked playtime from the past 14 days and links to the profile owner's review when the viewer can read it. Older services still supply the owner's account details and accepted friends, and the profile shows local playtime with a service availability message for sharing and review links.

The owner's profile shows saved and currently tracked playtime from this device when available. It falls back to a matching total from the account service when this device has no session history for the game. A legacy lifetime total on its own displays **No session history yet**. Recorded sessions that have aged out of the window display zero. Peer profiles use the playtime supplied by the service for that viewer.

Under Social settings, the profile sharing panel saves the audience for recently played games, activity, and friends. Each supports Only me, Friends only, and Signed-in players. Review playtime sharing is configured separately in each review.

Peer profiles keep all three section panels. The viewer-specific access flags distinguish a section the owner prefers to keep private from a shared section with no entries. Earlier service versions provide enough information to show public and private states. When the viewer's access to an empty Friends only section cannot be determined, the panel displays the audience. [Profile visibility response](../social-service.md#supabasemigrations20261210091617_loosey_community_profile_visibilitysql)

For a non-Steam entry, the profile layers the game's saved logo over its saved hero. If either layer is missing locally, the profile can fill it with approved catalogue artwork for that game. This also supplies both layers on peer profiles for games the viewer has not added to their library.

[Profile page and sharing settings](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Profile.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Community.Activity.cs`

Publishes completed tracked sessions for resolved games only when the signed-in profile authorizes an audience. The launcher queues newly completed intervals and retries them through the existing Social refresh while the account session is active. Tracks opted-in review playtime separately, with an account-scoped local consent record that survives restart. Review synchronization sends the cumulative total after a session and at bounded intervals during active play.

[Community activity publishing](../../../avalonia/LGLauncher.Desktop/Launcher.Community.Activity.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Presence.cs`

Synchronises the signed-in session with the Friends service every 30 seconds and after changes to the active game or activity preference. A separate session lifetime keeps this request independent of the launcher's paused game-time background work. Requests run in order and honour the service's retry delay. A bounded 20-second launch queue lets short games publish a start before the launcher sends its current status. Signing out or turning off sharing clears the queue. The initial snapshot establishes the game-start notification baseline. Request alerts can arrive on any successful sync, including the first, so recent requests and acceptances can show up after sign-in. Switching the signed-in recipient refreshes both the footer bell count and an open notification history.

Activity sharing starts on for accepted friends and can be turned off for the current launcher profile in Friends. The launcher sends the latest tracked game title while playing, Away after five minutes without input, and Online during active use. Windows supplies idle duration for the current desktop session. Other platforms use input in the launcher window. The service expires stale presence after 90 seconds. [Notification history](notifications.md) · [Windows platform bridge](app.md#avalonialglauncherdesktopwindowsdesktopcs)

[Presence source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Presence.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.GameActivity.cs`

Records a library addition after the game editor accepts it and records play only after the launcher successfully starts the executable. A play with earlier local history is labelled **played**. A play without earlier history is labelled **played for the first time**. An unmatched entry waits for a Steam App ID. A removed entry or a changed App ID drops the pending milestone for the old match.

The outbox uses the same stable account identity as notifications. The library stores up to 128 unsent milestones and retries them for seven days. The signed-in Friends refresh sends bounded batches and clears acknowledged entries. Signing out clears the live view and stops publication. A later sign-in to the same account can resume an unexpired pending batch. The launcher records new milestones while the player is signed in with **Share activity with friends** enabled. It leaves existing local library and play history on the device.

Turning sharing off discards the local outbox and queues a service-side opt-out. When the service receives it, it purges the account’s published game activity and declines further publication until an explicit re-enable. Earlier published milestones stay available to current friends after ordinary sign-out. [Publisher source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.GameActivity.cs) · [Service rules](../social-service.md#supabasemigrations20261130183918_loosey_game_activitysql)

## `avalonia/LGLauncher.Desktop/Launcher.Social.GameDetails.cs`

Game Details keeps the artwork, local game statistics, and actions together above the scrollable friend panels. When friend activity loads and the game has an effective accent, a lighter tint derived from it continues the hero gradient behind the panels. The matching ends overlap by two DIPs to cover fractional pixel seams. The inner margin compensates so panel positions stay unchanged. Disabling artwork accents restores the canvas unless the game has a manual colour override. **Friends who play** wraps avatars of current accepted friends who shared a matching play. **Friend activity** shows matching library adds and plays since acceptance. The two sections share a row when the available content width reaches 650 DIPs. At narrower widths the feed follows the avatar grid. The existing avatar view supplies the placeholder while pictures load.

Only a live Social session and a positive Steam App ID reveal the friend panels and **Community hub**. **My captures** is available on Windows for any game. Artwork editing returns to the top and temporarily hides the friend panels. Leaving the game or session cancels requests and discards any loaded avatars. The existing Friends refresh reloads the open game and immediately removes peers absent from the updated roster.

[Game details source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.GameDetails.cs) · [Interface composition](app.md#avalonialglauncherdesktoplauncheraxaml)

## `avalonia/LGLauncher.Desktop/SocialAvatarImage.cs`

Reads static PNG and JPEG sources below 100,000 bytes. The chooser recommends a square source and the importer centre-crops, honours orientation, and resamples to a 128-pixel square. It sends only raw colour and alpha values, which carry no original metadata. Both the profile preview and titlebar draw those fixed pixels through the shared avatar view.

[Avatar importer](../../../avalonia/LGLauncher.Desktop/SocialAvatarImage.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Verification.cs`

Uses the in-memory HTTP contract fixture to exercise enrollment, profile and avatar editing, recovery after lost responses, titlebar sign-in, sign-out, and the saved Social switch in its shared settings panel. On Windows it restores a session from Credential Manager after clearing the in-memory state, verifies endpoint isolation, and checks that sign-out and disabling Social remove the saved credential. It checks both pending avatar directions, a received-request alert, all four presence labels, game-start deduplication, and friend removal. The proof fixture checks the CPU notice and holds verified submissions to inspect progress during new UIN creation and sign-in. It captures the account views and both switch states at 730, 1230, and up to 1600 DIPs within the current display's work area. Run the harness with `-SocialOnly`.

Review images include the Settings index, friend request states, accepted-friend presence changes, removal confirmation and empty roster, and the notification history flyout.

[Desktop fixture source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Verification.cs) · [Build and test guide](../build-and-tests.md)

## `avalonia/LGLauncher.Desktop/Launcher.Social.GameDetails.Verification.cs`

Uses the isolated Social fixture to verify selected-game activity, two fetched avatars and a placeholder, the artwork-to-feed scroll, wrapping at narrow widths, local retry and match resolution, the sharing switch, and cleanup on sign-out. It checks the gradient overlap at 125% scale and captures the top and scrolled Game Details at the same window sizes as the sign-in and profile checks.

The fixture also captures a matched game with an empty activity feed, a game without a Steam match, and the matched game after sign-out.

[Game Details fixture](../../../avalonia/LGLauncher.Desktop/Launcher.Social.GameDetails.Verification.cs)
