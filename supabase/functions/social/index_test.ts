import { createSocialHandler } from "./handler.ts";

const revision = "e4cbe090-8ee0-472d-aeb0-805fa4a39fa9";
const testKey = "aa".repeat(32);
const testToken = "bb".repeat(32);
const expiresAt = "2026-11-30T01:23:45.000Z";

function assert(condition: unknown, description: string): asserts condition {
    if (!condition) throw new Error(description);
}

function fixture(results: Record<string, unknown>[], proofNow?: () => number) {
    const calls: Record<string, unknown>[] = [];
    const handle = createSocialHandler({
        projectUrl: "https://fixture.invalid",
        serviceKey: "fixture-server-only-key",
        verifierKey: testKey,
        proofEnabled: proofNow !== undefined,
        proofThreshold: 1n << 63n,
        proofNow,
        fetch: (input, init) => {
            assert(input === "https://fixture.invalid/rest/v1/rpc/loosey_social_v1", "RPC destination");
            const headers = new Headers(init?.headers);
            assert(headers.get("apikey") === "fixture-server-only-key", "server API key");
            assert(headers.get("authorization") === "Bearer fixture-server-only-key", "server authorization");
            calls.push(JSON.parse(String(init?.body)).command);
            const result = results.shift();
            assert(result, "unexpected RPC request");
            return Promise.resolve(Response.json(result));
        },
    });
    return { handle, calls };
}

Deno.test("binds sign-in work to the source and canonical number and rejects invalid work", async () => {
    let clock = Date.now();
    const { handle, calls } = fixture([
        { status: 204 },
        { status: 204 },
        { status: 204 },
        { status: 204 },
        { status: 204 },
        { status: 204 },
        { status: 204 },
        { status: 204 },
        { status: 200, expiresAt },
        { status: 204 },
        { status: 409, error: "invalid_proof" },
        { status: 204 },
    ], () => clock);
    const uin = "0027418300495310";
    const challengeResponse = await send(handle, "challenges", "POST", JSON.stringify({ action: "signin", uin }));
    assert(challengeResponse.status === 200, "sign-in challenge issued");
    const challenge = await challengeResponse.json();
    assert(challenge.version === 1 && challenge.stages === 32 && challenge.expiresIn === 120, "bounded challenge");
    assert(!JSON.stringify(challenge).includes(uin), "challenge response does not contain UIN");
    const proof = await solveChallenge(challenge);
    const attempt = (path: string, payload: object, ip?: string) =>
        send(handle, path, "POST", JSON.stringify(payload), ip ? { "cf-connecting-ip": ip } : undefined);
    assert((await attempt("sessions", { uin, proof }, "192.0.2.18")).status === 409, "different source denied");
    assert((await attempt("sessions", { uin: "0027418300495311", proof })).status === 409, "different UIN denied");
    assert((await attempt("registrations", { proof })).status === 409, "different action denied");
    const badStamps = [proof.stamps[0].slice(1), ...proof.stamps.slice(1)];
    assert((await attempt("sessions", { uin, proof: { ...proof, stamps: badStamps } })).status === 409, "malformed work denied");
    const failedStamp = await failingFirstStamp(challenge);
    assert((await attempt("sessions", { uin, proof: { ...proof, stamps: [failedStamp, ...proof.stamps.slice(1)] } })).status === 409,
        "validly encoded work with a failed hash denied");
    const duplicatedProof = JSON.stringify({ uin, proof }).replace('"stamps":', '"stamp\\u0073":[],"stamps":');
    assert((await send(handle, "sessions", "POST", duplicatedProof)).status === 409, "duplicate decoded proof keys denied");
    assert((await attempt("sessions", { uin: "0027-4183-0049-5310", proof })).status === 200, "valid work signed in");
    assert(calls[8].action === "signin" && calls[8].proofNonce === challenge.seed &&
        typeof calls[8].proofExpiresAt === "string" && !Object.hasOwn(calls[8], "proof"), "RPC receives replay metadata only");
    assert((await attempt("sessions", { uin, proof })).status === 409, "replayed work stays rejected");
    clock += 120_001;
    assert((await attempt("sessions", { uin, proof })).status === 409, "expired work denied before sign-in");
    assert(calls.length === 12 && !JSON.stringify(calls).includes(uin), "no raw UIN or unexpected RPC");
});

