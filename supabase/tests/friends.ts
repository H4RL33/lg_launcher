import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

type RequestPeer = {
    id: string;
    username: string;
    friendCode: string;
    hasAvatar: boolean;
    avatarRevision: string | null;
};

type Roster = {
    friends: {
        id: string;
        friendCode: string;
        status: string;
        game: string | null;
        hasAvatar: boolean;
        avatarRevision: string | null;
    }[];
    incoming: RequestPeer[];
    outgoing: RequestPeer[];
    events: { id: string; friendId: string; game: string }[];
    requestEvents: { id: string; kind: "incoming" | "accepted"; username: string }[];
};

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

Deno.test("relationships gate avatars, request alerts, presence, and game starts", async () => {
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
            numericCodes = false,
        ) => {
            const headers = new Headers({ "cf-connecting-ip": "192.0.2.7" });
            if (token) headers.set("authorization", "Bearer " + token);
            if (body) headers.set("content-type", "application/json");
            if (revision) headers.set("if-match", revision);
            if (numericCodes) headers.set("x-loosey-friend-code", "9-digit");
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
        const enroll = async (name: string, avatar?: number) => {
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
                    ...(avatar === undefined ? {} : { avatar: btoa(String.fromCharCode(avatar).repeat(65_536)) }),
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
            numericCodes = false,
        ): Promise<Roster> =>
            await (await call("friends/sync", 200, token, { status, ...extra }, "POST", undefined, numericCodes))
                .json();
        const alice = await enroll("Alice", 0x40);
        const bob = await enroll("Bob", 0x80);
        const stranger = await enroll("Stranger");
        await call("friends/requests", 204, alice.token, { friendCode: stranger.code });
        await call("friends/requests", 204, bob.token, { friendCode: stranger.code });
        const legacy = await sync(stranger.token, "online");
        const legacyPendingId = legacy.incoming.find((entry) => entry.username === "Alice")!.id;
        const legacyAcceptedId = legacy.incoming.find((entry) => entry.username === "Bob")!.id;
        await call("friends/accept", 204, stranger.token, { id: legacyAcceptedId });
        check(legacy.requestEvents?.length === 0, "The updated handler also works with the old schema");

        await database.exec("reset role");
        await database.exec(
            await Deno.readTextFile(new URL(
                "../migrations/20261130075723_loosey_social_request_alerts.sql",
                import.meta.url,
            )),
        );
        const grants = await database.query<{ private_only: boolean }>(`
            select not has_function_privilege('anon', 'public.loosey_friends_v1(jsonb)', 'execute')
               and not has_function_privilege('authenticated', 'public.loosey_friends_v1(jsonb)', 'execute')
               and has_function_privilege('service_role', 'public.loosey_friends_v1(jsonb)', 'execute')
               and not has_table_privilege('authenticated', 'social_private.friendships', 'select') as private_only
        `);
        check(grants.rows[0].private_only, "Friendship storage and RPC are server-only");
        await database.exec("set role service_role");

        check((await sync(bob.token, "online")).requestEvents.length === 0, "No historical acceptance alert");
        const legacyIncoming = await sync(stranger.token, "online");
        check(legacyIncoming.incoming.length === 1, "An old pending request stays actionable");
        check(legacyIncoming.requestEvents.length === 0, "No historical incoming alert");
        await call("friends/accept", 204, stranger.token, { id: legacyPendingId });
        const newlyAcceptedLegacy = (await sync(alice.token, "online")).requestEvents;
        check(
            newlyAcceptedLegacy.length === 1 && newlyAcceptedLegacy[0].id === legacyPendingId &&
                newlyAcceptedLegacy[0].kind === "accepted",
            "Accepting an old pending request generates an alert",
        );
        await call("friends/remove", 204, stranger.token, { id: legacyPendingId });
        await call("friends/remove", 204, stranger.token, { id: legacyAcceptedId });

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
        check(
            outgoing.outgoing[0].hasAvatar && outgoing.outgoing[0].avatarRevision &&
                pending.incoming[0].hasAvatar && pending.incoming[0].avatarRevision,
            "Each direction provides peer avatar metadata",
        );
        check(
            pending.requestEvents.length === 1 && pending.requestEvents[0].id === id &&
                pending.requestEvents[0].kind === "incoming" && pending.requestEvents[0].username === "Alice" &&
                outgoing.requestEvents.length === 0,
            "Only the recipient receives the incoming request alert, even after duplicate submissions",
        );
        check((await sync(stranger.token, "online")).requestEvents.length === 0, "Outsiders receive no request alerts");
        const verifyAvatar = async (relationshipId: string, token: string, expectedPixel: number) => {
            const response = await call(`friends/${relationshipId}/avatar`, 200, token);
            const pixels = new Uint8Array(await response.arrayBuffer());
            check(pixels.length === 65_536 && pixels[0] === expectedPixel, "Participants read only the peer avatar");
        };
        await verifyAvatar(id, alice.token, 0x80);
        await verifyAvatar(id, bob.token, 0x40);
        await call(`friends/${id}/avatar`, 404, stranger.token);
        await sync(bob.token, "playing", { game: "Already Started", activityId: crypto.randomUUID() });
        const pendingWithPlay = await sync(alice.token, "online");
        check(
            pendingWithPlay.events.length === 0 && !Object.hasOwn(pendingWithPlay.outgoing[0], "status") &&
                !Object.hasOwn(pendingWithPlay.outgoing[0], "game"),
            "Pending relationships disclose no presence or game events",
        );
        await call("friends/accept", 404, alice.token, { id });
        await call("friends/accept", 404, stranger.token, { id });
        await call("friends/accept", 204, bob.token, { id });
        await call("friends/accept", 204, bob.token, { id });
        await call("friends/remove", 204, stranger.token, { id });
        check((await sync(alice.token, "online")).events.length === 0, "Acceptance does not expose previous starts");
        check((await sync(bob.token, "away")).requestEvents.length === 0, "The recipient sees no acceptance alert");
        await call(`friends/${id}/avatar`, 404, stranger.token);
        await verifyAvatar(id, alice.token, 0x80);
        const accepted = await sync(alice.token, "online");
        check(
            accepted.friends.length === 1 && accepted.friends[0].status === "away",
            "Accepted friends see Away",
        );
        check(
            accepted.friends[0].hasAvatar && accepted.friends[0].avatarRevision,
            "Avatar revision is available",
        );
        check(
            accepted.requestEvents.length === 1 && accepted.requestEvents[0].id === id &&
                accepted.requestEvents[0].kind === "accepted" && accepted.requestEvents[0].username === "Bob",
            "The initiator sees the acceptance alert after a later sync",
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
            repeated.events[0].id === playing.events[0].id && repeated.requestEvents[0].id === id,
            "Repeated polls retain the same deduplication IDs",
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
        const removed = await sync(alice.token, "online");
        check(removed.friends.length === 0 && removed.requestEvents.length === 0, "Removal clears the roster and alert");
        await call(`friends/${id}/avatar`, 404, alice.token);
        await call(`friends/${id}/avatar`, 404, replacementToken);

        await call("friends/requests", 204, alice.token, { friendCode: stranger.code });
        const declineId = (await sync(stranger.token, "online")).incoming[0].id;
        const absentAvatar = (await sync(alice.token, "online")).outgoing[0];
        check(!absentAvatar.hasAvatar && absentAvatar.avatarRevision === null, "Absent avatar metadata is explicit");
        await call(`friends/${declineId}/avatar`, 404, alice.token);
        await verifyAvatar(declineId, stranger.token, 0x40);
        await call("friends/remove", 204, stranger.token, { id: declineId });
        check((await sync(alice.token, "online")).requestEvents.length === 0, "A declined request creates no alert");
        await call(`friends/${declineId}/avatar`, 404, stranger.token);

        await call("friends/requests", 204, alice.token, { friendCode: stranger.code });
        const expireId = (await sync(stranger.token, "online")).incoming[0].id;
        await database.query(`
            update social_private.friendships set requested_at = statement_timestamp() - interval '8 days' where id = $1
        `, [expireId]);
        const expiredIncoming = await sync(stranger.token, "online");
        check(expiredIncoming.incoming.length === 1 && expiredIncoming.requestEvents.length === 0, "Incoming alert expires");
        await call("friends/accept", 204, stranger.token, { id: expireId });
        await database.query(`
            update social_private.friendships set accepted_at = statement_timestamp() - interval '8 days' where id = $1
        `, [expireId]);
        const expiredAcceptance = await sync(alice.token, "online");
        check(expiredAcceptance.friends.length === 1 && expiredAcceptance.requestEvents.length === 0, "Acceptance alert expires");

        await call("friends/requests", 204, alice.token, { friendCode: bob.code });
        const cancelId = (await sync(replacementToken, "online")).incoming[0].id;
        await call("friends/remove", 204, alice.token, { id: cancelId });
        check((await sync(replacementToken, "online")).requestEvents.length === 0, "A canceled request creates no alert");
        await call(`friends/${cancelId}/avatar`, 404, alice.token);

        await database.query(`
            update social_private.friendships set accepted_at = statement_timestamp() - interval '4 days' where id = $1
        `, [expireId]);
        await call("friends/requests", 204, alice.token, { friendCode: bob.code });
        const latestId = (await sync(replacementToken, "online")).incoming[0].id;
        await call("friends/accept", 204, replacementToken, { id: latestId });
        const backlog = (await sync(alice.token, "online")).requestEvents;
        check(
            backlog.length === 2 && backlog[0].id === latestId && backlog[1].id === expireId,
            "The latest alert appears first when several arrive on the same sync",
        );

        const bobLegacy = await (await call("me", 200, replacementToken, undefined, "GET", undefined, true)).json();
        check(bobLegacy.friendCode === bob.code, "A new client works before the migration lands");
        await database.exec("reset role");
        await database.exec(
            await Deno.readTextFile(new URL(
                "../migrations/20261130183912_loosey_numeric_friend_codes.sql",
                import.meta.url,
            )),
        );
        await database.exec("set role service_role");
        const numericProfile = async (token: string) =>
            (await call("me", 200, token, undefined, "GET", undefined, true)).json();
        const numericBob = await numericProfile(replacementToken);
        const numericStranger = await numericProfile(stranger.token);
        const newAccount = await enroll("New after upgrade");
        const numericNew = await numericProfile(newAccount.token);
        const codes = [numericBob.friendCode, numericStranger.friendCode, numericNew.friendCode];
        check(codes.every((code) => /^[0-9]{9}$/.test(code)) && new Set(codes).size === codes.length,
            "Existing and new accounts get unique nine-digit codes");
        check(numericBob.notificationIdentity === bob.code, "Notifications keep the same owner identity");
        const oldBob = await (await call("me", 200, replacementToken)).json();
        check(oldBob.friendCode === bob.code && !Object.hasOwn(oldBob, "notificationIdentity"),
            "Old clients still receive their old code");
        const roster = await sync(alice.token, "online", {}, true);
        const upgraded = roster.friends.find((entry) => entry.id === latestId)!;
        check(upgraded.friendCode === numericBob.friendCode && !Object.hasOwn(upgraded, "numericFriendCode"),
            "New clients receive only the shareable numeric code for accepted friends");
        check((await sync(alice.token, "online")).friends.find((entry) => entry.id === latestId)?.friendCode === bob.code,
            "Old clients still accept a mixed-version roster");
        await call("friends/requests", 204, newAccount.token, { friendCode: bob.code });
        await call("friends/requests", 204, newAccount.token, { friendCode: numericBob.friendCode });
        await call("friends/requests", 404, newAccount.token, { friendCode: "000000000" });
        await call("friends/requests", 422, newAccount.token, { friendCode: numericNew.friendCode });
        await call("friends/requests", 422, newAccount.token, { friendCode: "12345678\u0669" });
        const received = (await sync(replacementToken, "online", {}, true)).incoming;
        const sent = (await sync(newAccount.token, "online", {}, true)).outgoing;
        check(sent.length === 1 && received.length === 1 && sent[0].id === received[0].id &&
            sent[0].friendCode === numericBob.friendCode && received[0].friendCode === numericNew.friendCode,
            "Old and new requests resolve the same account and retain one relationship ID");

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
