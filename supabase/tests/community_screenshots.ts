import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

const migrationNames = [
    "20261129235018_loosey_social_accounts.sql",
    "20261130071221_loosey_social_profile_avatars.sql",
    "20261130073501_loosey_social_friends.sql",
    "20261130075723_loosey_social_request_alerts.sql",
    "20261130104604_loosey_numeric_friend_codes.sql",
    "20261130104821_loosey_community_screenshots.sql",
    "20261130111501_loosey_account_storage_quota.sql",
];

const owner = "00000000-0000-0000-0000-000000000001";
const friend = "00000000-0000-0000-0000-000000000002";
const viewer = "00000000-0000-0000-0000-000000000003";
const ownerToken = "a".repeat(64);
const friendToken = "b".repeat(64);
const viewerToken = "c".repeat(64);
const screenshots = "/v1/community/games/480/screenshots";
const notifications = "/v1/community/screenshot-notifications";
const avif = Uint8Array.fromHex("000000146674797061766966000000006d6966310000000c6d65746100000000000000096d64617401");
const jxr = Uint8Array.fromHex("4949bc0108000000010000000000000000000000000000000000");

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

Deno.test("Community Hub access, measured byte quota, upload cleanup, and screenshot notifications", async () => {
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
            grant usage on schema storage to anon, authenticated, service_role;
            grant select on storage.objects to anon, authenticated, service_role;
            create policy broad_fixture_policy on storage.objects to anon, authenticated using (true);
            insert into storage.objects values ('hidden.avif', 'loosey-screenshots'), ('visible.avif', 'other-bucket');
        `);
        for (const filename of migrationNames) {
            await database.exec(await Deno.readTextFile(new URL("../migrations/" + filename, import.meta.url)));
        }
        const { rows: [permissions] } = await database.query<{ valid: boolean }>(`
            select not has_function_privilege('anon', 'public.loosey_screenshots_v1(jsonb)', 'execute')
                and not has_function_privilege('authenticated', 'public.loosey_screenshots_v1(jsonb)', 'execute')
                and not has_table_privilege('authenticated', 'social_private.screenshots', 'select')
                and not public and file_size_limit = 6000000 as valid
            from storage.buckets where id = 'loosey-screenshots'
        `);
        check(permissions?.valid, "Screenshot metadata, RPC, and bucket must stay private");
        await database.exec("set role authenticated");
        const { rows: objectRows } = await database.query<{ name: string }>("select name from storage.objects");
        check(
            objectRows.length === 1 && objectRows[0].name === "visible.avif",
            "A permissive Storage policy exposed screenshot objects",
        );
        await database.exec("reset role");
        for (
            const [id, token, name] of [[owner, ownerToken, "Owner"], [friend, friendToken, "Friend"], [
                viewer,
                viewerToken,
                "Viewer",
            ]]
        ) {
            const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(token)))
                .toHex();
            await database.query(`insert into social_private.accounts(id, friend_code, username) values ($1, $2, $3)`, [
                id,
                "L-" + digest.slice(0, 32),
                name,
            ]);
            await database.query(
                `insert into social_private.sessions values ($1, $2, now() + interval '1 day',
                now() + interval '1 hour')`,
                [digest, id],
            );
        }
        await database.query(
            `insert into social_private.friendships(lower_account, higher_account, requested_by, requested_at)
            values ($1, $2, $1, now())`,
            [owner, friend],
        );
        const storage = new Map<string, Uint8Array>();
        let wrongStoredLength = false;
        let failAfterUpload = false;
        let failDelete = false;
        let pretendDeleted = false;
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-server",
            verifierKey: "42".repeat(32),
            fetch: async (url, init) => {
                check(new Headers(init?.headers).get("apikey") === "fixture-server", "Storage must use the server key");
                const path = new URL(String(url)).pathname;
                if (path.endsWith("/rpc/loosey_screenshots_v1")) {
                    await database.exec("set role service_role");
                    try {
                        const { rows: [row] } = await database.query<{ response: unknown }>(
                            "select public.loosey_screenshots_v1(($1::jsonb)->'command') as response",
                            [init?.body],
                        );
                        return Response.json(row.response);
                    } finally {
                        await database.exec("reset role");
                    }
                }
                if (init?.method === "DELETE") {
                    if (failDelete) return new Response(null, { status: 503 });
                    check(path === "/storage/v1/object/loosey-screenshots", "Unexpected bucket removal endpoint");
                    if (pretendDeleted) return Response.json([]);
                    for (const key of JSON.parse(String(init.body)).prefixes) {
                        storage.delete(key);
                        await database.query(
                            "delete from storage.objects where bucket_id = 'loosey-screenshots' and name = $1",
                            [key],
                        );
                    }
                    return Response.json([]);
                }
                const prefix = "/storage/v1/object/" + (init?.method === "GET" ? "authenticated/" : "") +
                    "loosey-screenshots/";
                check(path.startsWith(prefix), `Unexpected object endpoint ${path}`);
                const key = path.slice(prefix.length);
                if (init?.method === "POST") {
                    check(!storage.has(key), "An upload overwrote an existing object");
                    check(!new Headers(init.headers).has("content-type"), "Multipart boundary belongs to fetch");
                    check(
                        init.body instanceof FormData && init.body.get("cacheControl") === "0",
                        "Expected multipart upload",
                    );
                    const file = init.body.get("");
                    check(file instanceof File && file.name === key, "Expected a server-generated screenshot name");
                    storage.set(key, new Uint8Array(await file.arrayBuffer()));
                    await database.query("insert into storage.objects values ($1, 'loosey-screenshots', $2::jsonb)", [
                        key,
                        JSON.stringify({ size: file.size + Number(wrongStoredLength), mimetype: file.type }),
                    ]);
                    if (failAfterUpload) throw new Error("Fixture interrupted after storing an object");
                    return Response.json({});
                }
                return new Response(storage.get(key)?.slice().buffer, { status: storage.has(key) ? 200 : 404 });
            },
        });
        const call = async (
            path: string,
            status: number,
            token = ownerToken,
            method = "GET",
            body?: BodyInit,
            contentType = "image/avif",
            uploadKey?: string,
        ) => {
            const request = new Request("https://fixture.example/social" + path, {
                method,
                body,
                headers: {
                    "content-type": contentType,
                    "cf-connecting-ip": "192.0.2.7",
                    ...(token ? { authorization: "Bearer " + token } : {}),
                    ...(uploadKey ? { "idempotency-key": uploadKey } : {}),
                },
            });
            const response = await handler(request);
            check(response.status === status, `${method} ${path} returned ${response.status} instead of ${status}`);
            check(response.headers.get("cache-control") === "no-store, no-transform", "Response is cacheable");
            return response;
        };
        const share = screenshots + "?visibility=friends&notifyFriends=true";
        await call(screenshots, 401, "");
        await call(share, 401, "d".repeat(64), "POST", avif);
        await call(share, 415, ownerToken, "POST", jxr);
        await call(share, 413, ownerToken, "POST", new Uint8Array(6_000_001));
        const uploadKey = crypto.randomUUID();
        const early = await (await call(share, 201, ownerToken, "POST", avif, "image/avif", uploadKey)).json();
        const repeated = await (await call(share, 201, ownerToken, "POST", avif, "image/avif", uploadKey)).json();
        check(
            repeated.id === early.id && Number(storage.size) === 1,
            "Repeating an upload must reuse the existing post",
        );
        const changed = avif.slice();
        changed[changed.length - 1] = 2;
        const conflict = await (await call(share, 409, ownerToken, "POST", changed, "image/avif", uploadKey)).json();
        check(conflict.code === "screenshot_upload_conflict", "Changing bytes under the same key must be rejected");
        check(
            early.sizeBytes === avif.length && early.kind === "screenshot" && early.canManage,
            "Upload did not return the expected measured screenshot metadata",
        );
        check(
            (await (await call(screenshots, 200, friendToken)).json()).screenshots.length === 0,
            "Pending friends must not see screenshots",
        );
        await database.query(
            `update social_private.friendships set accepted_at = clock_timestamp()
            where lower_account = $1 and higher_account = $2`,
            [owner, friend],
        );
        check(
            (await (await call(notifications, 200, friendToken)).json()).notifications.length === 0,
            "Accepted friends must not receive retroactive notifications",
        );
        const posted = await (await call(share, 201, ownerToken, "POST", jxr, "image/jxr")).json();
        const image = `${screenshots}/${posted.id}/image`;
        const friendImage = await call(image, 200, friendToken);
        check(
            friendImage.headers.get("content-type") === "image/jxr" &&
                new Uint8Array(await friendImage.arrayBuffer()).every((value, index) => value === jxr[index]),
            "HDR bytes must survive unchanged",
        );
        check(
            (await (await call(notifications, 200, friendToken)).json()).notifications[0]?.id === posted.id,
            "Accepted friend did not receive the requested notification",
        );
        await call(image, 404, viewerToken);
        await call(image.replace("/480/", "/481/"), 404);
        await call(
            `${screenshots}/${posted.id}`,
            404,
            friendToken,
            "PATCH",
            '{"visibility":"public"}',
            "application/json",
        );
        await call(
            `${screenshots}/${posted.id}`,
            200,
            ownerToken,
            "PATCH",
            '{"visibility":"public"}',
            "application/json",
        );
        await call(image, 200, viewerToken);
        check(
            (await (await call(notifications, 200, viewerToken)).json()).notifications.length === 0,
            "Public visibility does not grant notifications",
        );
        await call(
            `${screenshots}/${posted.id}`,
            200,
            ownerToken,
            "PATCH",
            '{"visibility":"friends"}',
            "application/json",
        );
        await database.query("delete from social_private.friendships where lower_account = $1", [owner]);
        await call(image, 404, friendToken);
        check(
            (await (await call(notifications, 200, friendToken)).json()).notifications.length === 0,
            "Friendship removal must revoke access to notifications",
        );

        failDelete = true;
        await call(`${screenshots}/${posted.id}`, 503, ownerToken, "DELETE");
        await call(image, 404);
        check(storage.size === 2, "Failed removal must retain the reserved object's bytes");
        failDelete = false;
        pretendDeleted = true;
        await call(`${screenshots}/${posted.id}`, 503, ownerToken, "DELETE");
        pretendDeleted = false;
        await call(`${screenshots}/${posted.id}`, 204, ownerToken, "DELETE");
        check(Number(storage.size) === 1, "Retry must remove the stored bytes");

        failAfterUpload = true;
        const interruptedKey = crypto.randomUUID();
        await call(share, 503, ownerToken, "POST", avif, "image/avif", interruptedKey);
        failAfterUpload = false;
        const recovered = await (await call(share, 201, ownerToken, "POST", avif, "image/avif", interruptedKey)).json();
        check(
            Number(storage.size) === 2 && recovered.id !== early.id,
            "Retrying after Storage committed must publish the staged object once",
        );
        wrongStoredLength = true;
        const incorrectKey = crypto.randomUUID();
        await call(share, 503, viewerToken, "POST", avif, "image/avif", incorrectKey);
        wrongStoredLength = false;
        const pending = await (await call(share, 409, viewerToken, "POST", avif, "image/avif", incorrectKey)).json();
        check(pending.code === "screenshot_upload_pending", "An unconfirmed size must keep a post hidden and charged");
        failAfterUpload = true;
        await call(share, 503, ownerToken, "POST", avif);
        check(
            (await (await call(screenshots, 200)).json()).screenshots.length === 2,
            "An interrupted upload became visible",
        );
        await database.exec("update social_private.screenshots set purge_after = now() where state = 'staging'");
        failAfterUpload = false;
        await call(share, 201, ownerToken, "POST", avif);
        check(Number(storage.size) === 3, "An expired interrupted upload was not reclaimed");

        await database.query(
            `insert into social_private.screenshots
            (owner_id, steam_app_id, visibility, media_type, size_bytes, state, published_at)
            select $1, 480, 'friends', 'image/avif', 6000000, 'ready', now() from generate_series(1, 148)`,
            [friend],
        );
        await database.query(
            `insert into social_private.screenshots
            (owner_id, steam_app_id, visibility, media_type, size_bytes, state, purge_after)
            values ($1, 480, 'friends', 'image/avif', 6000000, 'staging', now() + interval '10 minutes')`,
            [friend],
        );
        const large = new Uint8Array(6_000_000);
        large.set(avif);
        new DataView(large.buffer).setUint32(32, large.length - 32);
        const shared = await (await call(share, 201, ownerToken, "POST", large)).json();
        check(shared.sizeBytes === large.byteLength, "Other accounts' usage must not reduce the owner's quota");

        await database.query(
            `insert into social_private.screenshots
            (owner_id, steam_app_id, visibility, media_type, size_bytes, state, published_at)
            select $1, 481, 'public', 'image/avif', 25, 'ready', now() from generate_series(1, 42)`,
            [owner],
        );
        const nextGame = screenshots.replace("/480/", "/481/");
        const firstPage = await (await call(nextGame, 200, viewerToken)).json();
        check(
            firstPage.screenshots.length === 40 && firstPage.nextBefore,
            "The next page cursor was not emitted for a full page",
        );
        const secondPage =
            await (await call(nextGame + "?before=" + encodeURIComponent(firstPage.nextBefore), 200, viewerToken))
                .json();
        check(
            secondPage.screenshots.length === 2 && secondPage.nextBefore === null,
            "Pagination skipped posts with the same timestamp",
        );
        check(
            !secondPage.screenshots.some((post: { id: string }) =>
                firstPage.screenshots.some((previous: { id: string }) => previous.id === post.id)
            ),
            "Pagination repeated a screenshot",
        );
    } finally {
        await database.close();
    }
});
