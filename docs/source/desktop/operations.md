# Footer fly-outs and Operations

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.FooterFlyout.cs`

Hosts the shared fly-out above the right side of the status bar. The Operations pulse icon and Notifications bell select the contents independently. Clicking the same icon, pressing Escape, or using Close dismisses the fly-out. Clicking elsewhere dismisses it and allows the underlying action to continue. A refresh keeps scroll position and restores focus to an action if it still exists. The browser uses a native popup window so the fly-out can appear above WebView2. Other views use Avalonia's overlay layer.

[Fly-out host](../../../avalonia/LGLauncher.Desktop/Launcher.FooterFlyout.cs) · [Notifications](notifications.md)

## `avalonia/LGLauncher.Desktop/Launcher.Operations.cs`

The Operations pulse icon shows the active count. The fly-out lists current work and up to 12 recent operations for the current launcher session. Archive and Unarchive add rows with the title, stage, progress, Cancel, and an estimated time remaining when enough progress is available. The estimate updates from elapsed time and reported progress. Preparation and final verification can show indeterminate progress. Cancel stops work before the library commit and lets the archive transaction reconcile its staging state. Dismissing the fly-out leaves the operation running. Files and Transfers protect paths involved in an active archive operation, and restarts wait for it to finish.

The Archives-only fixture exercises the footer action, a running operation, ETA, and cancellation. It captures the fly-out at narrow, typical, and wider supported sizes.

[Operations source](../../../avalonia/LGLauncher.Desktop/Launcher.Operations.cs) · [Game archives](archives.md)
