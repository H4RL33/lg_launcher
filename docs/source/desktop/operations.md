# Footer fly-outs and Operations

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.FooterFlyout.cs`

Hosts the shared fly-out above the right side of the status bar. The Operations pulse icon and Notifications bell select the contents independently. Each opening begins with a visible frame and the slide writes its position and opacity directly per frame. A reversal continues from the current position. Mouse-wheel scrolling uses the shared scroll helper, which honors Reduce Motion. Clicking elsewhere passes input to the underlying control. Pressing Escape, clicking the same icon, and using Close return focus to the footer button. A refresh keeps scroll position and restores focus to an action if it still exists. Modal and view changes dismiss the host immediately. The browser uses a native popup window so the fly-out can appear above WebView2. Other views use Avalonia's overlay layer.

[Fly-out host](../../../avalonia/LGLauncher.Desktop/Launcher.FooterFlyout.cs) · [Notifications](notifications.md)

## `avalonia/LGLauncher.Desktop/Launcher.Operations.cs`

The Operations pulse icon shows the active count. The fly-out lists current work and briefly retains the results of successful, failed, and canceled operations. Results expire after six seconds, including while the fly-out is closed. Archive and Restore add rows with the title, stage, progress, Cancel, and an estimated time remaining when enough progress is available. The archive estimate reflects time left to compress. It divides estimated TAR bytes remaining by the processing rate from the last ten seconds of completed frame reports. It waits for a usable sample, resets after a gameplay pause, and stops estimating when compression finishes or frame reports stall. Restore estimates continue to use elapsed time and reported progress. Preparation and final verification can show indeterminate progress. Quiet symbolic Pause or Resume and Cancel controls are available on active archive, restore, and move rows. Pausing waits for a safe checkpoint, and manual pause remains in effect when gameplay ends. Cancel stops work before the library commit and lets the archive transaction reconcile its staging state. Dismissing the fly-out leaves the operation running. Files and Transfers protect paths involved in an active archive operation, and restarts wait for it to finish.

Queued archives appear in execution order after active work. Drag a queued row's grip to change its priority, or focus it and use Up, Down, Home, or End. Cancel removes that request. Progress and elapsed time start when the archive starts.

The watch indicator at the bottom left opens the existing Library folder dialog, where Rescan refreshes discoveries. The indicator is disabled during update handoff. **Items for review** beside it opens Discoveries. Startup and watcher scans appear as active work and update the latest scan row without opening the fly-out. Scans wait during gameplay. Cancel stops a pending or running scan and keeps the existing discovery results.

When **Pause archives during gameplay** is enabled, the stage reads **Paused during gameplay** once work reaches its checkpoint. The elapsed time stops until the job resumes, the estimate is hidden, and Cancel remains available.

The Archives-only fixture exercises slide-in and slide-out, dismissal, reopening during exit, reduced motion, ETA, pausing, cancellation, and expiry of successful, failed, and canceled operations. It captures the fly-out at narrow, typical, and wider supported sizes.

[Operations source](../../../avalonia/LGLauncher.Desktop/Launcher.Operations.cs) · [Game archives](archives.md)

## `avalonia/LGLauncher.Desktop/Launcher.ArchiveQueue.cs`

Keeps Archive requests and their selected settings for the current launcher session. The queue starts at most one archive transaction at a time. A queued game can still be played and the queue waits if that game is first. Before each job starts, the launcher checks the current library entry, installation, managed mods, destination, and compression budget. An unavailable or changed game produces a failed result and the queue advances.

[Archive queue source](../../../avalonia/LGLauncher.Desktop/Launcher.ArchiveQueue.cs)

## `avalonia/LGLauncher.Desktop/Launcher.ArchiveQueue.Verification.cs`

The archive fixture pauses an active job, queues additional games, changes their order with the keyboard and a Windows pointer drag, and cancels a waiting game. It verifies that the first queued game waits while it is playing and that a changed installation fails before any files are moved. It captures Operations at three supported window widths.

[Queue verification source](../../../avalonia/LGLauncher.Desktop/Launcher.ArchiveQueue.Verification.cs)
