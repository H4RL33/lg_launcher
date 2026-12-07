# Friends and game presence

The Friends dialog reuses the shared modal, avatar, field, and button styles. It shows the player's shareable code, a request input, incoming and outgoing requests, and accepted friends. It offers a switch to stop sharing activity from this launcher. The titlebar username receives an optical vertical adjustment.

1. Extend the account client and fixtures with authenticated friend requests, acceptance, removal, roster synchronization, and friend avatar reads.
2. Add private Supabase relations and per-session presence. Serialize relationship changes and return private presence, avatars, and game-start events only to accepted friends. Verify expiry, revocation, caps, and ownership in disposable PostgreSQL before applying the migration.
3. Synchronize presence from the signed-in launcher. Report Playing from the existing tracked game session and Away from device inactivity. Refresh while the launcher runs and use existing in-app and Windows notifications for newly observed game starts.
4. Exercise sending, accepting, removing, status changes, sharing preferences, and notification deduplication through the HTTP and Windows fixtures. Check the Friends dialog, titlebar widget, and menu at narrow, typical, and wide sizes. Deploy the approved update and smoke-test two disposable hosted accounts.

Activity sharing starts enabled for accepted friends. The player can turn it off in Friends. The launcher shares a game title and presence state, and uses a per-play ID to deduplicate game starts. The service expires inactive publishers, and the receiver establishes a baseline when it signs in.