Deno.test("proves enrollment before issuing a UIN and keeps proof throttling separate", async () => {
    const { handle, calls } = fixture([
        { status: 429, retryAfter: 20 },
        { status: 204 },
        { status: 429, retryAfter: 35 },
        { status: 204 },
        { status: 201, expiresAt },
    ], Date.now);
    const challenge = () => send(handle, "challenges", "POST", '{"action":"reserve"}');
    const refused = await challenge();
    assert(refused.status === 429 && refused.headers.get("retry-after") === "20", "issuance limit retained");
    const offer = await (await challenge()).json();
    const proof = await solveChallenge(offer);
    const enroll = () => send(handle, "registrations", "POST", JSON.stringify({ proof }));
    const verificationLimit = await enroll();
    assert(verificationLimit.status === 429 && verificationLimit.headers.get("retry-after") === "35", "verification limit retained");
    assert((await enroll()).status === 201, "approved work issues the UIN");
    assert(calls.map((call) => call.action).join(",") === "challenge,challenge,verify_proof,verify_proof,reserve",
        "admission occurs before verification and credential access");
});

async function solveChallenge(challenge: { seed: string; threshold: string; challenge: string }) {
    const input = new Uint8Array(60);
    const seed = challenge.seed.match(/../g)!;
    input.set(seed.map((value) => Number.parseInt(value, 16)));
    const fields = new DataView(input.buffer);
    const stamps: string[] = [];
    for (let stage = 0; stage < 32; stage++) {
        fields.setUint32(16, stage, true);
        for (let stamp = 0n;; stamp++) {
            fields.setBigUint64(52, stamp, true);
            const digest = await crypto.subtle.digest("SHA-256", input);
            if (new DataView(digest).getBigUint64(0, true) >= BigInt(challenge.threshold)) continue;
            stamps.push(stamp.toString(16).padStart(16, "0"));
            input.set(new Uint8Array(digest), 20);
            break;
        }
    }
    return { challenge: challenge.challenge, stamps };
}

async function failingFirstStamp(challenge: { seed: string; threshold: string }) {
    const input = new Uint8Array(60);
    input.set(challenge.seed.match(/../g)!.map((value) => Number.parseInt(value, 16)));
    const fields = new DataView(input.buffer);
    for (let stamp = 0n;; stamp++) {
        fields.setBigUint64(52, stamp, true);
        const digest = await crypto.subtle.digest("SHA-256", input);
        if (new DataView(digest).getBigUint64(0, true) >= BigInt(challenge.threshold)) {
            return stamp.toString(16).padStart(16, "0");
        }
    }
}

function send(
    handle: (request: Request) => Promise<Response>,
    path: string,
    method: string,
    payload?: string,
    extraHeaders?: HeadersInit,
) {
    const headers = new Headers(extraHeaders);
    if (!headers.has("cf-connecting-ip")) headers.set("cf-connecting-ip", "192.0.2.17");
    if (payload !== undefined && !headers.has("content-type")) {
        headers.set("content-type", "application/json; charset=utf-8");
    }
    return handle(
        new Request(`https://fixture.invalid/functions/v1/social/v1/${path}`, { method, headers, body: payload }),
    );
}

Deno.test("reserves a grouped UIN and retries only a reported allocation collision", async () => {
    const { handle, calls } = fixture([{ status: 409, error: "collision" }, { status: 201, expiresAt }]);
    const response = await send(handle, "registrations", "POST", "{}");
    const offer = await response.json();
    assert(
        response.status === 201 && response.headers.get("cache-control") === "no-store, no-transform",
        "enrollment response",
    );
    assert(/^([0-9]{4}-){3}[0-9]{4}$/.test(offer.uin), "grouped ASCII UIN");
    assert(
        /^[a-f0-9]{64}$/.test(offer.enrollmentToken) && offer.expiresAt === expiresAt,
        "opaque enrollment token and expiry",
    );
    assert(calls.length === 2 && calls.every((call) => call.action === "reserve"), "bounded collision retry");
    assert(calls[0].verifier !== calls[1].verifier, "fresh allocation on collision");
    const sent = JSON.stringify(calls);
    assert(
        !sent.includes(offer.uin.replaceAll("-", "")) && !sent.includes(offer.enrollmentToken),
        "RPC receives only digests",
    );
});

