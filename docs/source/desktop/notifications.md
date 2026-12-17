# Notifications

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.Notifications.cs`

Community screenshot alerts open the game's full-page Community Hub using the existing Steam App ID.

The footer bell toggles a scrollable notification history above the current view. Mouse-wheel scrolling honors Reduce Motion. It shows the unread count for completed transfers, newly discovered games, available launcher updates, new RSS articles, and Social alerts available to the signed-in account. New events slide into the open flyout. When older entries leave the history, they slide out as the list resizes. Marking entries read keeps them in place. Switching accounts replaces the list immediately so private alerts never linger. The [shared row animation](operations.md) honors Reduce Motion. Selecting a row closes the flyout, marks it as read, and opens Files or Downloads, Discoveries, About, the RSS article, or the relevant Social view. **Mark all as read** clears the count and keeps the history open. The history stays in `notifications.json` in the active profile.

The discovery scanner records newly seen, unregistered executables, including ones found after restarting the launcher. A torrent can notify as soon as its verified payload is published, while it continues seeding.

A friend can opt to notify accepted friends when sharing a screenshot. The launcher scopes the alert to the signed-in recipient and opens the screenshot's Community Hub. [Community Hub notifications](community.md)

When a friend shares a community post or review, the alert opens that exact item. A Windows notification clicked while a launcher dialog is open waits for the dialog to close. The launcher loads the post through the existing authenticated viewer, which checks its current visibility. The history entry is scoped to the recipient's account and stores the destination IDs and sender name. [Post sharing](community.md#avalonialglauncherdesktoplaunchercommunitysharingcs)

The launcher records alerts when a friend starts playing, when a request arrives, and when the recipient accepts a request. Declining a request generates no alert. Friend alerts appear only while the recipient's social account is signed in with Social enabled. Selecting one opens Friends. The first refresh establishes the game activity baseline and can deliver recent request alerts. [Social presence](social.md#avalonialglauncherdesktoplaunchersocialpresencecs)

RSS compares the newest 4,096 distinct entries per feed with the last set observed by the notification history. It uses a prior cached snapshot to initialize that set. A feed without prior data establishes a baseline on its first refresh. RSS GUIDs and Atom IDs keep notifications tied to publisher entries when their links change or when multiple entries share a link. Entries without publisher IDs use their link, or their title and date when there is no link. The first refresh of an older cache carries previous observations forward when the cached title, publication date, and body identify the entry, including entries whose URLs have changed. A dated headline at the same URL can also identify an edited entry. New articles are matched against library titles off the UI thread using the parsed body text. When the article leaves the feed or several articles fit an older notification, the saved HTTP or HTTPS permalink opens using the existing browser preference.

The main window connects notifications to the transfer polling timer, discovery scanner, update checker, and RSS refresh. Fixture launches use in-app checks by default. Run `tests/Verify-AvaloniaMigration.ps1 -NotificationsOnly` to exercise the bell, live history updates, and navigation in isolation. Set `LG_LAUNCHER_VERIFY_WINDOWS_NOTIFICATIONS=1` in an interactive Windows session before running this check, the full migration fixture, or the Setup fixture to test shell submission and callback with a synthetic click.

[Notification view source](../../../avalonia/LGLauncher.Desktop/Launcher.Notifications.cs) · [History and title matching](../core.md#srclaunchernotificationscs)

## `avalonia/LGLauncher.Desktop/WindowsNotifications.cs`

Delivers Windows Shell notifications through the notification area for both Setup and portable builds. It queues new notifications while one is visible and honours Windows quiet time. Clicking a Windows notification while it is active restores the launcher and opens the related view. A notification that summarizes several events restores the window and opens the history flyout above the current view. The temporary Shell icon is removed on dismissal, expiry, or launcher shutdown. In-app history remains available after restart.

Friend alerts are scoped to their signed-in account. Signing out or turning off Social dismisses an active friend alert and suppresses the queued alerts.

[Windows notification source](../../../avalonia/LGLauncher.Desktop/WindowsNotifications.cs) · [Windows Shell notification API](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area)
