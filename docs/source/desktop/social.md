# Social Tools

[Desktop source index](README.md) · [Account design](../../superpowers/specs/2026-11-29-v0.2-social-accounts-design.md)

## `avalonia/LGLauncher.Desktop/Launcher.Social.cs`

Displays an optional **Social Tools** action in Settings when an HTTPS account service is configured through `LG_LAUNCHER_SOCIAL_URL`. Opening the signed-out form leaves the service idle until the player requests enrollment or submits their sign-in number. Enrollment displays the private number before activation and asks the player to confirm they saved it. The signed-in form loads the profile, edits its username and bio with the latest revision, and displays a separate friend code.

The launcher holds the bearer session in memory. Closing the form cancels pending enrollment and profile requests and clears the private number. Explicit sign-out clears the local session and attempts service-side revocation even if the form closes. A stale edit or an interrupted save response refetches the current profile so the player can review it before submitting again. Account activity leaves the saved local library untouched.

- **Depends on** the shared modal controls, the main window lifetime, and the [HTTPS account client](../core.md#srcsocialaccountsclientcs).
- **Used by** Settings and the isolated desktop fixture.

[Social Tools source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.cs)

## `avalonia/LGLauncher.Desktop/Launcher.Social.Verification.cs`

Uses the in-memory HTTP contract fixture to exercise opt-in, number display and activation, profile editing, recovery after a lost save response, and sign-out followed by sign-in. It checks that the local library file stays byte-for-byte equivalent and captures sign-in, enrollment, and the profile at 730, 1230, and 1600 DIPs. Run the harness with `-SocialOnly`.

[Desktop fixture source](../../../avalonia/LGLauncher.Desktop/Launcher.Social.Verification.cs) · [Build and test guide](../build-and-tests.md)
