# Notifications

[Desktop source index](README.md)

## `avalonia/LGLauncher.Desktop/Launcher.Notifications.cs`

The status bar bell opens a history of completed transfers, newly discovered games, available launcher updates, and new RSS articles. The bell shows the unread count. Selecting a row marks it as read and opens Files or Downloads, Discoveries, About, or the RSS article. **Mark all as read** clears the count. The history stays in `notifications.json` in the active profile.

The discovery scanner records newly seen, unregistered executables, including ones found after restarting the launcher. A torrent can notify as soon as its verified payload is published, while it continues seeding.

When an accepted friend starts playing, the launcher records one alert for that event. Friend alerts appear only while the recipient's social account is signed in. Selecting one opens Friends. The account's first refresh establishes a baseline of already observed activity. [Social presence](social.md#avalonialglauncherdesktoplaunchersocialpresencecs)

RSS compares the newest 4,096 distinct entries per feed with the last set observed by the notification history. It uses a prior cached snapshot to initialize that set. A feed without prior data establishes a baseline on its first refresh. RSS GUIDs and Atom IDs keep notifications tied to publisher entries when their links change or when multiple entries share a link. Entries without publisher IDs use their link, or their title and date when there is no link. The first refresh of an older cache carries previous observations forward when the cached title, publication date, and body identify the entry, including entries whose URLs have changed. A dated headline at the same URL can also identify an edited entry. New articles are matched against library titles off the UI thread using the parsed body text. When the article leaves the feed or several articles fit an older notification, the saved HTTP or HTTPS permalink opens using the existing browser preference.

The main window connects notifications to the transfer polling timer, discovery scanner, update checker, and RSS refresh. Fixture launches use in-app checks by default. Set `LG_LAUNCHER_VERIFY_WINDOWS_NOTIFICATIONS=1` in an interactive Windows session before running the migration or Setup fixture to test shell submission and the native callback with a synthetic click.

[Notification view source](../../../avalonia/LGLauncher.Desktop/Launcher.Notifications.cs) · [History and title matching](../core.md#srclaunchernotificationscs)

## `avalonia/LGLauncher.Desktop/WindowsNotifications.cs`

Delivers Windows Shell notifications through the notification area for both Setup and portable builds. It queues new notifications while one is visible and honours Windows quiet time. Clicking a Windows notification while it is active restores the launcher and opens the related view. A notification that summarizes several events opens the history. The temporary Shell icon is removed on dismissal, expiry, or launcher shutdown. In-app history remains available after restart.

Friend alerts are scoped to their signed-in session. Signing out dismisses an active friend alert and suppresses that session's queued friend alerts.

[Windows notification source](../../../avalonia/LGLauncher.Desktop/WindowsNotifications.cs) · [Windows Shell notification API](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area)
