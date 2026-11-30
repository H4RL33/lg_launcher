# Hosted Social Tools accounts

[Source map](README.md) · [Desktop accounts](desktop/social.md) · [Account design](../superpowers/specs/2026-11-29-v0.2-social-accounts-design.md) · [Proof-of-work benchmark and plan](../superpowers/plans/2026-11-30-social-proof-of-work.md)

The Loosey Accounts project hosts the v0.2 enrollment, profile, friends, and presence routes. The launcher uses `https://ixmedxkwhustkwcbzttc.supabase.co/functions/v1/social/` by default and contacts it when a player chooses to enroll or sign in. Override it with `LG_LAUNCHER_SOCIAL_URL` when pointing a development build at another HTTPS account service. The in-memory account fixture runs independently of Supabase.

The launcher solves a proof-of-work challenge before UIN reservation and sign-in. Account creation then activates the offer and displays the new number after the server confirms the session. An unactivated offer expires automatically.

## `supabase/functions/social/index.ts`

Starts the Edge Function and supplies its server-only environment variables to the handler. Set `LOOSEY_SOCIAL_POW=off` to disable challenge issuance and return new clients to the existing legacy limits. Apply the admission migration before deploying the function with proof enabled. [Edge Function entry point](../../supabase/functions/social/index.ts)

## `supabase/functions/social/handler.ts`

Parses and bounds request bodies, validates profile text and revision headers, generates enrollment credentials and bearer tokens, and submits digests to the database. Supabase delivers the client IP through Cloudflare's `CF-Connecting-IP` header. Admission uses keyed digests of the normalized source and its IPv4 /24 or IPv6 /64 network. Keep the function behind that managed ingress. The handler charges separate admission limits before issuing a challenge or verifying a submitted proof. A verified proof contributes only replay metadata to the credentials RPC. The database RPC uses the project's injected server credentials. The launcher sends its opaque session bearer with owner requests. Responses use `no-store, no-transform` so the gateway preserves the strong ETag needed for the next profile edit.

Configure `LOOSEY_UIN_HMAC_KEY` as a random 32-byte value encoded with 64 hex characters in Edge Functions → Secrets. Keep a protected copy separate from Postgres backups. Restore that value alongside the database when recovering the service. A replacement key requires a coordinated credential-version migration because the existing verifier rows cannot recreate the original numbers. [Edge Function environment variables](https://supabase.com/docs/guides/functions/secrets) · [Cloudflare client IP headers](https://developers.cloudflare.com/fundamentals/reference/http-headers/#cf-connecting-ip)

[Request handler](../../supabase/functions/social/handler.ts)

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

## `supabase/tests/accounts.ts`

Drives the Edge Function against an ephemeral PostgreSQL database using PGlite. It checks public role isolation, enrollment and sign-in, per-account profile ownership, strong revisions, atomic avatar updates, revocation, and the distributed candidate allowance. Run it from the repository root with Deno.

```powershell
deno test --allow-read --no-lock supabase/tests/accounts.ts
```

For a hosted smoke test, confirm unauthenticated profile access returns `401`. Use disposable accounts to verify the enrollment, profile, sign-in, and sign-out flow. Confirm stale edits return `412` and a revoked bearer immediately returns `401`. Check Security Advisor and the Cron job after applying migrations. Keep credentials out of tool output and test artifacts.

[Database integration test](../../supabase/tests/accounts.ts)

## `supabase/tests/friends.ts`

Runs the real Friends Edge routes and migrations against disposable PostgreSQL. It covers pending and accepted avatar permissions, request-alert delivery, migration compatibility, status expiry, game-start deduplication, and revocation. Run `deno test --allow-read --no-lock supabase/tests/friends.ts` from the worktree root.

[Friends datastore integration](../../supabase/tests/friends.ts)

## `supabase/tests/proof_admission.ts`

Exercises proof admission on disposable PostgreSQL with both legacy and verified requests. It checks the expanded allowance, shared global and candidate ceilings, one-use proofs across handled failures, expiry, proof-backed activation, and row permissions. Run `deno test --allow-read --no-lock supabase/tests/proof_admission.ts` from the worktree root.

[Proof admission checks](../../supabase/tests/proof_admission.ts)
