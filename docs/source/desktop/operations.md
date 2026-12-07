# Footer fly-outs and Operations

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.FooterFlyout.cs`

Hosts the shared fly-out above the right side of the status bar. The Operations pulse icon and Notifications bell select the contents independently. With motion enabled, the fly-out slides up into place and slides down when dismissed. Clicking elsewhere passes input to the underlying control. Pressing Escape, clicking the same icon, and using Close return focus to the footer button. A refresh keeps scroll position and restores focus to an action if it still exists. Modal and view changes dismiss the host immediately. The browser uses a native popup window so the fly-out can appear above WebView2. Other views use Avalonia's overlay layer.

[Fly-out host](../../../avalonia/LGLauncher.Desktop/Launcher.FooterFlyout.cs) · [Notifications](notifications.md)

## `avalonia/LGLauncher.Desktop/Launcher.Operations.cs`

The Operations pulse icon shows the active count. The fly-out lists current work and up to 12 recent operations for the current launcher session. Archive and Restore add rows with the title, stage, progress, Cancel, and an estimated time remaining when enough progress is available. The estimate updates from elapsed time and reported progress. Preparation and final verification can show indeterminate progress. Cancel stops work before the library commit and lets the archive transaction reconcile its staging state. Dismissing the fly-out leaves the operation running. Files and Transfers protect paths involved in an active archive operation, and restarts wait for it to finish.

The Library folder section above the jobs shows the watch status and opens the existing folder management dialog. Rescan refreshes discoveries. The folder controls are disabled during update handoff. Startup and watcher scans appear as active work and update the latest library scan row without opening the fly-out or displacing archive history with repeated entries. Scans wait during gameplay. Cancel stops a pending or running scan and keeps the existing discovery results. **Items for review** in the footer continues to open Discoveries.

When **Pause archives during gameplay** is enabled, the stage reads **Paused during gameplay** once work reaches its checkpoint. The elapsed time stops until the job resumes, the estimate is hidden, and Cancel remains available.

The Archives-only fixture exercises slide-in and slide-out, dismissal, reopening during exit, reduced motion, a running operation, ETA, pausing, and cancellation. It captures the fly-out at narrow, typical, and wider supported sizes.

[Operations source](../../../avalonia/LGLauncher.Desktop/Launcher.Operations.cs) · [Game archives](archives.md)
