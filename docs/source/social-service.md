# Hosted Social Tools accounts

[Source map](README.md) · [Desktop accounts](desktop/social.md) · [Account design](../superpowers/specs/2026-11-29-v0.2-social-accounts-design.md) · [Proof-of-work benchmark and plan](../superpowers/plans/2026-11-30-social-proof-of-work.md)

The Loosey Accounts project hosts the v0.2 enrollment, profile, friends, and presence routes. The launcher uses `https://ixmedxkwhustkwcbzttc.supabase.co/functions/v1/social/` by default. It contacts the service when restoring a remembered session or when a player chooses to enroll or sign in. Override it with `LG_LAUNCHER_SOCIAL_URL` when pointing a development build at another HTTPS account service. The in-memory account fixture runs independently of Supabase.

The launcher solves a proof-of-work challenge before UIN reservation and sign-in. Account creation then activates the offer and displays the new number after the server confirms the session. An unactivated offer expires automatically. Windows builds with protected storage request remembered sessions by sending `X-Loosey-Remember-Session: 1` on activation and sign-in. Apply the remembered-session migration and deploy the updated Edge Function before distributing a build that relies on indefinite sign-in.

`GET /v1/me/storage` returns `{ usedBytes, limitBytes }` for the account identified by the live bearer. It uses the same session refresh, admission checks, and private response headers as `GET /v1/me`. The 1,000,000,000-byte limit covers shared screenshots, avatar pixels, usernames and bios, profile banners, post content and media, comments, and retained review revisions. Content writes that would increase usage beyond the limit return `409` with `storage_quota_exceeded`.

## `supabase/functions/social/index.ts`

Starts the Edge Function and supplies its server-only environment variables to the handler. Set `LOOSEY_SOCIAL_POW=off` to disable challenge issuance and return new clients to the existing legacy limits. Apply the admission migration before deploying the function with proof enabled. [Edge Function entry point](../../supabase/functions/social/index.ts)

## `supabase/functions/social/handler.ts`

Parses and bounds request bodies, validates profile text and revision headers, generates enrollment credentials and bearer tokens, and submits digests to the database. Supabase delivers the client IP through Cloudflare's `CF-Connecting-IP` header. Admission uses keyed digests of the normalized source and its IPv4 /24 or IPv6 /64 network. Keep the function behind that managed ingress. The handler charges separate admission limits before issuing a challenge or verifying a submitted proof. A verified proof contributes only replay metadata to the credentials RPC. The database RPC uses the project's injected server credentials. The launcher sends its opaque session bearer with owner requests. Responses use `no-store, no-transform` so the gateway preserves the strong ETag needed for the next profile edit.

