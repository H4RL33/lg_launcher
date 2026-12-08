import { createSocialHandler } from "./handler.ts";

const revision = "e4cbe090-8ee0-472d-aeb0-805fa4a39fa9";
const bearer = "ba".repeat(32);

function check(value: unknown, description: string): asserts value {
    if (!value) throw new Error(description);
}

function fixture() {
    const calls: Record<string, unknown>[] = [];
    const handler = createSocialHandler({
        projectUrl: "https://fixture.invalid",
        serviceKey: "server-fixture-key",
        verifierKey: "42".repeat(32),
        fetch: (input, init) => {
            const url = new URL(String(input));
            if (url.hostname === "store.steampowered.com") {
                return Promise.resolve(Response.json({
                    "620": {
                        success: true,
                        data: {
                            steam_appid: 620,
                            name: "Trusted Shit Game",
                            short_description: "Trusted text",
                        },
                    },
                }));
            }
            const { command } = JSON.parse(String(init?.body));
            calls.push(command);
            if (command.action === "resolve" && command.steamAppId === 620) {
                return Promise.resolve(
                    Response.json({
                        status: 404,
                        error: "steam_metadata_required",
                    }),
                );
            }
            if (command.action === "patch") {
                return Promise.resolve(Response.json({
                    status: 200,
                    revision,
                    profile: {
                        username: command.username,
                        bio: command.bio,
                        friendCode: "L-fixture",
                        hasAvatar: false,
                    },
                }));
            }
            if (command.action === "sync") {
                return Promise.resolve(
                    Response.json({
                        status: 200,
                        friends: [],
                        incoming: [],
                        outgoing: [],
                        events: [],
                    }),
                );
            }
            return Promise.resolve(Response.json({ status: 200 }));
        },
    });
    const call = async (route: string, command: object, method = "POST") => {
        const response = await handler(
            new Request("https://fixture.invalid/social/v1/" + route, {
                method,
                headers: {
                    authorization: "Bearer " + bearer,
                    "content-type": "application/json",
                    "cf-connecting-ip": "192.0.2.7",
                    "if-match": '"' + revision + '"',
                },
                body: JSON.stringify(command),
            }),
        );
        check(response.status === 200, `${route} returned ${response.status}`);
        return calls.at(-1)!;
    };
    return { call };
}

Deno.test("community writes mask complete words and common obfuscations without changing normal text", async () => {
    const { call } = fixture();
    const post = await call("community/posts", {
        action: "create",
        kind: "poll",
        requestId: revision,
        title: "Class assignment: F.U.C.K!",
        body: "Never change Assassin's Creed or the class.",
        options: [
            "F\u200bu\u200bc\u200bk option",
            "A fullwidth ＳＨＩＴ option",
            "A sh1t option",
        ],
    });
    check(
        post.title === "Class assignment: *******!",
        "Punctuated word should be masked",
    );
    check(
        post.body === "Never change Assassin's Creed or the class.",
        "Substring matched inside a normal word",
    );
    check(
        JSON.stringify(post.options) ===
            JSON.stringify([
                "******* option",
                "A fullwidth **** option",
                "A **** option",
            ]),
        "The labels should be masked in place without changing their order",
    );
    check(post.requestId === revision, "A protocol identifier was rewritten");
    const comment = await call("community/posts", {
        action: "comment",
        postId: revision,
        body: "A piece of shit.",
    });
    check(
        comment.body === "A piece of ****." && comment.postId === revision,
        "Comment or ID was not preserved correctly",
    );
});

Deno.test("review and catalogue text are filtered independently of private ingress and moderator fields", async () => {
    const { call } = fixture();
    const review = await call("community/reviews", {
        action: "save",
        expectedRevision: revision,
        title: "Shit review",
        body: "What the fuck?",
        specs: "A shitty GPU",
        source: "Shit Store",
        verdict: "mixed",
        visibility: "friends",
    });
    check(
        review.title === "**** review" && review.body === "What the ****?" &&
            review.specs === "A ****** GPU" &&
            review.gameSource === "**** Store",
        "Some review text bypassed filtering",
    );
    check(
        typeof review.source === "string" && review.source.length === 64 &&
            review.expectedRevision === revision && review.verdict === "mixed",
        "Review identity or admission changed",
    );
    const submitted = await call("community/catalogue", {
        action: "submit",
        title: "Fuck",
        platform: "Shit platform",
        notes: "Private shit note",
    });
    check(
        submitted.title === "****" && submitted.platform === "**** platform" &&
            submitted.notes === "Private shit note",
        "Catalogue public fields and private moderation notes have different treatment",
    );
    const fetched = await call("community/catalogue", {
        action: "resolve",
        steamAppId: 620,
    });
    check(
        fetched.action === "cache_steam" &&
            fetched.title === "Trusted Shit Game",
        "Trusted Steam metadata changed",
    );
});

Deno.test("profile and friends presence mask shared text without changing account and activity identity", async () => {
    const { call } = fixture();
    const patch = await call("me", {
        username: "Fuck Player",
        bio: "Oh shit.\r\nNew line.",
    }, "PATCH");
    check(
        patch.username === "**** Player" &&
            patch.bio === "Oh ****.\nNew line." && patch.revision === revision,
        "Profile display text or revision was not handled correctly",
    );
    const presence = await call("friends/sync", {
        status: "playing",
        game: "  Shit game ",
        activityId: revision,
    });
    check(
        presence.game === "**** game" && presence.activityId === revision &&
            presence.status === "playing",
        "Shared game text or activity identity was not handled correctly",
    );
});
