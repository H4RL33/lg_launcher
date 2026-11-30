# Social profile and titlebar menu

The signed-in profile widget sits beside the Windows caption controls and opens the launcher menu. It links to Profile and Friends views and separates Sign out from those links. The Friends view shows the player's shareable code. Settings remains the entry point for creating an account or signing in.

1. Extend the account client and its fixtures with optional avatar edits in the existing revision-checked profile save. Verify addition, removal, unchanged avatar on text edits, stale revisions, and session revocation.
2. Add the private Supabase avatar column and authenticated avatar response. Store only 128 by 128 RGBA derivatives. Keep the existing text-only contract compatible and verify the combined update in disposable PostgreSQL.
3. Add the shared rounded avatar view, capped local PNG and JPEG import, and titlebar navigation. Check the Profile and Friends routes, drop-down layout, sign-out, copy, and avatar round trips with the Windows fixture. Inspect enrollment and profile UI at narrow, regular, and wide sizes.

Avatar source files must be strictly below 100,000 bytes. The chooser recommends square images and accepts supported source images without a product limit on their width or height. The launcher centre-crops and resamples them for display. The service accepts the fixed derivative through the existing private profile RPC and serves it through the same bearer authorization.
