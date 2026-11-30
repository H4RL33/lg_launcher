import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

Deno.test("per-game activity requires current friendship and sharing, and publishes each milestone once", async () => {
    const database = new PGlite();
    try {
        await database.exec(
            "create role anon; create role authenticated; create role service_role bypassrls",
        );
        for (
            const name of [
                "20261129235018_loosey_social_accounts.sql",
                "20261130071221_loosey_social_profile_avatars.sql",
                "20261130073501_loosey_social_friends.sql",
                "20261130075723_loosey_social_request_alerts.sql",
                "20261130104604_loosey_numeric_friend_codes.sql",
                "20261130104838_loosey_game_activity.sql",
            ]
        ) {
            await database.exec(
                await Deno.readTextFile(
                    new URL("../migrations/" + name, import.meta.url),
                ),
            );
        }
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-key",
            verifierKey: "42".repeat(32),
            fetch: async (url, init) => {
                const name = new URL(String(url)).pathname.split("/").at(-1);
                check(
                    name === "loosey_friends_v1" ||
                        name === "loosey_social_v1" ||
                        name === "loosey_game_activity_v1",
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
            path: string,
            expected: number,
            token?: string,
            body?: object,
            method?: string,
        ) => {
            const headers = new Headers({ "cf-connecting-ip": "192.0.2.7" });
            if (token) headers.set("authorization", "Bearer " + token);
            if (body) headers.set("content-type", "application/json");
            const response = await handler(
                new Request("https://fixture.example/social/v1/" + path, {
                    method: method ?? (body ? "POST" : "GET"),
                    headers,
                    body: body && JSON.stringify(body),
                }),
            );
            check(
                response.status === expected,
                `${path} returned ${response.status}, expected ${expected}`,
            );
            check(
                response.headers.get("cache-control") ===
                    "no-store, no-transform",
                "Activity can be cached",
            );
            return response;
        };
        const enroll = async () => {
            const { uin, enrollmentToken } =
                await (await call("registrations", 201, undefined, {})).json();
            const { accessToken } =
                await (await call("registrations/activate", 201, undefined, {
                    uin,
                    enrollmentToken,
                })).json();
            const { friendCode } = await (await call("me", 200, accessToken))
                .json();
            return { token: accessToken as string, code: friendCode as string };
        };
        const author = await enroll();
        const reader = await enroll();
        const stranger = await enroll();
        const game = { steamAppId: 570 };
        const lookup = async (token: string, steamAppId = 570) =>
            await (await call("games/activity", 200, token, { steamAppId }))
                .json();
        const write = (body: object) =>
            call("games/activity", 204, author.token, body);
        const empty = (result: { players: unknown[]; activities: unknown[] }) =>
            result.players.length === 0 && result.activities.length === 0;

        await call("games/activity", 401, undefined, game);
        await call("games/activity", 422, author.token, {
            steamAppId: 2_147_483_648,
        });
        await call("games/activity", 422, author.token, {
            events: [[570, "installed"]],
        });
        await call("games/activity", 422, author.token, {
            sharing: false,
            events: [[570, "added"]],
        });
        await call("friends/requests", 204, author.token, {
            friendCode: reader.code,
        });
        const { incoming } =
            await (await call("friends/sync", 200, reader.token, {
                status: "online",
            })).json();
        await write({ events: [[570, "added"]] });
        check(
            empty(await lookup(reader.token)),
            "Pending peer could see game activity",
        );
        await call("friends/accept", 204, reader.token, { id: incoming[0].id });

        const addOnly = await lookup(reader.token);
        check(
            addOnly.players.length === 0 && addOnly.activities.length === 0,
            "A pre-friendship add appeared as a play or feed item",
        );
        await write({
            events: [[570, "first_played"], [571, "added"], [572, "played"]],
        });
        await write({
            events: [[570, "first_played"], [570, "played"], [571, "added"]],
        });
        const visible = await lookup(reader.token);
        check(
            visible.players.length === 1 &&
                visible.players[0].id === incoming[0].id &&
                visible.players[0].hasAvatar === false,
            "The matching accepted player is missing",
        );
        check(
            visible.activities.length === 1 &&
                visible.activities[0].kind === "first_played" &&
                visible.activities[0].friendId === incoming[0].id,
            "Retried or alternate play labels duplicated the milestone",
        );
        const justAdded = await lookup(reader.token, 571);
        check(
            justAdded.players.length === 0 &&
                justAdded.activities.length === 1 &&
                justAdded.activities[0].kind === "added",
            "A library add needs a feed item without implying play",
        );
        check(
            (await lookup(reader.token, 572)).activities[0].kind === "played",
            "Prior local play received the wrong label",
        );
        check(
            empty(await lookup(reader.token, 573)) &&
                empty(await lookup(stranger.token)),
            "Activity leaked across app IDs or accounts",
        );

        await write({ sharing: false });
        await write({ events: [[573, "first_played"]] });
        check(
            empty(await lookup(reader.token)),
            "Sharing off exposed prior activity",
        );
        await write({ sharing: true });
        check(
            empty(await lookup(reader.token)) &&
                empty(await lookup(reader.token, 573)),
            "Sharing off preserved or accepted activity",
        );
        await write({ events: [[570, "played"]] });
        await call("session", 204, author.token, undefined, "DELETE");
        await call("games/activity", 401, author.token, game);
        check(
            (await lookup(reader.token)).players.length === 1,
            "Signing out erased previously shared activity",
        );
        await call("friends/remove", 204, reader.token, { id: incoming[0].id });
        check(
            empty(await lookup(reader.token)),
            "Friend removal did not revoke access",
        );

        await database.exec("reset role");
        const grants = await database.query<{ allowed: boolean }>(
            "select has_function_privilege('anon', 'public.loosey_game_activity_v1(jsonb)', 'execute') or " +
                "has_function_privilege('authenticated', 'public.loosey_game_activity_v1(jsonb)', 'execute') or " +
                "has_table_privilege('anon', 'social_private.game_activity', 'select') or " +
                "has_table_privilege('authenticated', 'social_private.game_activity', 'select') as allowed",
        );
        check(
            !grants.rows[0].allowed,
            "Public roles can use the activity RPC or read private milestones",
        );
    } finally {
        await database.close();
    }
});
