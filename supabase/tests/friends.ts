import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

type Roster = {
    friends: {
        id: string;
        status: string;
        game: string | null;
        hasAvatar: boolean;
        avatarRevision: string | null;
    }[];
    incoming: { id: string; username: string }[];
    outgoing: { id: string; username: string }[];
    events: { id: string; friendId: string; game: string }[];
};

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

Deno.test("friendship gates avatars, presence, and game starts", async () => {
    const database = new PGlite();
    try {
        await database.exec(
            "create role anon; create role authenticated; create role service_role bypassrls",
        );
        for (
            const filename of [
                "20261129235018_loosey_social_accounts.sql",
                "20261130071221_loosey_social_profile_avatars.sql",
                "20261130073501_loosey_social_friends.sql",
            ]
        ) {
            await database.exec(
                await Deno.readTextFile(
                    new URL("../migrations/" + filename, import.meta.url),
                ),
            );
        }
        const grants = await database.query<{ private_only: boolean }>(`
            select not has_function_privilege('anon', 'public.loosey_friends_v1(jsonb)', 'execute')
               and not has_function_privilege('authenticated', 'public.loosey_friends_v1(jsonb)', 'execute')
               and has_function_privilege('service_role', 'public.loosey_friends_v1(jsonb)', 'execute')
               and not has_table_privilege('authenticated', 'social_private.friendships', 'select') as private_only
        `);
        check(
            grants.rows[0].private_only,
            "Friendship storage and RPC are server-only",
        );
        await database.exec("set role service_role");
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-key",
            verifierKey: "42".repeat(32),
            fetch: async (url, init) => {
                const { command } = JSON.parse(String(init?.body));
                const name = String(url).endsWith("/loosey_friends_v1") ? "loosey_friends_v1" : "loosey_social_v1";
                const result = await database.query<{ response: unknown }>(
                    `select public.${name}($1::jsonb) as response`,
                    [JSON.stringify(command)],
                );
                return Response.json(result.rows[0].response);
            },
        });
        const call = async (
            path: string,
            requiredStatus: number,
            token?: string,
            body?: object,
            method = body ? "POST" : "GET",
            revision?: string,
        ) => {
            const headers = new Headers({ "cf-connecting-ip": "192.0.2.7" });
            if (token) headers.set("authorization", "Bearer " + token);
            if (body) headers.set("content-type", "application/json");
            if (revision) headers.set("if-match", revision);
            const response = await handler(
                new Request("https://fixture.example/social/v1/" + path, {
                    method,
                    headers,
                    body: body && JSON.stringify(body),
                }),
            );
            check(
                response.status === requiredStatus,
                `${path} returned ${response.status}, expected ${requiredStatus}`,
            );
            check(
                response.headers.get("cache-control") === "no-store, no-transform",
                "Friends responses must be private",
            );
            return response;
        };
        const enroll = async (name: string, avatar = false) => {
            const { uin, enrollmentToken } = await (await call("registrations", 201, undefined, {})).json();
            const { accessToken } = await (await call("registrations/activate", 201, undefined, {
                uin,
                enrollmentToken,
            }))
                .json();
            const profile = await call("me", 200, accessToken);
            const updated = await call(
                "me",
                200,
                accessToken,
                {
                    username: name,
                    ...(avatar ? { avatar: btoa("\u0080".repeat(65_536)) } : {}),
                },
                "PATCH",
                profile.headers.get("etag")!,
            );
            const { friendCode } = await updated.json();
            return { token: accessToken as string, code: friendCode as string, uin: uin as string };
        };
        const sync = async (
            token: string,
            status: string,
            extra: object = {},
        ): Promise<Roster> =>
            await (await call("friends/sync", 200, token, { status, ...extra }))
                .json();
        const alice = await enroll("Alice");
        const bob = await enroll("Bob", true);
        const stranger = await enroll("Stranger");
        await call("friends/sync", 401, undefined, { status: "online" });
        await call("friends/requests", 422, alice.token, {
            friendCode: alice.code,
        });
        await call("friends/requests", 204, alice.token, { friendCode: bob.code });
        await call("friends/requests", 204, alice.token, { friendCode: bob.code });
        await call("friends/requests", 204, bob.token, { friendCode: alice.code });
        const outgoing = await sync(alice.token, "online");
        const pending = await sync(bob.token, "away");
        check(
            outgoing.outgoing.length === 1 && pending.incoming.length === 1,
            "Requests must remain pending and unique",
        );
        const id = pending.incoming[0].id;
        check(
            pending.incoming[0].username === "Alice" && pending.friends.length === 0,
            "Incoming is not an accepted friend",
        );
        await sync(bob.token, "playing", { game: "Already Started", activityId: crypto.randomUUID() });
        check((await sync(alice.token, "online")).events.length === 0, "Pending relationships disclose no events");
        await call(`friends/${id}/avatar`, 404, alice.token);
        await call("friends/accept", 404, alice.token, { id });
        await call("friends/accept", 404, stranger.token, { id });
        await call("friends/accept", 204, bob.token, { id });
        await call("friends/accept", 204, bob.token, { id });
        await call("friends/remove", 204, stranger.token, { id });
        check((await sync(alice.token, "online")).events.length === 0, "Acceptance does not expose previous starts");
        await sync(bob.token, "away");
        await call(`friends/${id}/avatar`, 404, stranger.token);
        const avatar = await call(`friends/${id}/avatar`, 200, alice.token);
        check(
            (await avatar.arrayBuffer()).byteLength === 65_536,
            "Accepted friends can read bounded avatar bytes",
        );
        const accepted = await sync(alice.token, "online");
        check(
            accepted.friends.length === 1 && accepted.friends[0].status === "away",
            "Accepted friends see Away",
        );
        check(
            accepted.friends[0].hasAvatar && accepted.friends[0].avatarRevision,
            "Avatar revision is available",
        );

        const game = { game: "Fixture Game", activityId: crypto.randomUUID() };
        await sync(bob.token, "playing", game);
        await sync(bob.token, "playing", game);
        const playing = await sync(alice.token, "online");
        check(
            playing.friends[0].game === game.game &&
                playing.friends[0].status === "playing",
            "Friends see Playing",
        );
        check(
            playing.events.length === 1 && playing.events[0].friendId === id,
            "The first game start is visible once",
        );
        const repeated = await sync(alice.token, "online");
        check(
            repeated.events[0].id === playing.events[0].id,
            "Repeated polls retain the same deduplication ID",
        );
        check(
            (await sync(stranger.token, "online")).events.length === 0,
            "Strangers receive no game events",
        );

        await sync(bob.token, "offline");
        const hidden = await sync(alice.token, "online");
        check(
            hidden.friends[0].status === "offline" && hidden.events.length === 0,
            "Disabled presence is hidden",
        );
        await sync(bob.token, "online");
        const online = await sync(alice.token, "online");
        check(
            online.friends[0].status === "online" && online.events.length === 0,
            "Hidden events do not reappear",
        );
        await sync(bob.token, "playing", game);
        check((await sync(alice.token, "online")).events.length === 0, "Re-enabling play sharing does not repeat alerts");
        await database.query(`
            update social_private.friend_presence p set seen_at = statement_timestamp() - interval '91 seconds'
            from social_private.sessions s join social_private.accounts a on a.id = s.account_id
            where p.session_digest = s.digest and a.friend_code = $1
        `, [bob.code]);
        check((await sync(alice.token, "online")).friends[0].status === "offline", "Stale presence becomes Offline");
        await sync(bob.token, "online");
        await call("session", 204, bob.token, undefined, "DELETE");
        const revoked = await sync(alice.token, "online");
        check(
            revoked.friends[0].status === "offline",
            "A revoked session stops publishing presence",
        );
        const { accessToken: replacementToken } = await (await call("sessions", 200, undefined, { uin: bob.uin })).json();
        await sync(replacementToken, "playing", game);
        check((await sync(alice.token, "online")).events.length === 0, "Signing in again does not repeat old starts");

        await call("friends/remove", 204, alice.token, { id });
        await call("friends/remove", 204, alice.token, { id });
        check(
            (await sync(alice.token, "online")).friends.length === 0,
            "Removing a friendship clears the roster",
        );
        await call(`friends/${id}/avatar`, 404, alice.token);

        await database.exec("update social_private.admission set used = 1500 where scope = 'session:global'");
        await call("me", 429, alice.token);
        await sync(alice.token, "online");
        await database.exec("delete from social_private.admission where scope = 'session:global'");

        const globalSyncUse = async () => (await database.query<{ used: number }>(
            "select used from social_private.admission where scope = 'friends:sync:global'",
        )).rows[0].used;
        const beforeCappedSyncs = await globalSyncUse();
        await database.query(`
            update social_private.admission set used = 150
            where scope = 'friends:sync:account'
                and scope_key = (select id::text from social_private.accounts where friend_code = $1)
        `, [alice.code]);
        const capped = await call("friends/sync", 429, alice.token, { status: "online" });
        check(Number(capped.headers.get("retry-after")) > 0, "Throttled sync includes its retry interval");
        check(await globalSyncUse() === beforeCappedSyncs, "A capped account cannot spend the global sync allowance");

        await database.exec("update social_private.admission set used = 6000 where scope = 'friends:sync:global'");
        await call("friends/sync", 429, stranger.token, { status: "online" });
        await call("me", 200, stranger.token);
        await call("session", 204, stranger.token, undefined, "DELETE");
    } finally {
        await database.close();
    }
});
