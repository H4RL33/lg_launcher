import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

const ownerId = "00000000-0000-0000-0000-000000000001";
const viewerId = "00000000-0000-0000-0000-000000000002";
const ownerToken = "a".repeat(64);
const viewerToken = "b".repeat(64);

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

Deno.test("catalogue approvals and review revisions respect identity, audience, and opt-outs", async () => {
    const database = new PGlite();
    try {
        await database.exec(`
            create role anon; create role authenticated; create role service_role bypassrls;
            create schema storage;
            create table storage.buckets (
                id text primary key, name text not null, public boolean,
                file_size_limit bigint, allowed_mime_types text[]
            );
            create table storage.objects (name text, bucket_id text, metadata jsonb, primary key (bucket_id, name));
            alter table storage.objects enable row level security;
            grant usage on schema storage to service_role;
            grant select on storage.objects to service_role;
        `);
        for (
            const filename of [
                "20261129235018_loosey_social_accounts.sql",
                "20261130071221_loosey_social_profile_avatars.sql",
                "20261130073501_loosey_social_friends.sql",
                "20261130075723_loosey_social_request_alerts.sql",
                "20261130183912_loosey_numeric_friend_codes.sql",
                "20261130183915_loosey_community_screenshots.sql",
                "20261130183921_loosey_account_storage_quota.sql",
            ]
        ) {
            await database.exec(
                await Deno.readTextFile(
                    new URL("../migrations/" + filename, import.meta.url),
                ),
            );
        }
        for (
            const [id, token] of [[ownerId, ownerToken], [
                viewerId,
                viewerToken,
            ]]
        ) {
            const bytes = await crypto.subtle.digest(
                "SHA-256",
                new TextEncoder().encode(token),
            );
            const digest = new Uint8Array(bytes).toHex();
            await database.query(
                "insert into social_private.accounts (id, friend_code) values ($1, $2)",
                [id, "L-" + token.slice(0, 32)],
            );
            await database.query(
                `
                insert into social_private.sessions (account_id, digest, expires_at, valid_until)
                values ($1, $2, 'infinity', 'infinity')
            `,
                [id, digest],
            );
        }
        await database.query(
            `
            insert into social_private.screenshots (owner_id, steam_app_id, state, visibility, media_type, size_bytes, published_at)
            values ($1, 570, 'ready', 'public', 'image/avif', 5, now()),
                   ($1, 571, 'ready', 'public', 'image/avif', 5, now())
        `,
            [ownerId],
        );
        for (
            const filename of [
                "20261208100000_loosey_community_catalogue.sql",
                "20261208100001_loosey_community_reviews.sql",
            ]
        ) {
            await database.exec(
                await Deno.readTextFile(
                    new URL("../migrations/" + filename, import.meta.url),
                ),
            );
        }
        const { rows: [legacy] } = await database.query<{ id: string }>(
            "select id from social_private.community_games where steam_app_id = 570",
        );
        check(legacy?.id, "Migration omitted an existing screenshot hub");
        const { rows: [permissions] } = await database.query<
            { valid: boolean }
        >(`
            select not has_function_privilege('anon', 'public.loosey_catalogue_v1(jsonb)', 'execute')
                and not has_function_privilege('authenticated', 'public.loosey_catalogue_moderation_v1(jsonb)', 'execute')
                and not has_function_privilege('authenticated', 'public.loosey_reviews_v1(jsonb)', 'execute')
                and not has_table_privilege('authenticated', 'social_private.community_review_revisions', 'select') as valid
        `);
        check(
            permissions.valid,
            "Catalogue moderation or review history is exposed directly",
        );
        let steamRequests = 0;
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-key",
            verifierKey: "42".repeat(32),
            fetch: async (url, init) => {
                const target = new URL(String(url));
                if (target.hostname === "store.steampowered.com") {
                    steamRequests++;
                    const appId = target.searchParams.get("appids")!;
                    check(
                        target.protocol === "https:" &&
                            target.pathname === "/api/appdetails" &&
                            init?.redirect === "error" && !init.headers,
                        "Unexpected Steam request or private credentials",
                    );
                    const games: Record<string, number> = {
                        "570": 570,
                        "620": 620,
                        "999": 1,
                    };
                    if (!(appId in games)) {
                        return Response.json({ [appId]: { success: false } });
                    }
                    return Response.json({
                        [appId]: {
                            success: true,
                            data: {
                                steam_appid: games[appId],
                                name: "Fixture Steam " + appId,
                                short_description: "Verified description",
                                release_date: {
                                    coming_soon: false,
                                    date: "Apr 18, 2011",
                                },
                            },
                        },
                    });
                }
                const name = target.pathname.split("/").at(-1);
                check(
                    name === "loosey_catalogue_v1" ||
                        name === "loosey_reviews_v1",
                    "Unexpected RPC",
                );
                const { command } = JSON.parse(String(init?.body));
                const result = await database.query<{ response: unknown }>(
                    `select public.${name}($1::jsonb) as response`,
                    [JSON.stringify(command)],
                );
                return Response.json(result.rows[0].response);
            },
        });
        await database.exec("set role service_role");
        const call = async (
            route: string,
            token: string,
            status: number,
            body: object,
        ) => {
            const response = await handler(
                new Request(
                    "https://fixture.example/social/v1/community/" + route,
                    {
                        method: "POST",
                        headers: {
                            "authorization": "Bearer " + token,
                            "content-type": "application/json",
                            "cf-connecting-ip": "192.0.2.7",
                        },
                        body: JSON.stringify(body),
                    },
                ),
            );
            check(
                response.status === status,
                `${route} returned ${response.status}, expected ${status}`,
            );
            check(
                response.headers.get("cache-control") ===
                    "no-store, no-transform",
                "The response must stay private",
            );
            return response.status === 204 ? {} : await response.json();
        };

        const { game } = await call("catalogue", ownerToken, 200, {
            action: "resolve",
            steamAppId: 570,
            title: "Fixture Game",
            sessionDigest: "0".repeat(64),
            source: "0".repeat(64),
            network: "0".repeat(64),
        });
        const resolved = await call("catalogue", viewerToken, 200, {
            action: "resolve",
            gameId: game.id,
        });
        check(
            resolved.game.id === game.id && game.id === legacy.id &&
                game.title === "Fixture Steam 570" && !("status" in resolved) &&
                game.description === "Verified description" &&
                game.releaseDate === "2011-04-18",
            "Game ID or private response envelope changed",
        );
        await call("catalogue", "c".repeat(64), 401, {
            action: "search",
            query: "Fixture",
        });
        await call("catalogue", ownerToken, 422, {
            action: "resolve",
            gameId: "invalid",
        });
        await call("catalogue", ownerToken, 200, {
            action: "resolve",
            steamAppId: 570,
            title: "Spoofed title",
        });
        check(
            steamRequests === 1,
            "An existing enriched hub needed a second Steam lookup",
        );
        await call("catalogue", "c".repeat(64), 401, {
            action: "resolve",
            steamAppId: 620,
        });
        check(
            steamRequests === 1,
            "A rejected session reached the Steam service",
        );
        const unavailableLegacy = await call("catalogue", ownerToken, 200, {
            action: "resolve",
            steamAppId: 571,
            title: "Untrusted",
        });
        check(
            unavailableLegacy.game.title === "Steam App 571" &&
                !("needsSteamMetadata" in unavailableLegacy),
            "An unavailable Steam listing removed or renamed a legacy screenshot hub",
        );
        const newSteam = await call("catalogue", ownerToken, 200, {
            action: "resolve",
            steamAppId: 620,
            title: "Untrusted",
        });
        check(
            newSteam.game.title === "Fixture Steam 620",
            "The new Steam hub trusted launcher-supplied metadata",
        );
        const wrongApp = await call("catalogue", ownerToken, 404, {
            action: "resolve",
            steamAppId: 999,
            title: "Wrong App",
        });
        check(
            wrongApp.code === "steam_game_not_found",
            "Mismatched Steam metadata did not return an actionable error",
        );
        await call("catalogue", ownerToken, 404, {
            action: "resolve",
            steamAppId: 998,
            title: "Missing App",
        });
        await call("catalogue", ownerToken, 422, {
            action: "cache_steam",
            steamAppId: 998,
            title: "Forged metadata",
        });
        const submit = {
            action: "submit",
            title: "Game Alias",
            releaseYear: 2019,
            platform: "Windows",
        };
        const first = await call("catalogue", ownerToken, 201, submit);
        const retry = await call("catalogue", ownerToken, 200, submit);
        check(
            first.submissionId === retry.submissionId,
            "Retry duplicated a pending submission",
        );
        const second = await call("catalogue", viewerToken, 201, submit);
        check(
            first.submissionId !== second.submissionId,
            "Duplicate requests need independent statuses",
        );
        const pending = await call("catalogue", viewerToken, 200, {
            action: "search",
            query: "Game Alias",
        });
        check(
            pending.games.length === 0,
            "Pending game appeared in a public search",
        );
        for (
            const [entry, decision] of [[first, "match"], [second, "reject"]]
        ) {
            const result = await database.query<
                { response: { status: number } }
            >(
                "select public.loosey_catalogue_moderation_v1($1::jsonb) as response",
                [JSON.stringify({
                    action: decision,
                    submissionId: entry.submissionId,
                    gameId: game.id,
                })],
            );
            check(
                result.rows[0].response.status === 200,
                "Moderation did not resolve submission",
            );
        }
        const matched = await call("catalogue", viewerToken, 200, {
            action: "search",
            query: "Game Alias",
        });
        check(
            matched.games.length === 1 && matched.games[0].id === game.id,
            "Approved alias did not find the game",
        );

        await call("catalogue", viewerToken, 404, {
            action: "status",
            submissionId: first.submissionId,
        });
        const rejected = await call("catalogue", viewerToken, 200, {
            action: "status",
            submissionId: second.submissionId,
        });
        check(
            rejected.submissionStatus === "rejected" &&
                rejected.gameId === null,
            "Rejection lost its status or exposed a hub",
        );

        const manual = await call("catalogue", ownerToken, 201, {
            ...submit,
            title: "Local Fixture Game",
        });
        const { rows: [approval] } = await database.query<
            { response: { status: number; gameId: string } }
        >(
            "select public.loosey_catalogue_moderation_v1($1::jsonb) as response",
            [JSON.stringify({
                action: "approve",
                submissionId: manual.submissionId,
            })],
        );
        check(
            approval.response.status === 200,
            "Approval failed to create the game's identity",
        );
        const curated = await call("catalogue", viewerToken, 200, {
            action: "resolve",
            gameId: approval.response.gameId,
        });
        check(
            curated.game.steamAppId === null &&
                curated.game.platform === "Windows" &&
                curated.game.releaseYear === 2019,
            "Approved non-Steam hub omitted matching information",
        );

        const save = {
            action: "save",
            gameId: game.id,
            title: "My review",
            body: "Review body",
            verdict: "recommended",
            visibility: "public",
            specs: "Reviewed CPU",
            source: "Fixture Store",
            reviewPlaySeconds: 60,
            currentPlaySeconds: 70,
            shareCurrentPlaytime: true,
        };
        const { review } = await call("reviews", ownerToken, 200, save);
        const viewer = await call("reviews", viewerToken, 200, {
            action: "read",
            reviewId: review.id,
        });
        check(
            !viewer.review.canManage &&
                viewer.review.revision.specs === "Reviewed CPU",
            "Public review missing or writable",
        );
        check(
            viewer.review.revision.source === "Fixture Store",
            "Admission source replaced the published game source",
        );
        const publicSummary = await call("reviews", viewerToken, 200, {
            action: "list",
            gameId: game.id,
        });
        check(
            publicSummary.summary.recommended === 1 &&
                publicSummary.reviews.length === 1,
            "One public review must contribute one verdict",
        );
        await call("reviews", viewerToken, 404, {
            action: "delete",
            reviewId: review.id,
        });
        await call("reviews", ownerToken, 412, save);
        await call("reviews", ownerToken, 204, {
            action: "sync",
            gameId: game.id,
            seconds: 99,
        });
        const history = { action: "history", reviewId: review.id };
        const snapshots = await call("reviews", viewerToken, 200, history);
        check(
            snapshots.revisions.length === 1 &&
                snapshots.revisions[0].currentPlaySeconds === 70,
            "Sync changed historical snapshots",
        );
        const live = await call("reviews", viewerToken, 200, {
            action: "read",
            reviewId: review.id,
        });
        check(
            live.review.currentPlaySeconds === 99,
            "Sync did not update the live total",
        );
        const edited = await call("reviews", ownerToken, 200, {
            ...save,
            expectedRevision: review.revision.id,
            visibility: "friends",
            verdict: "mixed",
            shareCurrentPlaytime: false,
        });
        check(
            edited.review.currentPlaySeconds === null &&
                edited.review.revision.currentPlaySeconds === null,
            "Opt-out leaked current time",
        );
        await call("reviews", viewerToken, 404, history);
        await call("reviews", ownerToken, 204, {
            action: "redact",
            reviewId: review.id,
            fields: ["specs"],
        });
        const redacted = await call("reviews", ownerToken, 200, history);
        check(
            redacted.revisions.length === 2 &&
                redacted.revisions.every((item: { specs: unknown }) =>
                    item.specs === null
                ),
            "Redaction left optional data in history",
        );
        const listed = await call("reviews", ownerToken, 200, {
            action: "list",
            gameId: game.id,
        });
        check(
            listed.reviews.length === 1 && listed.summary.recommended === 0 &&
                listed.summary.mixed === 0,
            "The public summary included a friends-only review",
        );
        await call("reviews", ownerToken, 204, {
            action: "delete",
            reviewId: review.id,
        });
        await call("reviews", ownerToken, 404, history);
        const { rows: [quota] } = await database.query<
            { storage_used_bytes: number }
        >(
            "select storage_used_bytes from social_private.accounts where id = $1",
            [ownerId],
        );
        check(
            Number(quota.storage_used_bytes) === 10,
            "Review deletion failed to reclaim the retained revisions",
        );
    } finally {
        await database.close();
    }
});
