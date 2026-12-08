# Community hubs implementation plan

> Use the subagent-driven-development or executing-plans workflow. Verify each service contract and its launcher entry point before integrating it.

**Goal** — Deliver the approved full-page Community Hub and profiles, the moderated game catalogue, and versioned reviews.

**Architecture** — Extend the Social Edge Function with authenticated catalogue, review, and community commands. Store data in private PostgreSQL tables and preserve the Steam screenshot routes. Use the existing Avalonia navigation history and Social session lifetime for launcher pages.

**Stack** — .NET 10, Avalonia, and Supabase Edge Functions and PostgreSQL.

[Approved design](../specs/2026-12-08-community-hubs-design.md)

## Constraints

Keep existing screenshot posts, Steam links, and local profiles usable. Scope posts, media, and history to their audience on the server. Review edits append independent revisions. Live playtime updates separately and only after opt-in. Catalogue submissions require a human decision.

## Catalogue and reviews

- [x] Add authenticated catalogue lookup by title or Steam App ID and a submission endpoint. Resolve approved Steam identities without changing legacy screenshot IDs.
- [x] Add a local moderator workflow to list, approve, resolve, or reject queued submissions.
- [x] Implement public and friends-only reviews, immutable revisions, optional fields, explicit historical field withdrawal, and an independent live total.
- [x] Test session and audience rules, duplicate submissions, concurrent edits, aggregate counts, and playtime opt-out with disposable SQL and Edge fixtures.

## Posts and profiles

- [x] Add authenticated text, gallery, and poll commands with comments and a cursor-based hub feed. Reuse the account storage limit for prepared media and ensure attachment visibility follows the parent post.
- [x] Keep legacy screenshots accessible beside new posts. Use the existing image encoder and validate preserved HDR separately.
- [x] Add profile reads and settings for the banner, recently played games, community activity, and friends. Test cross-account privacy and poll vote confidentiality.

## Desktop integration

- [x] Add Hub, post, Composer, and Profile destinations with back and forward navigation. Link notification, game, friend, and account entry points.
- [x] Render two or three feed columns beside game information, falling back to a stacked layout at narrow widths. Reuse standard launcher buttons, pickers, image navigation, and panels.
- [x] Add an unmatched-game search, confirmed matches, and catalogue submission. Persist a confirmed match locally without changing its Steam App ID.
- [x] Add the four composer modes, review history, per-field sharing, and playtime synchronization. Route profile sharing through Social settings.
- [x] Run lint, Windows core tests, desktop fixtures, and service tests. Capture the affected UI at narrow, normal, and wide sizes before opening the dev pull request.