Deno.test("shares admission for grouped, plain, and malformed activation attempts", async () => {
    const { handle, calls } = fixture([
        { status: 200, expiresAt },
        { status: 401, error: "invalid_credentials" },
        { status: 429, error: "rate_limited", retryAfter: 60 },
    ]);
    const plain = await send(handle, "sessions", "POST", '{"uin":"0027418300495310"}');
    const session = await plain.json();
    assert(plain.status === 200 && /^[a-f0-9]{64}$/.test(session.accessToken), "sign-in token");
    const malformed = await send(
        handle,
        "registrations/activate",
        "POST",
        '{"uin":"0027-4183-0049-5310","enrollmentToken":"bad"}',
    );
    assert(
        malformed.status === 401 && (await malformed.json()).code === "invalid_credentials",
        "generic activation failure",
    );
    const oversized = await send(handle, "sessions", "POST", "x".repeat(513));
    assert(
        oversized.status === 429 && oversized.headers.get("retry-after") === "60",
        "limiter still charges oversized requests",
    );
    assert(
        calls[0].candidate === calls[1].candidate && calls[0].candidate !== calls[0].verifier,
        "canonical and domain-separated candidate",
    );
    assert(calls[1].errorStatus === 401 && calls[2].errorStatus === 413, "RPC receives stable request errors");
    assert(!JSON.stringify(calls).includes(session.accessToken), "session token stays out of Postgres");
});

Deno.test("takes network admission from the trusted header across address spellings", async () => {
    const { handle, calls } = fixture(Array.from({ length: 4 }, () => ({ status: 401, error: "invalid_credentials" })));
    const signIn = (source: string) =>
        send(handle, "sessions", "POST", "{}", { "cf-connecting-ip": source, "x-forwarded-for": "8.8.8.8" });
    assert(
        (await signIn("192.0.2.17, 192.0.2.18")).status === 503 && calls.length === 0,
        "ambiguous ingress fails closed",
    );
    await signIn("192.0.2.17");
    await signIn("::ffff:192.0.2.17");
    await signIn("2001:db8:1:2:0:0:0:3");
    await signIn("2001:db8:1:2::4");
    assert(
        calls[0].source === calls[1].source && calls[0].network === calls[1].network,
        "IPv4-mapped address shares admission",
    );
    assert(
        calls[2].source !== calls[3].source && calls[2].network === calls[3].network,
        "IPv6 network shares admission",
    );
    assert(
        calls.every((call) => typeof call.source === "string" && call.source !== call.network),
        "source and network are separate digests",
    );
});

Deno.test("normalizes profile text and sends only the authenticated patch fields", async () => {
    const profile = { username: "É", bio: "One\nTwo", hasAvatar: false, friendCode: "L-test" };
    const { handle, calls } = fixture([{ status: 200, profile, revision }, { status: 422, error: "invalid_profile" }, {
        status: 412,
        error: "revision_conflict",
    }]);
    const headers = { authorization: `Bearer ${testToken}`, "if-match": `"${revision}"` };
    const changed = await send(
        handle,
        "me",
        "PATCH",
        JSON.stringify({ username: "E\u0301", bio: "One\r\nTwo" }),
        headers,
    );
    assert(changed.status === 200 && changed.headers.get("etag") === `"${revision}"`, "strong profile ETag");
    assert((await changed.json()).friendCode === profile.friendCode, "profile response");
    assert(calls[0].username === profile.username && calls[0].bio === profile.bio, "NFC and LF normalization");
    assert(
        calls[0].revision === revision && calls[0].sessionDigest !== testToken,
        "concrete revision and token digest",
    );
    const rejected = await send(handle, "me", "PATCH", '{"bio":"a","bio":"b"}', headers);
    assert(
        rejected.status === 422 && calls[1].errorStatus === 422 && !Object.hasOwn(calls[1], "bio"),
        "duplicate fields rejected",
    );
    const wildcard = await send(handle, "me", "PATCH", "{}", { ...headers, "if-match": "*" });
    assert(
        wildcard.status === 412 && calls[2].errorStatus === 412 && !Object.hasOwn(calls[2], "revision"),
        "wildcard cannot overwrite profile",
    );
});

Deno.test("rejects absent authentication and does not expose its backend failure", async () => {
    const { handle, calls } = fixture([]);
    const anonymous = await send(handle, "me", "GET");
    assert(anonymous.status === 401 && calls.length === 0, "anonymous read stops at Edge");
    const denied = await send(handle, "me", "GET", undefined, { authorization: `Bearer ${testToken}` });
    assert(denied.status === 503 && (await denied.json()).code === "unavailable", "safe upstream failure");
});