Configure `LOOSEY_UIN_HMAC_KEY` as a random 32-byte value encoded with 64 hex characters in Edge Functions → Secrets. Keep a protected copy separate from Postgres backups. Restore that value alongside the database when recovering the service. A replacement key requires a coordinated credential-version migration because the existing verifier rows cannot recreate the original numbers. [Edge Function environment variables](https://supabase.com/docs/guides/functions/secrets) · [Cloudflare client IP headers](https://developers.cloudflare.com/fundamentals/reference/http-headers/#cf-connecting-ip)

[Request handler](../../supabase/functions/social/handler.ts)

The handler also dispatches signed-in JSON commands sent to `POST /v1/community/catalogue`, `POST /v1/community/reviews`, `POST /v1/community/posts`, and `POST /v1/community/shares`. It limits streamed bodies to 2,700,000 bytes, 64 KiB, 4,050,000 bytes, and 1 KiB respectively. The database receives the session digest and network admission scope from the handler. The handler returns the public result with private cache headers.

## `supabase/functions/social/language_filter.ts`

Masks matching terms with asterisks before saving user-entered display text. It covers profile names and bios, game titles shared in presence, community posts, poll labels, comments, review text and optional context, and submitted catalogue titles and platforms. The filter matches whole words from a curated English list. The comparison folds Unicode compatibility characters and handles common number substitutions and punctuation between letters. Other text keeps its original spelling and punctuation.

The database still validates the stored fields and charges their retained bytes. Poll choices must stay distinct after masking. Account IDs, review revisions, Steam metadata, and private catalogue notes follow their existing paths. The filter applies to new writes. Existing records and image content retain their original content. [Language filter](../../supabase/functions/social/language_filter.ts)

## `supabase/functions/social/language_filter_test.ts`

Runs the write routes with a fixture transport and checks that shared text is masked while valid word substrings, request and revision IDs, trust boundaries, and private moderator notes retain their expected values. Run `deno test supabase/functions/social/language_filter_test.ts` from the repository root. [Language filter tests](../../supabase/functions/social/language_filter_test.ts)

## `supabase/functions/social/proof.ts`

`POST /v1/challenges` accepts an action of `reserve` or `signin`. Sign-in supplies the private number over HTTPS for canonicalization and binding. The version-one token encodes a random seed and expiry for two minutes. Its server-keyed signature binds it to the action, source digest, configured difficulty, and canonical sign-in number when applicable. The token itself omits the number. The launcher sends this token and 32 winning counters in the subsequent enrollment or sign-in request. The service verifies the signature, expiry, and chained SHA-256 results before the private RPC can grant the verified allowance. A rejected, expired, or reused proof receives HTTP `409`.

[Proof issuance and verification](../../supabase/functions/social/proof.ts) · [Benchmark and byte layout](../superpowers/plans/2026-11-30-social-proof-of-work.md)

## `supabase/functions/social/index_test.ts`

Checks the HTTP boundary with a fixture RPC. Run it from the repository root with `deno test supabase/functions/social/index_test.ts`. [Handler tests](../../supabase/functions/social/index_test.ts)

## `supabase/config.toml`

Supabase JWT verification is disabled for this function. The launcher uses the account service's own opaque tokens. The database derives the owner from a live session for each profile request. Enrollment issuance, activation, and sign-in use database admission limits.

[Function configuration](../../supabase/config.toml)

## `supabase/migrations/20261129235018_loosey_social_accounts.sql`

Creates the private tables for accounts, UIN verifiers and pending offers, session digests, and admission counters. Row-level security is enabled on the tables. Only the Supabase service role can execute the exposed RPC and its helpers. The database serializes enrollment activation, session issuance, and revision-checked profile edits. Offers expire after ten minutes. A session expires after an hour of inactivity or 24 hours after issuance. An account can have up to eight live sessions. Sign out to revoke a session immediately. Rate-limit counters use 15-minute windows, with separate pools for enrollment and sign-in versus authenticated requests.

[Account schema](../../supabase/migrations/20261129235018_loosey_social_accounts.sql)

## `supabase/migrations/20261129235029_schedule_loosey_account_retention.sql`

Enables Supabase Cron and schedules a bounded cleanup of expired offers, sessions, and admission buckets each minute. Rows become unusable as soon as they expire and are removed in batches. Check the `loosey-social-expire-accounts` job in Supabase Cron after deployment. [Supabase Cron setup](https://supabase.com/docs/guides/cron/install)

[Retention schedule](../../supabase/migrations/20261129235029_schedule_loosey_account_retention.sql)

## `supabase/migrations/20261130071221_loosey_social_profile_avatars.sql`

Adds one nullable, size-constrained avatar column to the private profile row. The owner can read the fixed RGBA pixels through `GET /v1/me/avatar`. An optional `avatar` value in the existing revision-checked profile patch replaces the derivative. JSON null removes it. Omission leaves it intact. Profile text and avatar changes share one transaction and revision. Only the signed-in owner can retrieve pixels. The service receives the desktop's derivative and bounds the encoded request before parsing.

[Private avatar migration](../../supabase/migrations/20261130071221_loosey_social_profile_avatars.sql)

## `supabase/migrations/20261130073501_loosey_social_friends.sql`

Adds private rows for friendship requests, session presence, and game starts. The relationship transaction accepts only the recipient and lets either participant remove it. The friends RPC uses the existing signed-in owner checks. The roster, presence, and game events require an accepted relationship. Presence expires after 90 seconds. Recent game alerts require live sharing and a friendship that was accepted before the game start.

The Edge Function accepts `POST /v1/friends/requests`, `POST /v1/friends/accept`, `POST /v1/friends/remove`, and `POST /v1/friends/sync`. Friend avatar reads use the relationship ID in `GET /v1/friends/{id}/avatar`. Sync publishes this launcher's current status and reads the player's roster and recent events. Sync has independent admission buckets, so regular heartbeats leave the profile and sign-out allowance available.

[Friends migration](../../supabase/migrations/20261130073501_loosey_social_friends.sql)

## `supabase/migrations/20261130075723_loosey_social_request_alerts.sql`

Extends `GET /v1/friends/{id}/avatar` to both participants in an active pending or accepted relationship. Pending rows include `hasAvatar` and `avatarRevision`. Removal revokes access. Pending relationships do not expose game activity or presence.

Sync returns `requestEvents` newest first. A new incoming request appears only for its recipient. An acceptance appears only for the original sender. Events are available for seven days while the relevant relationship exists. Declines, cancellations, and removals produce no events. Existing rows avoid retroactive alerts when this migration is applied. Accepting an existing pending request still generates an event for its sender. The Edge Function supplies an empty array when paired with the earlier migration. [Request alerts migration](../../supabase/migrations/20261130075723_loosey_social_request_alerts.sql)

## `supabase/migrations/20261130091436_loosey_social_proof_admission.sql`

Consumes each verified proof nonce atomically in the same private RPC as the protected operation. A handled failure still consumes the proof. Activation of a proof-backed offer uses the same expanded allowance after matching the live offer and UIN verifier. Expired nonce rows are pruned through the existing retention schedule.

The following limits count requests in 15-minute windows. Proof-backed reservation, automatic activation, and sign-in share their source and network buckets. The reservation and activation source sublimits apply separately to each action. Clients without proofs use the legacy source and network allowances. Both paths share the global and per-UIN ceilings.

| Allowance | Legacy | Verified proof |
| --- | ---: | ---: |
| Source | 10 | 40 |
| Network | 60 | 180 |
| Reservation or activation per source | 5 | 20 |
| Global credentials requests | 500 | Shared |
| Global reservation or activation | 100 per action | Shared |
| UIN candidate | 5 | Shared |

Challenge issuance and proof verification each have independent limits of 80 per source, 360 per network, and 1,000 globally. All rate denials provide `Retry-After`. Session maintenance and Friends keep their existing admission paths.

[Proof admission migration](../../supabase/migrations/20261130091436_loosey_social_proof_admission.sql)

## `supabase/migrations/20261130183912_loosey_numeric_friend_codes.sql`

Assigns a unique nine-digit shareable code to every present and future account. The database uses a non-cycling sequence mapped across the nine-digit range and checks uniqueness. Existing codes continue to resolve to the same accounts. Numeric lookup runs after session authentication and the existing per-account friend-request rate limit.

Apply the migration before deploying the updated Edge Function. The client requests the numeric response with `X-Loosey-Friend-Code: 9-digit`. The Edge Function uses that format for the signed-in profile and all three roster lists. Earlier clients receive the format they understand. The signed-in profile also receives its original notification identity to preserve local alerts during the upgrade.

[Numeric friend-code migration](../../supabase/migrations/20261130183912_loosey_numeric_friend_codes.sql)

## `supabase/migrations/20261205140925_loosey_remembered_sessions.sql`

Issues a bearer with an indefinite lifetime when the client requests a remembered session. PostgreSQL stores infinity for both validity times, and the response uses a year-9999 expiry that existing v1 clients can parse. Older clients and earlier sessions keep their original expiry rules. A remembered session counts toward the existing eight-session limit. If every slot holds a remembered session, issuance returns `409 session_limit_reached` until a session is revoked. Signing out removes only the presented bearer.

The hosted Loosey Accounts migration history records this SQL as `20261205142254_loosey_remembered_sessions`, the version assigned by the Supabase migration connector. Treat that version and the repository file as the same migration when checking deployment history.

[Remembered-session migration](../../supabase/migrations/20261205140925_loosey_remembered_sessions.sql)

## `supabase/tests/accounts.ts`

The remembered-session fixture also exercises the new migration through the real HTTP handler and checks the bearer after a simulated 30 idle days, after revocation, and at the concurrent-session limit.

Drives the Edge Function against an ephemeral PostgreSQL database using PGlite. It checks public role isolation, enrollment and sign-in, per-account profile ownership, strong revisions, atomic avatar updates, revocation, and the distributed candidate allowance. Run it from the repository root with Deno.

```powershell
deno test --allow-read --no-lock supabase/tests/accounts.ts
```

For a hosted smoke test, confirm unauthenticated profile access returns `401`. Use disposable accounts to verify the enrollment, profile, sign-in, and sign-out flow. Confirm stale edits return `412` and a revoked bearer immediately returns `401`. Check Security Advisor and the Cron job after applying migrations. Keep credentials out of tool output and test artifacts.

[Database integration test](../../supabase/tests/accounts.ts)

## `supabase/tests/friends.ts`

Runs the real Friends Edge routes and migrations against disposable PostgreSQL. It covers pending and accepted avatar permissions, request-alert delivery, migration compatibility, status expiry, game-start deduplication, and revocation. It migrates populated accounts and checks both friend-code formats, notification identity, and mixed-version rosters. Run `deno test --allow-read --no-lock supabase/tests/friends.ts` from the worktree root.

[Friends datastore integration](../../supabase/tests/friends.ts)

## `supabase/tests/proof_admission.ts`

Exercises proof admission on disposable PostgreSQL with both legacy and verified requests. It checks the expanded allowance, shared global and candidate ceilings, one-use proofs across handled failures, expiry, proof-backed activation, and row permissions. Run `deno test --allow-read --no-lock supabase/tests/proof_admission.ts` from the worktree root.

[Proof admission checks](../../supabase/tests/proof_admission.ts)

## `supabase/functions/social/game_activity.ts`

`POST /v1/games/activity` with `steamAppId` returns the selected game's `players` and `activities`. A write supplies up to 32 `events` as App ID and milestone pairs, a boolean `sharing`, or both when enabling sharing. The Edge Function bounds the JSON and validates App IDs and milestone kinds before forwarding the authenticated command. Responses have the same private cache policy as other friend data.

[Game activity request validation](../../supabase/functions/social/game_activity.ts)

## `supabase/migrations/20261130183918_loosey_game_activity.sql`

Grants the service role a dedicated RPC for matching game activity to the signed-in player's current accepted relationships. A peer who shared play appears in the roster while that relationship remains accepted. The feed displays up to 16 milestones posted since the current relationship was accepted. The database stores one addition and one play milestone per account and App ID, with timestamps set by the service. Session revocation ends the sender's access. Ordinary sign-out preserves the already shared milestones for current friends.

Disabling sharing removes stored activity and blocks uploads from other sessions of the account until an explicit enable. The RPC serializes an account's writes with its opt-out and checks session validity and admission limits. The underlying tables stay private with RLS enabled. [Game activity migration](../../supabase/migrations/20261130183918_loosey_game_activity.sql) · [Database permissions](https://supabase.com/docs/guides/api/securing-your-api)

## `supabase/tests/game_activity.ts`

Exercises the real Edge route and datastore on disposable PostgreSQL. It checks Steam App ID isolation, pending and accepted friends, deduplication, opt-out and re-enable, revocation, and private function grants. Run `deno test --allow-read --no-lock supabase/tests/game_activity.ts` from the worktree root.

[Game activity integration](../../supabase/tests/game_activity.ts)

## `supabase/functions/social/screenshots.ts`

The Community Hub groups posts by positive Steam App ID. Screenshot routes use the same opaque session bearer as the rest of Social Tools. The service returns metadata and streams authorized image downloads with `no-store, no-transform` headers. The launcher receives the screenshot ID and media type. The Storage bucket and its credentials are server-managed.

| Method and path | Result |
| --- | --- |
| `GET /v1/community/games/{steamAppId}/screenshots` | Up to 40 visible posts in newest-first order and a `nextBefore` cursor. Pass the cursor as the `before` query parameter to continue. |
| `POST /v1/community/games/{steamAppId}/screenshots` | Shares a bounded raw `image/avif` or `image/jxr` body. Optional `visibility` defaults to `friends` and optional `notifyFriends` defaults to `false`. Returns the published screenshot. |
| `GET /v1/community/games/{steamAppId}/screenshots/{id}/image` | Reads the encoded bytes of a visible screenshot. |
| `PATCH /v1/community/games/{steamAppId}/screenshots/{id}` | The owner changes the `visibility` field to `friends` or `public`. |
| `DELETE /v1/community/games/{steamAppId}/screenshots/{id}` | The owner removes the screenshot from the hub and releases its bytes after Storage confirms deletion. |
| `GET /v1/community/screenshot-notifications` | Lists up to 40 requested screenshot notifications from current friends who were already friends at publication, for seven days. |

The response identifies screenshot posts with `kind: "screenshot"`. `friends` posts require ownership or a currently accepted friendship. `public` posts are visible to signed-in Community Hub users. Friend removal immediately drops access on the next friends-only image or notification request. The image upload accepts still AVIF and JPEG XR containers. JPEG XR bytes pass through unchanged so a Windows HDR capture keeps its original encoding. The server applies no tone mapping or transcoding. [Screenshot handler](../../supabase/functions/social/screenshots.ts) · [Microsoft HDR capture guidance](https://learn.microsoft.com/en-us/windows/win32/direct3darticles/high-dynamic-range)

Upload clients can send a UUID in `Idempotency-Key` and keep it across retries of the same share. A repeated key for the same account returns the original post while it exists. Changing the image bytes, game, format, or original share settings for that key returns `409` with `screenshot_upload_conflict`. If the original request reserved space and Storage has yet to confirm the complete object, the repeat returns `409` with `screenshot_upload_pending`. Once the object exists with the expected size and media type, the retry can publish it. Each object path receives at most one upload.

## `supabase/migrations/20261130183915_loosey_community_screenshots.sql`

Creates the private `loosey-screenshots` bucket and screenshot metadata. The Edge Function reserves measured bytes through a server-only RPC before writing a new object. The [account storage migration](#supabasemigrations20261130183921_loosey_account_storage_quotasql) applies the shared quota for this account's content. The per-object limit is 6,000,000 bytes. Storage provider failures return `503 unavailable`. [Upload limits](https://supabase.com/docs/guides/storage/uploads/file-limits) · [Standard uploads](https://supabase.com/docs/guides/storage/uploads/standard-uploads)

An upload stays hidden until Storage records the reserved size and media type and the service publishes the post. Deletion hides the post before removing the object. The RPC reads Storage object metadata to confirm removal before releasing the reservation. Failed and interrupted writes stay charged until a later valid upload reclaims them after a ten-minute staging window. The same bounded cleanup retries interrupted deletions. When operating a preview with very little upload traffic, operators can examine old staging or deleting rows through the database and remove corresponding objects through the Storage API before releasing the metadata. Keep bucket versioning disabled so object deletion releases its bytes. [Screenshot migration](../../supabase/migrations/20261130183915_loosey_community_screenshots.sql) · [Storage deletion](https://supabase.com/docs/reference/javascript/storage-from-remove)

## `supabase/tests/community_screenshots.ts`

Exercises the screenshot handler against a disposable PGlite database and a fixture Storage transport. It checks bucket and RPC role isolation, Steam App ID scoping, moderation by the owner, acceptance and revocation, notification timing, same-timestamp pagination, byte measurement, independent account limits, interruption recovery, and idempotent uploads. Run it from the repository root.

```powershell
deno test --allow-read --no-lock supabase/tests/community_screenshots.ts
```

For a hosted verification, apply the migration to the disposable or explicitly authorized Supabase project and confirm that its global limit accommodates the bucket. Share a real AVIF and a Windows HDR JPEG XR using disposable accounts. Change visibility and remove the friendship while testing image reads as the other account. Confirm the object disappears from the bucket after the owner deletes the share. [Screenshot integration fixture](../../supabase/tests/community_screenshots.ts)

## `supabase/migrations/20261130183921_loosey_account_storage_quota.sql`

Backfills the per-account counter from existing profiles and every screenshot reservation. Profile writes account for the net change in saved username, bio, and avatar pixels in the same transaction as the profile revision. Screenshots charge their encoded byte length at reservation, keep it while staging, ready, or deleting, and release it only after Storage confirms removal. A retry of an existing upload keeps its original reservation.

Account-row locks serialize changes to an owner's usage. Multi-account cleanup takes those locks in account ID order. For future user-generated content, count stored UTF-8 or binary payload bytes and apply the net change with `social_private.adjust_account_storage` inside the same transaction as the content mutation. Reserve before an external object write and release after removal. [Account storage migration](../../supabase/migrations/20261130183921_loosey_account_storage_quota.sql)

## `supabase/tests/storage_quota.ts`

Applies the account storage migration after seeding an existing profile and screenshots. It checks the exact byte boundary, UTF-8 and avatar accounting, independent account usage, competing profile and screenshot operations, profile revisions, and capacity released by deletion. Run it from the repository root. [Storage quota fixture](../../supabase/tests/storage_quota.ts)

```powershell
deno test --allow-read --no-lock supabase/tests/storage_quota.ts
```

## `supabase/migrations/20261208100000_loosey_community_catalogue.sql`

Creates stable UUID game identities, optional unique Steam App IDs, aliases, and a private submission queue. The migration seeds a game identity for each Steam App ID referenced by an existing screenshot. The screenshot routes continue to use their original App IDs. Catalogue searches return up to 30 title or alias matches with platform and release year when available.

The catalogue command supports `resolve` by `gameId` or `steamAppId`, `search` by `query`, `submit` with `title` and optional `platform`, `releaseYear`, and `notes`, and `status` by `submissionId` for the original requester. A retry of the same pending title, platform, and year returns its original submission ID. Separate requesters retain independent statuses. The shared Community Hub admission checks a live bearer, extends its idle window, and applies global, network, source, and account limits before a command runs.

For a Steam App ID, the handler uses the cached catalogue entry when its metadata is available. A new App ID or a legacy screenshot placeholder triggers a bounded HTTPS request to the Steam Store. The response must confirm the exact requested App ID. The service stores the confirmed name and, when available, its short description and release date. Legacy clients can still send their title hint. A legacy placeholder remains usable while Steam has no metadata, and a new App ID with no matching listing returns `404 steam_game_not_found`.

Operators review the queue through the service-role-only `public.loosey_catalogue_moderation_v1` RPC. Call it with `{"action":"pending"}` for up to 50 oldest requests. Pass the `submissionId` with `approve` to create an entry, `match` and a `gameId` to associate an existing entry and add the submitted title as an alias, or `reject` to close the request. A duplicate approval returns `409 game_already_exists`. Resolve it with `match` after checking the game. Approved and matched entries become available to the requester by UUID. [Catalogue migration](../../supabase/migrations/20261208100000_loosey_community_catalogue.sql)

## `supabase/migrations/20261208100001_loosey_community_reviews.sql`

Stores one review per account and game with a current revision and its prior revisions. Each save appends the title, body, verdict, and any optional review context, advances the current revision, and accounts for the retained bytes in one transaction. Existing reviews require the latest UUID in `expectedRevision`. Stale writes return `412 revision_conflict`. Visibility can be `private`, `friends`, or `public`. Reads and history use the current audience. The game summary counts the latest verdict from each public review.

`list` takes a `gameId` and returns visible reviews and the public summary. `own` takes a `gameId`, and `read` takes a `reviewId`. `history` takes a `reviewId`. List and history return up to 40 rows. Pass the returned `nextBefore` cursor as `before` for the next page. `sync` advances the author's opted-in current total without appending a revision. `redact` removes selected optional fields from all of the author's saved revisions and releases their stored bytes. Redacting current playtime also disables its live share. `delete` removes the review and history and releases their retained bytes. [Review migration](../../supabase/migrations/20261208100001_loosey_community_reviews.sql)

## `supabase/tests/community_catalogue_reviews.ts`

Runs the catalogue and review Edge routes against disposable PGlite and an injected Steam Store transport. It exercises legacy screenshot mapping and fallback, Steam metadata confirmation and caching, service-role isolation, duplicate requests and aliases, current review visibility, stale saves, privacy redaction, live playtime, and quota reclamation.

```powershell
deno test --allow-read --no-lock supabase/tests/community_catalogue_reviews.ts
```

[Catalogue and review integration fixture](../../supabase/tests/community_catalogue_reviews.ts)

## `supabase/functions/social/community_media.ts`

Accepts the existing base64 post image and banner payloads, validates their formats, then uploads the measured bytes through the Supabase Storage API. The posts RPC provides temporary reservations and authorizes reads. The handler converts authorized downloads back to the existing base64 response and keeps object IDs and server credentials inside the service. The private `loosey-community-media` bucket uses Supabase Storage's S3-compatible backing store. Supabase manages the bucket and its credentials.

[Community media handler](../../supabase/functions/social/community_media.ts)

The catalogue uses the same staged reservation and object transport for AVIF artwork offers. The database receives descriptors with size, MIME type, and digest. Only the private Storage transport receives the image bytes.

## `supabase/functions/social/encoding.ts`

Encodes request and media digests as lowercase hexadecimal and converts bounded Community images between bytes and base64. The base64 helpers use Web APIs available on the hosted Deno 2.1 runtime. Decoding accepts ASCII whitespace and requires canonical padding and zero trailing bits. Deploy the updated Social Edge Function to enable this compatibility fix for post attachments, profile banners, and catalogue artwork. It requires no database migration. [Service encoding helpers](../../supabase/functions/social/encoding.ts)

## `supabase/migrations/20261208110000_loosey_community_posts_profiles.sql`

Provides the service-only `loosey_posts_v1` RPC for `POST /v1/community/posts`. The Edge Function derives the account from the opaque bearer. The database verifies the session, applies admission limits, and filters each post, review discussion, and attachment through its current audience. Public posts and profiles require a signed-in viewer. Friends-only content requires ownership or a current accepted friendship.

| Action | Request and result |
| --- | --- |
| `list` | Send the canonical `gameId` and optionally `before`. Returns up to 30 visible posts in newest-first order. Pass `nextBefore` from the previous response to continue. |
| `create` | Send `gameId`, `requestId`, `kind`, `title`, `body`, `visibility`, and any `images` or poll `options`. Repeating the same request ID and normalized content returns the existing post. |
| `read` | Send `postId`. Returns `post` or `review` with its `comments` in chronological order. |
| `comment` | Send `postId` and `body`. Returns the added comment. A thread holds up to 200 comments. |
| `vote` | Send `postId` and a zero-based `option`. Returns the post with aggregate results and the viewer's vote. A repeat for the same choice succeeds without adding another vote. |
| `visibility` | Send `postId` and `visibility`. Returns the updated post if the caller owns it. |
| `delete` | Send `postId`. The owner removes the post, its attachments, poll, and comments. |
| `media` | Send `postId` and a zero-based image `index`. Returns `mediaType` and base64 `data` for an authorized attachment. |
| `profile` | Send an optional `profileId` or an accepted `relationshipId` to view another account's profile. Omit both to view your own. |
| `profile_settings` | Set `playedAudience`, `activityAudience`, and `friendsAudience` to `private`, `friends`, or `public`. Send an AVIF `banner` to replace it, null to remove it, or omit the field to keep it. |
| `played` | Send a canonical `gameId` and optional `playSegments` with UTC `startUtc` and `endUtc` intervals. The service keeps the last 12 game entries and returns the newest three in profiles. Private accounts discard play submissions. Switching recent games to private clears the stored list. |

A text post can hold one image. A gallery holds one to three ordered images. Each image is limited to 1,000,000 decoded bytes and accepts still AVIF or JPEG XR. Polls contain two to six distinct choices. The existing screenshot route continues to serve legacy posts. Post text, poll labels, attachments, comments, and profile banners count toward the existing account storage limit. PostgreSQL keeps media metadata and reserves capacity before the upload. A post or banner can use its media only after Storage confirms the reserved objects have the expected sizes and media types. Post retries reuse the same staging batch while its five-minute lease is open.

Deleting or replacing content retires its Storage objects. Community media mutations retry deletion of retired and expired staged objects in bounded batches through the Storage API. Account quota stays charged until Supabase confirms object removal. Post text, poll labels, and deleted comments release their quota when their rows are removed.

Profile sections default to private. Published activity returns links to posts, reviews, comments, and polls only while the viewer can access the underlying content. The `activityKind` field distinguishes authored posts, reviews, comments, and poll votes. Poll activity leaves out the selected answer. Profile friends entries carry account IDs. A profile's optional avatar payload contains the existing raw RGBA derivative and requires ownership or an accepted friendship. Banner data is available to signed-in profile viewers.

Recent rows include a Steam App ID when available. The service clips tracked intervals to the current 14-day window and merges overlaps so retries and multiple devices cannot double-count the same interval. Older entries without submitted intervals omit the playtime total. A row includes the profile owner's review ID when its audience permits the current viewer.

[Posts, discussions, and profiles migration](../../supabase/migrations/20261208110000_loosey_community_posts_profiles.sql)

## `supabase/migrations/20261208130000_loosey_community_catalogue_artwork.sql`

The hosted Loosey Accounts project applied the four community migrations in order before deploying Social Edge Function version 13. Supabase recorded their hosted versions as `20261208080339` (catalogue), `20261208080346` (reviews), `20261208080352` (posts and profiles), and `20261208080403` (catalogue artwork). Match hosted names to the corresponding repository filenames when checking migration status. Social version 14 includes masked text on new writes and the profile response's opt-out of legacy banner media.

Links the catalogue's banner and logo slots to the private Community Media bucket. A catalogue `submit` command may include a `requestId` and optional `banner` and `logo` AVIF objects. Each object has a `mediaType` and base64 `data` field. The service charges staged bytes to the submitting account. A request becomes pending after every offered object has been stored. Repeated requests for the same pending selection return the original submission ID.

The moderator queue reports `hasBanner` and `hasLogo` for each pending request. Service operators can call `loosey_catalogue_moderation_v1` with `action: "artwork"`, the `submissionId` and a `kind` of `banner` or `logo` to obtain its private Storage descriptor. Use the authenticated Storage object endpoint for the review. When approving or matching, include an explicit selection such as `artwork: ["banner"]` to publish that image to an empty slot. Rejecting a request or leaving an image unselected retires the corresponding object. Storage reconciliation releases the original account's charge when it confirms removal.

Canonical game responses report `hasBanner` and `hasLogo`. Signed-in clients can read approved artwork through the catalogue `artwork` action with the canonical `gameId` and `kind`. These requests return the bounded media object with private cache headers. [Catalogue artwork migration](../../supabase/migrations/20261208130000_loosey_community_catalogue_artwork.sql)

## `supabase/migrations/20261210091617_loosey_community_profile_visibility.sql`

Adds viewer-specific `canViewRecentlyPlayed`, `canViewActivity`, and `canViewFriends` flags to the profile response. The service uses the same owner and audience checks for the flags and the arrays. A shared section can return an empty array with a true flag. A withheld section returns an empty array with a false flag. The migration replaces the existing private profile function and preserves its grants and the public RPC contract. Apply the migration to supply these fields to the desktop. The existing Edge Function passes them through. [Profile visibility migration](../../supabase/migrations/20261210091617_loosey_community_profile_visibility.sql)

The profile request accepts the unused null `profileId` sent by earlier launchers when opening a profile through an accepted relationship. A request may provide one non-null selector.

The hosted Loosey Accounts project records this migration as `20261210104440_loosey_community_profile_visibility`, the version assigned by the Supabase migration connector.

## `supabase/migrations/20261210130529_loosey_profile_active_communities.sql`

Adds an `activeCommunities` array to the posts RPC's profile response. It includes up to six canonical game IDs and titles, with a `steamAppId` when available. The existing Community activity audience controls access. The service counts the profile owner's posts, latest review revisions, and comments in the 90 days ending at the request time. Each post or review must be readable by the viewer. A comment inherits access from its current post or review thread. Poll votes contribute no count. Games sort by event count, then most recent visible event, then ascending game ID.

Shared sections with zero qualifying events and withheld sections both return an empty array. The existing `canViewActivity` flag distinguishes them. The older `activity` field remains available to earlier clients, and the existing Edge Function passes the ranking through. [Profile active communities migration](../../supabase/migrations/20261210130529_loosey_profile_active_communities.sql)

## `supabase/tests/community_posts_profiles.ts`

Exercises the community posts route through the real Edge handler and migrations on a disposable PostgreSQL database with a fixture Storage API. It verifies service-only execution, visibility and media validation, upload recovery, expired object cleanup, comment and poll permissions, review discussions, profile audiences, ranked communities, and storage quota changes. The fixture disables the newer typed-array codecs on newer Deno versions so it covers the hosted runtime's media path. The same fixture can be run with Deno 2.1.4 and `--no-check` to use its runtime with these TypeScript sources.

```powershell
deno test --allow-read --no-lock supabase/tests/community_posts_profiles.ts
```

[Community posts and profiles fixture](../../supabase/tests/community_posts_profiles.ts)

## `supabase/migrations/20261210130728_loosey_community_share_events.sql`

Stores private notification references when a player shares a community post or review with an accepted friend. The service derives the sender and recipient from the live bearer and selected relationship. It checks both accounts' access to the original item before sending and when the recipient polls. Removing the friendship or deleting the original item removes its notices. Visibility changes hide notices while either account has lost access to the item.

`POST /v1/community/shares` accepts a JSON body of at most 1 KiB. Send with `{"action":"send","relationshipId":"<uuid>","postId":"<uuid>","kind":"post"}` and use `review` for a review. Send returns HTTP `204`. Repeating a send for the same item and friend within seven days preserves the original notice. The route uses Community admission and counts sends separately with a limit of 30 per account per 15-minute window.

Poll with `{"action":"list"}`. The response is `{"events":[{"id":"<uuid>","gameId":"<uuid>","postId":"<uuid>","kind":"post","username":"<sender name>"}]}` with up to 100 notices, newest first. The game ID comes from the original content. To open it, clients use the existing authenticated Community read flow. Only the service role can call the invoker RPC. [Community share events migration](../../supabase/migrations/20261210130728_loosey_community_share_events.sql)

## `supabase/migrations/20261210130737_schedule_loosey_community_share_retention.sql`

Registers the `loosey-social-expire-community-shares` Supabase Cron job. It deletes up to 1,000 expired notification rows each minute. Seven-day expiry applies to polling even between cleanup runs. Apply both migrations before deploying the updated Social Edge Function. [Share retention schedule](../../supabase/migrations/20261210130737_schedule_loosey_community_share_retention.sql)

## `supabase/tests/community_shares.ts`

Exercises the hosted shares contract through the real Edge handler and a disposable PostgreSQL database. It verifies authorization for both sides of the friendship, recipient isolation, review and post visibility, deduplication, expiry, retention, and independent send admission. Run it from the repository root with Deno.

```powershell
deno test --allow-read --no-lock supabase/tests/community_shares.ts
```

[Community shares fixture](../../supabase/tests/community_shares.ts)
