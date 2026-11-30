# Social Tools

[Desktop source index](README.md) · [Account design](../../superpowers/specs/2026-11-29-v0.2-social-accounts-design.md)

## `avalonia/LGLauncher.Desktop/Launcher.Social.cs`

Displays the optional **Social Tools** action in Settings. The default HTTPS endpoint is Loosey Accounts. Developers can override it through `LG_LAUNCHER_SOCIAL_URL`. Opening the signed-out form leaves the service idle until the player selects **Create account** or **Sign in**. Account creation reserves and activates the private number automatically, then displays it with a **Copy** action. If the activation response is interrupted, the launcher tries signing in with the new number before showing it. The Profile view edits the username, bio, and avatar with the latest revision. A local avatar preview becomes part of the profile when the player saves. [Hosted service and development configuration](../social-service.md)

Copy places the original grouped number on the clipboard, including leading zeroes. On Windows the launcher supplies the format that excludes it from clipboard history and cloud sync. [Windows clipboard formats](https://learn.microsoft.com/en-us/windows/win32/dataxchg/clipboard-formats#cloud-clipboard-and-clipboard-history-formats)

The launcher holds the bearer session in memory. Closing the form cancels pending enrollment and profile requests and clears the private number. Explicit sign-out clears the local session and attempts service-side revocation even if the form closes. A stale edit or an interrupted save response refetches the current profile so the player can review it before submitting again. Account activity leaves the saved local library untouched.

- **Depends on** the shared modal controls, the main window lifetime, and the [HTTPS account client](../core.md#srcsocialaccountsclientcs).
- **Used by** Settings and the isolated desktop fixture.

[Social Tools source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Widget.cs`

Shows the signed-in account beside the Windows caption controls. The username is optically centred against the avatar and menu chevron. The drop-down opens Profile or Friends and separates the sign-out action. Signing out clears the widget and its avatar immediately and requests session revocation. A saved profile updates the widget in the same session.

[Titlebar and Friends source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Widget.cs) · [Shared avatar view](../components.md#avalonialglaunchercomponentssocialavatarviewcs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Friends.cs`

Displays the player's shareable code and an input for sending a request by friend code. Incoming requests can be accepted or declined. Sent requests can be cancelled. Accepted friends show their avatar and current Online, Away, Offline, or Playing status. Removing a friend opens the shared confirmation dialog. **Share activity with friends** is enabled by default and can be turned off here. The roster and its private avatar cache are discarded when the dialog or session ends.

[Friends dialog](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Friends.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Presence.cs`

Synchronises the signed-in session with the Friends service every 30 seconds and after changes to the active game or activity preference. A separate session lifetime keeps this request independent of the launcher's paused game-time background work. Requests run in order and honour the service's retry delay. A bounded 20-second launch queue lets short games publish a start before the launcher sends its current status. Signing out or turning off sharing clears the queue. The initial snapshot establishes the game-start notification baseline.

Activity sharing starts on for accepted friends and can be turned off for the current launcher profile in Friends. The launcher sends the latest tracked game title while playing, Away after five minutes without input, and Online during active use. Windows supplies idle duration for the current desktop session. Other platforms use input in the launcher window. The service expires stale presence after 90 seconds. [Notification history](notifications.md) · [Windows platform bridge](app.md#avalonialglauncherdesktopwindowsdesktopcs)

[Presence source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Presence.cs)

## `avalonia/LGLauncher.Desktop/SocialAvatarImage.cs`

Reads static PNG and JPEG sources below 100,000 bytes. The chooser recommends a square source and the importer centre-crops, honours orientation, and resamples to a 128-pixel square. It sends only raw colour and alpha values, which carry no original metadata. Both the profile preview and titlebar draw those fixed pixels through the shared avatar view.

[Avatar importer](../../../avalonia/LGLauncher.Desktop/SocialAvatarImage.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Verification.cs`

Uses the in-memory HTTP contract fixture to exercise enrollment, recovery after lost responses, profile and avatar editing, sign-out, and sign-in with the copied number. It sends and accepts requests between two fixture accounts, checks all four presence labels, verifies game-start notification deduplication, and removes the friend through the confirmation dialog. It captures the titlebar, account menu, profile, and friends list at 730, 1230, and 1600 DIPs. Run the harness with `-SocialOnly`.

[Desktop fixture source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Verification.cs) · [Build and test guide](../build-and-tests.md)