Deno.test("reads a private avatar as bounded, non-cacheable pixels", async () => {
    const avatar = `${"AQID".repeat(21845)}BA==`;
    const { handle, calls } = fixture([{ status: 200, avatar }, { status: 404 }, { status: 200, avatar: "bad" }]);
    const bearer = { authorization: `Bearer ${testToken}` };

    assert((await send(handle, "me/avatar", "GET")).status === 401 && calls.length === 0, "anonymous avatar read");
    const image = await send(handle, "me/avatar", "GET", undefined, bearer);
    const pixels = new Uint8Array(await image.arrayBuffer());
    assert(
        image.status === 200 && image.headers.get("content-type") === "application/octet-stream",
        "avatar media type",
    );
    assert(image.headers.get("cache-control") === "no-store, no-transform", "avatars are not cacheable");
    assert(image.headers.get("x-content-type-options") === "nosniff", "avatar nosniff header");
    assert(pixels.length === 65536 && pixels[0] === 1 && pixels.at(-1) === 4, "exact avatar pixels");
    assert(calls[0].action === "get" && calls[0].includeAvatar === true, "avatar uses owner profile access");
    assert((await send(handle, "me/avatar", "GET", undefined, bearer)).status === 404, "missing avatar");
    assert(
        (await send(handle, "me/avatar", "GET", undefined, bearer)).status === 503,
        "reject malformed stored avatar",
    );
});

Deno.test("distinguishes omitted, removed, and replaced avatars in authenticated patches", async () => {
    const profile = { username: "Player", bio: "", hasAvatar: true, friendCode: "L-test" };
    const avatar = `${"AQID".repeat(21845)}BA==`;
    const { handle, calls } = fixture([
        { status: 200, profile, revision },
        { status: 200, profile: { ...profile, hasAvatar: false }, revision },
        { status: 200, profile, revision },
        { status: 422, error: "invalid_profile" },
        { status: 413, error: "body_too_large" },
    ]);
    const headers = { authorization: `Bearer ${testToken}`, "if-match": `"${revision}"` };
    const sendPatch = (body: string) => send(handle, "me", "PATCH", body, headers);

    assert((await sendPatch(JSON.stringify({ avatar, username: "Player" }))).status === 200, "replace avatar");
    assert(calls[0].avatar === avatar && calls[0].username === "Player", "avatar and text use one patch");
    assert((await sendPatch('{"avatar":null}')).status === 200 && calls[1].avatar === null, "remove avatar");
    await sendPatch('{"bio":"Hello"}');
    assert(!Object.hasOwn(calls[2], "avatar"), "omitted avatar preserves the image");
    const malformed = await sendPatch(JSON.stringify({ avatar: `${avatar.slice(0, -3)}B==` }));
    assert(malformed.status === 422 && !Object.hasOwn(calls[3], "avatar"), "noncanonical avatar rejected");
    assert((await sendPatch(" ".repeat(128 * 1024 + 1))).status === 413, "bounded profile body");
});

Deno.test("admits private session operations using the same trusted network", async () => {
    const { handle, calls } = fixture([
        { status: 401, error: "invalid_credentials" },
        { status: 429, error: "rate_limited", retryAfter: 30 },
        { status: 204 },
        { status: 204 },
    ]);
    const bearer = { authorization: `Bearer ${testToken}` };
    const missingIp = { ...bearer, "cf-connecting-ip": "", "x-forwarded-for": "192.0.2.17" };
    const blocked = await send(handle, "me", "GET", undefined, missingIp);
    assert(blocked.status === 503 && calls.length === 0, "untrusted forwarded IP does not reach storage");
    const missingToken = await send(handle, "session", "DELETE");
    assert(missingToken.status === 401 && calls.length === 0, "invalid revoke stays at the Edge");

    await send(handle, "sessions", "POST", "{}");
    const limited = await send(handle, "me", "GET", undefined, bearer);
    assert(limited.status === 429 && limited.headers.get("retry-after") === "30", "session lookup is quota-limited");
    const revoked = await send(handle, "session", "DELETE", undefined, bearer);
    const retried = await send(handle, "session", "DELETE", undefined, bearer);
    assert(
        revoked.status === 204 && retried.status === 204 && !retried.body,
        "valid-shaped repeat sign-out is idempotent",
    );
    assert(
        calls.every((call) => call.source === calls[0].source && call.network === calls[0].network),
        "consistent admission keys",
    );
});

Deno.test("uses the default Supabase secret key only in the API key header", async () => {
    let calls = 0;
    const handle = createSocialHandler({
        projectUrl: "https://fixture.invalid",
        serviceKey: "fixture-legacy-server-key",
        secretKeys: '{"default":"sb_secret_fixture"}',
        verifierKey: testKey.toUpperCase(),
        fetch: (_input, init) => {
            const headers = new Headers(init?.headers);
            assert(headers.get("apikey") === "sb_secret_fixture", "default modern server key selected");
            assert(!headers.has("authorization"), "modern key is not sent as a bearer JWT");
            calls++;
            return Promise.resolve(Response.json({ status: 401, error: "invalid_credentials" }));
        },
    });
    const denied = await send(handle, "sessions", "POST", "{}");
    assert(denied.status === 401 && calls === 1, "server-only key authenticates the RPC");
});
