import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

const oldMigrations = [
    "20261129235018_loosey_social_accounts.sql",
    "20261130071221_loosey_social_profile_avatars.sql",
    "20261130073501_loosey_social_friends.sql",
    "20261130075723_loosey_social_request_alerts.sql",
    "20261130091436_loosey_social_proof_admission.sql",
    "20261130104604_loosey_numeric_friend_codes.sql",
    "20261130104821_loosey_community_screenshots.sql",
    "20261130104838_loosey_game_activity.sql",
];
const quotaMigration = "20261130111501_loosey_account_storage_quota.sql";
const limit = 1_000_000_000;
const owner = "10000000-0000-0000-0000-000000000001";
const peer = "10000000-0000-0000-0000-000000000002";
const ownerToken = "a".repeat(64);
const secondToken = "b".repeat(64);
const peerToken = "c".repeat(64);

function check(condition: unknown, description: string): asserts condition {
    if (!condition) throw new Error(description);
}

async function digest(token: string): Promise<string> {
    const bytes = new TextEncoder().encode(token);
    return new Uint8Array(await crypto.subtle.digest("SHA-256", bytes)).toHex();
}

Deno.test("remote storage quota backfills profile and screenshots and governs all supported writes", async () => {
    const database = new PGlite();
    const migration = async (name: string) =>
        database.exec(
            await Deno.readTextFile(new URL("../migrations/" + name, import.meta.url)),
        );
    try {
        await database.exec(`
            create role anon; create role authenticated; create role service_role bypassrls;
            create schema storage;
            create table storage.buckets (
                id text primary key, name text not null, public boolean,
                file_size_limit bigint, allowed_mime_types text[]
            );
            create table storage.objects (name text, bucket_id text, metadata jsonb);
            alter table storage.objects enable row level security;
            grant usage on schema storage to service_role;
            grant select on storage.objects to service_role;
        `);
        for (const filename of oldMigrations) await migration(filename);
        await database.query(
            `
            insert into social_private.accounts (id, friend_code, username, bio, avatar_pixels)
            values ($1, 'L-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'Å🙂', '猫', decode(repeat('00', 65536), 'hex')),
                ($2, 'L-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', 'Peer', '', null)
        `,
            [owner, peer],
        );
        const [ownerDigest, secondDigest, peerDigest] = await Promise.all(
            [ownerToken, secondToken, peerToken].map(digest),
        );
        await database.query(
            `
            insert into social_private.sessions values
                ($1, $4, now() + interval '1 day', now() + interval '1 hour'),
                ($2, $4, now() + interval '1 day', now() + interval '1 hour'),
                ($3, $5, now() + interval '1 day', now() + interval '1 hour')
        `,
            [ownerDigest, secondDigest, peerDigest, owner, peer],
        );
        await database.query(
            `
            insert into social_private.screenshots
                (owner_id, steam_app_id, visibility, media_type, size_bytes, state, published_at, purge_after)
            values ($1, 480, 'friends', 'image/avif', 300, 'ready', now(), null),
                ($1, 480, 'friends', 'image/avif', 500, 'staging', null, now() + interval '10 minutes'),
                ($1, 480, 'friends', 'image/jxr', 700, 'deleting', now(), now())
        `,
            [owner],
        );
        await migration(quotaMigration);
        const { rows: [permissions] } = await database.query<{ private: boolean }>(`
            select not has_column_privilege('anon', 'social_private.accounts', 'storage_used_bytes', 'select')
                and not has_column_privilege('authenticated', 'social_private.accounts', 'storage_used_bytes', 'select')
                as private
        `);
        check(permissions.private, "Only the service can read the accounting column");

        const rpc = async (name: string, command: object) => {
            const { rows: [row] } = await database.query<{ response: Record<string, unknown> }>(
                `select public.${name}($1::jsonb) as response`,
                [JSON.stringify(command)],
            );
            return row.response;
        };
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-server",
            verifierKey: "42".repeat(32),
            fetch: async (_url, init) =>
                Response.json(await rpc("loosey_social_v1", JSON.parse(String(init?.body)).command)),
        });
        const call = async (route: string, expected: number, token = ownerToken, body?: object, revision?: string) => {
            const headers = new Headers({ "cf-connecting-ip": "192.0.2.7" });
            if (token) headers.set("authorization", `Bearer ${token}`);
            if (body) headers.set("content-type", "application/json");
            if (revision) headers.set("if-match", revision);
            const response = await handler(
                new Request(`https://fixture.example/social/v1/${route}`, {
                    method: body ? "PATCH" : "GET",
                    headers,
                    body: body && JSON.stringify(body),
                }),
            );
            check(response.status === expected, `${route} returned ${response.status}, expected ${expected}`);
            check(
                response.headers.get("cache-control") === "no-store, no-transform",
                "Storage replies must be private",
            );
            return response;
        };
        const usage = async (expected: number, token = ownerToken) => {
            const result = await (await call("me/storage", 200, token)).json();
            check(
                result.usedBytes === expected && result.limitBytes === limit,
                `Expected ${expected}/${limit}, got ${result.usedBytes}/${result.limitBytes}`,
            );
        };
        const screenshot = (command: object) => rpc("loosey_screenshots_v1", command);
        const reserve = (sizeBytes: number, sessionDigest = ownerDigest) =>
            screenshot({
                action: "reserve",
                sessionDigest,
                sizeBytes,
                steamAppId: 480,
                mediaType: "image/avif",
                visibility: "friends",
            });

        await database.exec("set role service_role");
        await call("me/storage", 401, "");
        await call("me/storage", 401, "d".repeat(64));
        await usage(65_536 + 9 + 1_500);
        await usage(4, peerToken);
        const profile = await call("me", 200);
        const etag = profile.headers.get("etag")!;
        check((await profile.json()).hasAvatar, "The migration must preserve legacy profile and avatar");
        const { rows: [avatar] } = await database.query<{ size: number }>(
            "select octet_length(avatar_pixels) as size from social_private.accounts where id = $1",
            [owner],
        );
        check(avatar.size === 65_536, "The migrated avatar must retain its original pixels");

        await database.query(
            `insert into social_private.screenshots
                (owner_id, steam_app_id, visibility, media_type, size_bytes, state, published_at)
            select $1, 480, 'friends', 'image/avif', 6000000, 'ready', now() from generate_series(1, 166)`,
            [owner],
        );
        const unused = limit - (996_000_000 + 65_536 + 9 + 1_500);
        const exact = await reserve(unused);
        check(exact.status === 201, "Exactly 1,000,000,000 bytes must be accepted");
        await usage(limit);
        const excess = await reserve(1);
        check(excess.status === 409 && excess.error === "storage_quota_exceeded", "One byte over the limit must fail");
        check((await reserve(100, peerDigest)).status === 201, "Another account must still be able to reserve bytes");
        await usage(104, peerToken);

        const blocked = await call("me", 409, ownerToken, { bio: "猫!" }, etag);
        check((await blocked.json()).code === "storage_quota_exceeded", "Text must use the same quota as screenshots");
        check(
            (await call("me", 200)).headers.get("etag") === etag,
            "A failed write must preserve the profile revision",
        );
        const replaced = await call("me", 200, ownerToken, { avatar: btoa("\x01".repeat(65_536)) }, etag);
        await usage(limit);
        const removed = await call("me", 200, ownerToken, { bio: "猫🙂", avatar: null }, replaced.headers.get("etag")!);
        check(!(await removed.json()).hasAvatar, "Avatar removal and text change must commit together");
        await usage(limit - 65_536 + 4);
        await call("me", 412, ownerToken, { bio: "猫" }, etag);

        // Use different live sessions for competing profile and screenshot writes.
        check((await reserve(65_536 - 5)).status === 201, "Fixture must leave one byte for competing writes");
        const [patchResponse, competingReservation] = await Promise.all([
            handler(
                new Request("https://fixture.example/social/v1/me", {
                    method: "PATCH",
                    headers: {
                        "cf-connecting-ip": "192.0.2.8",
                        authorization: `Bearer ${ownerToken}`,
                        "content-type": "application/json",
                        "if-match": removed.headers.get("etag")!,
                    },
                    body: JSON.stringify({ bio: "猫🙂!" }),
                }),
            ),
            reserve(1, secondDigest),
        ]);
        check(
            [patchResponse.status, competingReservation.status].includes(409) &&
                (patchResponse.status === 200 || competingReservation.status === 201),
            "Only one competing write can use the last byte",
        );
        await usage(limit);

        await database.query("update social_private.screenshots set state = 'deleting' where id = $1", [exact.id]);
        await usage(limit);
        const purged = await screenshot({ action: "purged", ids: [exact.id] });
        check(purged.status === 204, "Confirmed deletion must release the original reservation");
        await usage(limit - unused);
        const reclaimed = await reserve(unused);
        check(reclaimed.status === 201, "Released capacity must be usable at once");
        await usage(limit);
    } finally {
        await database.close();
    }
});
