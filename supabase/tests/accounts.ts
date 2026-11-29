import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

function check(condition: unknown, description: string): asserts condition {
    if (!condition) throw new Error(description);
}

function expectStatus(
    response: Response,
    expected: number,
    description: string,
) {
    check(
        response.status === expected,
        `${description} returned ${response.status}, expected ${expected}`,
    );
    check(
        response.headers.get("cache-control") === "no-store, no-transform",
        `${description} must be private`,
    );
    return response;
}

const migration = new URL(
    "../migrations/20261129235018_loosey_social_accounts.sql",
    import.meta.url,
);

Deno.test("account requests, permissions, revisions, and limits work with the database schema", async () => {
    const database = new PGlite();
    try {
        await database.exec(
            "create role anon; create role authenticated; create role service_role bypassrls",
        );
        await database.exec(await Deno.readTextFile(migration));
        const { rows } = await database.query<
            { anon_rpc: boolean; user_rpc: boolean; service_rpc: boolean }
        >(`
      select has_function_privilege('anon', 'public.loosey_social_v1(jsonb)', 'execute') as anon_rpc,
             has_function_privilege('authenticated', 'public.loosey_social_v1(jsonb)', 'execute') as user_rpc,
             has_function_privilege('service_role', 'public.loosey_social_v1(jsonb)', 'execute') as service_rpc
    `);
        check(
            !rows[0].anon_rpc && !rows[0].user_rpc && rows[0].service_rpc,
            "RPC requires the server role",
        );

        await database.exec("set role service_role");
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-key",
            verifierKey: "42".repeat(32),
            fetch: async (_url, init) => {
                const { command } = JSON.parse(String(init?.body));
                const result = await database.query<{ response: unknown }>(
                    "select public.loosey_social_v1($1::jsonb) as response",
                    [JSON.stringify(command)],
                );
                return Response.json(result.rows[0].response);
            },
        });

        const call = (
            method: string,
            route: string,
            options: {
                body?: object;
                token?: string;
                revision?: string;
                ip?: string;
            } = {},
        ) => {
            const headers = new Headers({
                "cf-connecting-ip": options.ip ?? "192.0.2.5",
            });
            if (options.body) headers.set("content-type", "application/json");
            if (options.token) {
                headers.set("authorization", `Bearer ${options.token}`);
            }
            if (options.revision) headers.set("if-match", options.revision);
            return handler(
                new Request(`https://fixture.example/social/v1/${route}`, {
                    method,
                    headers,
                    body: options.body ? JSON.stringify(options.body) : undefined,
                }),
            );
        };

        const enroll = async () => {
            const reserved = expectStatus(
                await call("POST", "registrations", { body: {} }),
                201,
                "Reservation",
            );
            const { uin, enrollmentToken } = await reserved.json();
            const enrollment = { uin, enrollmentToken };
            const activated = expectStatus(
                await call("POST", "registrations/activate", {
                    body: enrollment,
                }),
                201,
                "Activation",
            );
            const { accessToken } = await activated.json();
            return { uin, enrollment, token: accessToken as string };
        };

        const first = await enroll();
        const second = await enroll();
        const replay = expectStatus(
            await call("POST", "registrations/activate", {
                body: first.enrollment,
            }),
            401,
            "Enrollment replay",
        );
        check(
            (await replay.json()).code === "invalid_credentials",
            "Replay uses the generic credential error",
        );

        const profile = expectStatus(
            await call("GET", "me", first),
            200,
            "First profile",
        );
        const original = await profile.json();
        const revision = profile.headers.get("etag");
        check(revision?.startsWith('"'), "Read returns a strong ETag");
        expectStatus(
            await call("PATCH", "me", { ...first, body: { bio: "Hello" } }),
            428,
            "Missing revision",
        );

        const edited = expectStatus(
            await call("PATCH", "me", {
                ...first,
                revision: revision!,
                body: {
                    username: "Private fixture",
                    bio: "Cafe\u0301\r\nGame library",
                },
            }),
            200,
            "Profile update",
        );
        check(
            edited.headers.get("etag") !== revision,
            "A write changes the revision",
        );
        const updated = await edited.json();
        check(updated.bio === "Café\nGame library", "Bio uses NFC and LF");
        check(
            updated.friendCode === original.friendCode &&
                updated.hasAvatar === false,
            "Profile preserves identity",
        );
        expectStatus(
            await call("PATCH", "me", {
                ...first,
                revision: revision!,
                body: { bio: "Stale" },
            }),
            412,
            "Stale revision",
        );
        const other = expectStatus(
            await call("GET", "me", second),
            200,
            "Second profile",
        );
        const otherProfile = await other.json();
        check(
            otherProfile.bio === "" &&
                otherProfile.friendCode !== original.friendCode,
            "Profiles are isolated",
        );
        expectStatus(
            await call("PATCH", "me", {
                ...second,
                revision: edited.headers.get("etag")!,
                body: { bio: "Wrong owner" },
            }),
            412,
            "Cross-account revision",
        );

        const signIn = expectStatus(
            await call("POST", "sessions", {
                body: { uin: first.uin.replaceAll("-", "") },
            }),
            200,
            "Sign-in on another session",
        );
        const reopened = await signIn.json();
        expectStatus(
            await call("DELETE", "session", first),
            204,
            "Sign-out",
        );
        expectStatus(
            await call("DELETE", "session", first),
            204,
            "Repeat sign-out",
        );
        expectStatus(
            await call("GET", "me", first),
            401,
            "Revoked bearer",
        );
        expectStatus(
            await call("GET", "me", { token: reopened.accessToken }),
            200,
            "Separate bearer",
        );

        const unknown = first.uin === "0000-0000-0000-0000" ? "1000200030004000" : "0000000000000000";
        for (let attempt = 1; attempt <= 6; attempt++) {
            const spelling = attempt % 2 === 0 ? unknown.replace(/(.{4})(?=.)/g, "$1-") : unknown;
            const denied = expectStatus(
                await call("POST", "sessions", {
                    body: { uin: spelling },
                    ip: `198.51.100.${attempt}`,
                }),
                attempt <= 5 ? 401 : 429,
                "Shared candidate budget",
            );
            if (attempt === 6) {
                check(
                    Number(denied.headers.get("retry-after")) > 0,
                    "Throttling returns a retry delay",
                );
            } else {
                check(
                    (await denied.json()).code === "invalid_credentials",
                    "Unknown credential uses the generic error",
                );
            }
        }

        const saturatedIp = "203.0.113.20";
        for (let attempt = 1; attempt <= 121; attempt++) {
            expectStatus(
                await call("GET", "me", {
                    token: "ef".repeat(32),
                    ip: saturatedIp,
                }),
                attempt <= 120 ? 401 : 429,
                "Session source allowance",
            );
        }
        expectStatus(
            await call("GET", "me", {
                token: reopened.accessToken,
                ip: "203.0.113.21",
            }),
            200,
            "Separate source within the network",
        );
        expectStatus(
            await call("POST", "sessions", {
                body: { uin: second.uin },
                ip: saturatedIp,
            }),
            200,
            "Session allowance is separate from sign-in",
        );
    } finally {
        await database.close();
    }
});
