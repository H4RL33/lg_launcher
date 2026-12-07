import { defaultProofThreshold, issueChallenge, type ProofAction, verifyProof } from "./proof.ts";
import { gameActivityFields } from "./game_activity.ts";
import { createScreenshotHandler } from "./screenshots.ts";

type FriendAction = "request" | "accept" | "remove" | "sync" | "avatar";
type Action = ProofAction | "challenge" | "verify_proof" | "activate" | "get" | "patch" | "revoke" | "game_activity" | FriendAction;

interface HandlerOptions {
    projectUrl?: string;
    serviceKey?: string;
    secretKeys?: string;
    verifierKey?: string;
    proofEnabled?: boolean;
    proofThreshold?: bigint;
    proofNow?: () => number;
    fetch?: typeof fetch;
}

interface RequestError {
    error: string;
    errorStatus: number;
}

interface Command extends Partial<RequestError> {
    action: Action;
    source?: string;
    network?: string;
    candidate?: string;
    verifier?: string;
    enrollmentDigest?: string;
    sessionDigest?: string;
    friendCode?: string;
    revision?: string;
    username?: string;
    bio?: string;
    avatar?: string | null;
    includeAvatar?: boolean;
    includeStorage?: boolean;
    id?: string;
    status?: string;
    game?: string;
    activityId?: string;
    proofNonce?: string;
    proofExpiresAt?: string;
    rememberSession?: boolean;
}

interface ParsedBody {
    fields: Record<string, unknown> | null;
    unique: boolean;
    byteLength?: number;
    tooLarge?: boolean;
}

interface RpcFriend {
    friendCode: string;
    numericFriendCode?: string;
}

interface RpcResult {
    status: number;
    error?: string;
    expiresAt?: string;
    retryAfter?: number;
    revision?: string;
    profile?: RpcFriend & { username: string; bio: string; hasAvatar: boolean };
    avatar?: string;
    usedBytes?: number;
    limitBytes?: number;
    friends?: RpcFriend[];
    incoming?: RpcFriend[];
    outgoing?: RpcFriend[];
    events?: unknown[];
    requestEvents?: unknown[];
    players?: unknown[];
    activities?: unknown[];
}

const routes = new Map<string, Action>([
    ["POST /v1/challenges", "challenge"],
    ["POST /v1/registrations", "reserve"],
    ["POST /v1/registrations/activate", "activate"],
    ["POST /v1/sessions", "signin"],
    ["GET /v1/me", "get"],
    ["GET /v1/me/avatar", "get"],
    ["GET /v1/me/storage", "get"],
    ["PATCH /v1/me", "patch"],
    ["DELETE /v1/session", "revoke"],
    ["POST /v1/friends/requests", "request"],
    ["POST /v1/friends/accept", "accept"],
    ["POST /v1/friends/remove", "remove"],
    ["POST /v1/friends/sync", "sync"],
    ["POST /v1/games/activity", "game_activity"],
]);

const tokenPattern = /^[a-f0-9]{64}$/i;
const revisionPattern = "[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}";
const matchRevision = new RegExp(`^"(${revisionPattern})"$`);
const bareRevision = new RegExp(`^${revisionPattern}$`);
const friendAvatarPath = new RegExp(`^/v1/friends/(${revisionPattern})/avatar$`, "i");
const numericFriendCodePattern = /^[0-9]{9}$/;
const controlPattern = /\p{Cc}/u;
const encoder = new TextEncoder();
const segmenter = new Intl.Segmenter("und", { granularity: "grapheme" });
const emptyBody: ParsedBody = { fields: null, unique: false };
const invalidUin = { error: "invalid_credentials", errorStatus: 401 };
const invalidProfile = { error: "invalid_profile", errorStatus: 422 };
const invalidFriend = { error: "invalid_friend_request", errorStatus: 422 };
const bodyTooLarge = { error: "body_too_large", errorStatus: 413 };
const maxInFlight = 32;
const maxAllocationAttempts = 4;
const avatarBytes = 128 * 128 * 4;
const avatarBase64Length = Math.ceil(avatarBytes / 3) * 4;
const profileBodyLimit = 128 * 1024;
const credentialBodyLimit = 512;
const proofBodyLimit = 2048;

function reply(status: number, body?: object, extra?: HeadersInit): Response {
    const headers = new Headers(extra);
    headers.set("Cache-Control", "no-store, no-transform");
    headers.set("X-Content-Type-Options", "nosniff");
    if (body instanceof ArrayBuffer) return new Response(body, { status, headers });
    if (body !== undefined) headers.set("Content-Type", "application/json; charset=utf-8");
    return new Response(body === undefined ? null : JSON.stringify(body), { status, headers });
}

function error(status: number, code: string): Response {
    return reply(status, { code });
}

function rpcRejection(result: RpcResult, publicRejection: string): Response {
    switch (result.status) {
        case 401:
            return error(401, publicRejection);
        case 409:
            return result.error === "invalid_proof" || result.error === "storage_quota_exceeded" ||
                    result.error === "session_limit_reached"
                ? error(409, result.error)
                : error(503, "unavailable");
        case 412:
            return error(412, "revision_conflict");
        case 413:
            return error(413, "body_too_large");
        case 422:
            return error(422, publicRejection);
        case 428:
            return error(428, "precondition_required");
        case 429: {
            const seconds = result.retryAfter;
            if (typeof seconds !== "number" || !Number.isSafeInteger(seconds) || seconds < 1) {
                return error(503, "unavailable");
            }
            return reply(429, { code: "rate_limited" }, { "Retry-After": String(seconds) });
        }
        default:
            return error(503, "unavailable");
    }
}

function toHex(bytes: Uint8Array): string {
    return Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
}

function fromHex(value: string): Uint8Array<ArrayBuffer> {
    const bytes = new Uint8Array(value.length / 2);
    for (let offset = 0; offset < bytes.length; offset++) {
        bytes[offset] = Number.parseInt(value.slice(offset * 2, offset * 2 + 2), 16);
    }
    return bytes;
}

function importHmac(secret: BufferSource): Promise<CryptoKey> {
    return crypto.subtle.importKey("raw", secret, { name: "HMAC", hash: "SHA-256" }, false, ["sign", "verify"]);
}

function hmac(key: CryptoKey, text: string): Promise<ArrayBuffer> {
    return crypto.subtle.sign("HMAC", key, encoder.encode(text));
}

async function keyedDigest(key: CryptoKey, text: string): Promise<string> {
    return toHex(new Uint8Array(await hmac(key, text)));
}

async function tokenDigest(token: string): Promise<string> {
    return toHex(new Uint8Array(await crypto.subtle.digest("SHA-256", encoder.encode(token))));
}

function randomHex(size: number): string {
    return toHex(crypto.getRandomValues(new Uint8Array(size)));
}

function newUin(): string {
    let digits = "";
    while (digits.length < 16) {
        for (const byte of crypto.getRandomValues(new Uint8Array(24))) {
            // Reject the incomplete tail of the byte range before taking the remainder.
            if (byte < 250) digits += String(byte % 10);
        }
    }
    return digits.slice(0, 16);
}

function canonicalUin(value: unknown): string | undefined {
    if (typeof value !== "string") return undefined;
    if (value.length === 16 && /^[0-9]{16}$/.test(value)) return value;
    if (value.length === 19 && /^(?:[0-9]{4}-){3}[0-9]{4}$/.test(value)) return value.replaceAll("-", "");
    return undefined;
}

function addressParts(header: string | null): { source: string; network: string } | null {
    if (!header || header.length > 45) return null;
    if (!header.includes(":")) {
        const parts = header.split(".");
        if (parts.length !== 4 || parts.some((part) => !/^(0|[1-9][0-9]{0,2})$/.test(part) || Number(part) > 255)) {
            return null;
        }
        return { source: header, network: `${parts.slice(0, 3).join(".")}.0/24` };
    }

    if (!/^[a-f0-9:.]+$/i.test(header)) return null;
    let address: string;
    try {
        address = new URL(`http://[${header}]/`).hostname.slice(1, -1);
    } catch {
        return null;
    }

    const [head, tail] = address.split("::");
    const prefix = head ? head.split(":") : [];
    const suffix = tail ? tail.split(":") : [];
    const middle = tail === undefined ? [] : Array<string>(8 - prefix.length - suffix.length).fill("0");
    const groups = [...prefix, ...middle, ...suffix];
    if (groups.slice(0, 5).every((part) => part === "0") && groups[5] === "ffff") {
        const high = Number.parseInt(groups[6], 16);
        const low = Number.parseInt(groups[7], 16);
        return addressParts(`${high >> 8}.${high & 255}.${low >> 8}.${low & 255}`);
    }
    return { source: address, network: `${groups.slice(0, 4).join(":")}::/64` };
}

async function readJson(request: Request, limit: number, signal: AbortSignal, allowProof = false): Promise<ParsedBody> {
    const advertisedLength = request.headers.get("content-length");
    if (advertisedLength !== null && Number(advertisedLength) > limit) return { ...emptyBody, tooLarge: true };
    if (!request.body) return emptyBody;

    const reader = request.body.getReader();
    const cancel = () => {
        void reader.cancel().catch(() => {});
    };
    signal.throwIfAborted();
    signal.addEventListener("abort", cancel, { once: true });
    const bytes = new Uint8Array(limit);
    let total = 0;
    try {
        for (;;) {
            const { done, value } = await reader.read();
            signal.throwIfAborted();
            if (done) break;
            if (total + value.byteLength > limit) {
                cancel();
                return { ...emptyBody, tooLarge: true };
            }
            bytes.set(value, total);
            total += value.byteLength;
        }
    } finally {
        signal.removeEventListener("abort", cancel);
        reader.releaseLock();
    }

    const rejected = { ...emptyBody, byteLength: total };
    const mediaType = request.headers.get("content-type") ?? "";
    if (!/^application\/json(?:\s*;\s*charset\s*=\s*(?:utf-8|"utf-8"))?$/i.test(mediaType)) return rejected;

    try {
        const json = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true }).decode(bytes.subarray(0, total));
        const data = JSON.parse(json);
        if (!data || typeof data !== "object" || Array.isArray(data)) return rejected;

        // JSON.parse replaces duplicate keys. Count separators outside quoted strings to reject them.
        // The proof object is the only accepted nested object. Its stamps are a flat array.
        const proof = allowProof ? data.proof : undefined;
        const proofFields = proof && typeof proof === "object" && !Array.isArray(proof) ? Object.keys(proof).length : 0;
        let separators = 0;
        for (const [token] of json.matchAll(/"(?:[^"\\]|\\.)*"|:/gs)) {
            if (token === ":") separators++;
        }
        return { fields: data, unique: separators === Object.keys(data).length + proofFields, byteLength: total };
    } catch {
        return rejected;
    }
}

function hasAllowedFields(body: ParsedBody, ...allowed: string[]): boolean {
    return body.fields !== null && body.unique &&
        Object.entries(body.fields).every(([name, value]) =>
            allowed.includes(name) && (typeof value === "string" ||
                (name === "proof" && value !== null && typeof value === "object" && !Array.isArray(value)) ||
                (value === null && (name === "avatar" || name === "game" || name === "activityId")))
        );
}

function isFriendAction(action: Action): action is FriendAction {
    return action === "request" || action === "accept" || action === "remove" ||
        action === "sync" || action === "avatar";
}

function friendFields(
    action: FriendAction,
    body: ParsedBody,
): Partial<Command> {
    if (body.tooLarge) return bodyTooLarge;
    if (action === "request") {
        if (!hasAllowedFields(body, "friendCode")) return invalidFriend;
        const code = (body.fields?.friendCode as string | undefined)?.trim();
        if (code && numericFriendCodePattern.test(code)) return { friendCode: code };
        return code && /^L-[a-f0-9]{32}$/i.test(code)
            ? { friendCode: `L-${code.slice(2).toLowerCase()}` }
            : invalidFriend;
    }
    if (action === "accept" || action === "remove") {
        if (!hasAllowedFields(body, "id")) return invalidFriend;
        const id = (body.fields?.id as string | undefined)?.toLowerCase();
        return id && bareRevision.test(id) ? { id } : invalidFriend;
    }

    if (!hasAllowedFields(body, "status", "game", "activityId")) {
        return invalidFriend;
    }
    const { status, game, activityId } = body.fields as {
        status?: string;
        game?: string | null;
        activityId?: string | null;
    };
    if (status === "online" || status === "away" || status === "offline") {
        return game == null && activityId == null ? { status } : invalidFriend;
    }
    if (status !== "playing" || !game?.isWellFormed() || !activityId) {
        return invalidFriend;
    }
    const title = game.trim().normalize("NFC");
    const id = activityId.toLowerCase();
    if (
        !title || encoder.encode(title).length > 256 ||
        /[\p{Cc}\u2028\u2029]/u.test(title) || !bareRevision.test(id)
    ) {
        return invalidFriend;
    }
    return { status, game: title, activityId: id };
}

function isAvatar(value: unknown): value is string {
    // The final byte takes two characters. Its second character has four zero padding bits.
    return typeof value === "string" && value.length === avatarBase64Length && /^[A-Za-z0-9+/]+[AQgw]==$/.test(value);
}

function normalizeProfile(value: string, bio: boolean): string | undefined {
    if (!value.isWellFormed()) return undefined;
    const text = (bio ? value.replace(/\r\n?/g, "\n") : value).normalize("NFC");
    if (controlPattern.test(bio ? text.replaceAll("\n", "") : text) || (!bio && /[\u2028\u2029]/u.test(text))) {
        return undefined;
    }
    if (encoder.encode(text).length > (bio ? 4096 : 256)) return undefined;
    const maximum = bio ? 300 : 32;
    let clusters = 0;
    for (const _ of segmenter.segment(text)) {
        if (++clusters > maximum) return undefined;
    }
    return text;
}

function patchFields(request: Request, body: ParsedBody): Partial<Command> {
    const ifMatch = request.headers.get("if-match");
    if (ifMatch === null) return { error: "precondition_required", errorStatus: 428 };
    const revision = matchRevision.exec(ifMatch)?.[1];
    if (revision === undefined) return { error: "revision_conflict", errorStatus: 412 };
    if (body.tooLarge) return { revision, ...bodyTooLarge };
    if (!hasAllowedFields(body, "username", "bio", "avatar")) return { revision, ...invalidProfile };

    const { username, bio, avatar } = body.fields as { username?: string; bio?: string; avatar?: string | null };
    const normalizedName = username === undefined ? undefined : normalizeProfile(username, false);
    const normalizedBio = bio === undefined ? undefined : normalizeProfile(bio, true);
    if (
        (username !== undefined && normalizedName === undefined) ||
        (bio !== undefined && normalizedBio === undefined) ||
        (avatar !== undefined && avatar !== null && !isAvatar(avatar))
    ) {
        return { revision, ...invalidProfile };
    }
    return { revision, username: normalizedName, bio: normalizedBio, avatar };
}

function wantsNumericFriendCodes(request: Request): boolean {
    return request.headers.get("x-loosey-friend-code") === "9-digit";
}

function rosterCodes(roster: RpcFriend[], preferNumeric: boolean): RpcFriend[] {
    return roster.map(({ numericFriendCode, ...peer }) => ({
        ...peer,
        friendCode: preferNumeric && numericFriendCode ? numericFriendCode : peer.friendCode,
    }));
}

function profileReply(result: RpcResult, preferNumeric: boolean): Response {
    if (result.status !== 200) {
        return rpcRejection(result, result.status === 401 ? "invalid_session" : "invalid_profile");
    }
    const { profile, revision } = result;
    if (
        !profile || typeof profile.username !== "string" || typeof profile.bio !== "string" ||
        typeof profile.hasAvatar !== "boolean" || typeof profile.friendCode !== "string" ||
        typeof revision !== "string" || !bareRevision.test(revision)
    ) return error(503, "unavailable");
    const { username, bio, hasAvatar, friendCode, numericFriendCode } = profile;
    const codeFields = preferNumeric && numericFriendCode
        ? { friendCode: numericFriendCode, notificationIdentity: friendCode }
        : { friendCode };
    return reply(200, { username, bio, hasAvatar, ...codeFields }, { ETag: `"${revision}"` });
}

function avatarReply(result: RpcResult): Response {
    if (result.status === 404) return error(404, "avatar_not_found");
    if (result.status !== 200) return rpcRejection(result, "invalid_session");
    if (!isAvatar(result.avatar)) return error(503, "unavailable");

    const pixels = Uint8Array.from(atob(result.avatar), (value) => value.charCodeAt(0));
    return reply(200, pixels.buffer, { "Content-Type": "application/octet-stream" });
}

function storageReply(result: RpcResult): Response {
    if (result.status !== 200) return rpcRejection(result, "invalid_session");
    const { usedBytes, limitBytes } = result;
    if (typeof usedBytes !== "number" || !Number.isSafeInteger(usedBytes) || usedBytes < 0 ||
        typeof limitBytes !== "number" || !Number.isSafeInteger(limitBytes) || limitBytes <= 0) {
        return error(503, "unavailable");
    }
    return reply(200, { usedBytes, limitBytes });
}

function defaultSecretKey(encoded: string | undefined): string | undefined {
    if (!encoded) return undefined;
    try {
        const key = JSON.parse(encoded)?.default;
        return typeof key === "string" && /^sb_secret_[a-z0-9_-]+$/i.test(key) ? key : undefined;
    } catch {
        return undefined;
    }
}

export function createSocialHandler(options: HandlerOptions): (request: Request) => Promise<Response> {
    const { projectUrl, verifierKey, fetch: send = fetch } = options;
    const proofEnabled = options.proofEnabled === true;
    const threshold = options.proofThreshold ?? defaultProofThreshold;
    const proofNow = options.proofNow ?? Date.now;
    const modernKey = defaultSecretKey(options.secretKeys);
    const serviceKey = modernKey ?? options.serviceKey;
    if (!projectUrl || !serviceKey || !verifierKey || !tokenPattern.test(verifierKey)) {
        return () => Promise.resolve(error(503, "unavailable"));
    }

    const rpcUrl = new URL("/rest/v1/rpc/loosey_social_v1", projectUrl).href;
    const friendsRpcUrl = new URL("/rest/v1/rpc/loosey_friends_v1", projectUrl).href;
    const gameActivityRpcUrl = new URL("/rest/v1/rpc/loosey_game_activity_v1", projectUrl).href;
    const rpcHeaders = new Headers({ "Content-Type": "application/json", apikey: serviceKey });
    if (!modernKey) rpcHeaders.set("Authorization", `Bearer ${serviceKey}`);
    const screenshots = createScreenshotHandler({ projectUrl, headers: rpcHeaders, fetch: send });
    const keys = (async () => {
        const root = await importHmac(fromHex(verifierKey));
        const [candidate, network, proof] = await Promise.all([
            hmac(root, "loosey-social/v1:admission-candidate-key").then(importHmac),
            hmac(root, "loosey-social/v1:admission-network-key").then(importHmac),
            hmac(root, "loosey-social/v1:proof-token-key").then(importHmac),
        ]);
        return { root, candidate, network, proof };
    })();

    const rpc = async (command: Command, signal: AbortSignal, endpoint = rpcUrl): Promise<RpcResult> => {
        const response = await send(endpoint, {
            method: "POST",
            signal,
            redirect: "error",
            headers: rpcHeaders,
            body: JSON.stringify({ command }),
        });
        if (!response.ok) {
            void response.body?.cancel().catch(() => {});
            throw new Error("Account storage request failed");
        }
        return await response.json();
    };

    async function admission(request: Request): Promise<{ source: string; network: string } | null> {
        // Supabase's managed project domain receives this header from its Cloudflare ingress.
        const address = addressParts(request.headers.get("cf-connecting-ip"));
        if (!address) return null;
        const { network } = await keys;
        const [sourceDigest, networkDigest] = await Promise.all([
            keyedDigest(network, `source:${address.source}`),
            keyedDigest(network, `network:${address.network}`),
        ]);
        return { source: sourceDigest, network: networkDigest };
    }

    async function requestChallenge(request: Request, signal: AbortSignal): Promise<Response> {
        const scope = await admission(request);
        if (!scope) return error(503, "unavailable");
        const admissionResult = await rpc({ action: "challenge", ...scope }, signal);
        if (admissionResult.status !== 204) return rpcRejection(admissionResult, "invalid_proof_request");
        const body = await readJson(request, credentialBodyLimit, signal);
        if (body.tooLarge) return error(413, "body_too_large");
        const action = body.fields?.action;
        const digits = canonicalUin(body.fields?.uin);
        if (action === "reserve" && hasAllowedFields(body, "action") ||
            action === "signin" && digits !== undefined && hasAllowedFields(body, "action", "uin")) {
            const { proof } = await keys;
            return reply(200, await issueChallenge(proof, { action, source: scope.source, digits, threshold }, proofNow()));
        }
        return error(422, "invalid_proof_request");
    }

    async function credentials(action: ProofAction | "activate", request: Request, signal: AbortSignal): Promise<Response> {
        const scope = await admission(request);
        if (!scope) return error(503, "unavailable");

        const allowsProof = proofEnabled && action !== "activate";
        const body = await readJson(request, allowsProof ? proofBodyLimit : credentialBodyLimit, signal, allowsProof);
        const hasProof = allowsProof && body.fields !== null && Object.hasOwn(body.fields, "proof");
        const { root, candidate, proof: proofKey } = await keys;
        const command: Command = { action, ...scope };
        if (body.tooLarge || (!hasProof && (body.byteLength ?? 0) > credentialBodyLimit)) {
            return rpcRejection(await rpc({ ...command, ...bodyTooLarge }, signal), "invalid_credentials");
        }

        const digits = canonicalUin(body.fields?.uin);
        if (hasProof) {
            const admissionResult = await rpc({ action: "verify_proof", ...scope }, signal);
            if (admissionResult.status !== 204) return rpcRejection(admissionResult, "invalid_proof");
            const allowed = action === "reserve" ? ["proof"] : ["uin", "proof"];
            if (!hasAllowedFields(body, ...allowed) || (action === "signin" && digits === undefined)) {
                return error(409, "invalid_proof");
            }
            const verified = await verifyProof(
                proofKey, { action, source: scope.source, digits, threshold }, body.fields?.proof, proofNow(), signal,
            );
            if (!verified) return error(409, "invalid_proof");
            Object.assign(command, verified);
        }

        if (action === "reserve") {
            if (!hasProof && !hasAllowedFields(body)) {
                const result = await rpc({ ...command, error: "invalid_registration", errorStatus: 422 }, signal);
                return rpcRejection(result, "invalid_registration");
            }

            const attempts = hasProof ? 1 : maxAllocationAttempts;
            for (let attempt = 0; attempt < attempts; attempt++) {
                const digits = newUin();
                const enrollmentToken = randomHex(32);
                const [verifier, enrollmentDigest] = await Promise.all([
                    keyedDigest(root, `loosey-social/v1:uin:${digits}`),
                    tokenDigest(enrollmentToken),
                ]);
                const result = await rpc({ ...command, verifier, enrollmentDigest }, signal);
                if (result.status === 409 && result.error === "collision") continue;
                if (result.status !== 201 || typeof result.expiresAt !== "string") {
                    return rpcRejection(result, "invalid_registration");
                }
                const uin = `${digits.slice(0, 4)}-${digits.slice(4, 8)}-${digits.slice(8, 12)}-${digits.slice(12)}`;
                return reply(201, { uin, enrollmentToken, expiresAt: result.expiresAt });
            }
            return error(503, "unavailable");
        }

        if (digits !== undefined) command.candidate = await keyedDigest(candidate, digits);
        const activate = action === "activate";
        const allowed = activate ? ["uin", "enrollmentToken"] : hasProof ? ["uin", "proof"] : ["uin"];
        const enrollmentToken = activate ? body.fields?.enrollmentToken : undefined;
        if (
            digits === undefined || !hasAllowedFields(body, ...allowed) ||
            (activate && (typeof enrollmentToken !== "string" || !tokenPattern.test(enrollmentToken)))
        ) {
            return rpcRejection(await rpc({ ...command, ...invalidUin }, signal), "invalid_credentials");
        }

        const accessToken = randomHex(32);
        if (request.headers.get("x-loosey-remember-session") === "1") command.rememberSession = true;
        [command.verifier, command.sessionDigest] = await Promise.all([
            keyedDigest(root, `loosey-social/v1:uin:${digits}`),
            tokenDigest(accessToken),
        ]);
        if (typeof enrollmentToken === "string") {
            command.enrollmentDigest = await tokenDigest(enrollmentToken);
            command.friendCode = `L-${randomHex(16)}`;
        }
        const result = await rpc(command, signal);
        if (result.status !== (activate ? 201 : 200) || typeof result.expiresAt !== "string") {
            return rpcRejection(result, "invalid_credentials");
        }
        return reply(result.status, { accessToken, expiresAt: result.expiresAt });
    }

    async function privateSession(request: Request) {
        const token = /^Bearer +([0-9a-f]{64})$/i.exec(request.headers.get("authorization") ?? "")?.[1];
        if (token === undefined) return error(401, "invalid_session");
        const scope = await admission(request);
        if (!scope) return error(503, "unavailable");
        return { ...scope, sessionDigest: await tokenDigest(token) };
    }

    async function privateAccount(
        action: Action,
        request: Request,
        signal: AbortSignal,
        path: string,
    ): Promise<Response> {
        const session = await privateSession(request);
        if (session instanceof Response) return session;
        const command: Command = { action, ...session };
        if (path === "/v1/me/avatar") command.includeAvatar = true;
        if (path === "/v1/me/storage") command.includeStorage = true;
        if (action === "patch") {
            const body = await readJson(request, profileBodyLimit, signal);
            Object.assign(command, patchFields(request, body));
        }

        const result = await rpc(command, signal);
        if (action === "revoke") {
            return result.status === 204 ? reply(204) : rpcRejection(result, "invalid_session");
        }
        if (command.includeStorage) return storageReply(result);
        return command.includeAvatar ? avatarReply(result) : profileReply(result, wantsNumericFriendCodes(request));
    }

    async function privateFriends(
        action: FriendAction,
        request: Request,
        signal: AbortSignal,
        relationshipId?: string,
    ): Promise<Response> {
        const session = await privateSession(request);
        if (session instanceof Response) return session;
        const command: Command = { action, ...session };
        if (action === "avatar") command.id = relationshipId;
        else {Object.assign(
                command,
                friendFields(action, await readJson(request, 2048, signal)),
            );}

        const result = await rpc(command, signal, friendsRpcUrl);
        if (action === "avatar") return avatarReply(result);
        if (result.status === 204 && action !== "sync") return reply(204);
        if (result.status === 200 && action === "sync") {
            const { friends, incoming, outgoing, events, requestEvents = [] } = result;
            if (Array.isArray(friends) && Array.isArray(incoming) && Array.isArray(outgoing) &&
                Array.isArray(events) && Array.isArray(requestEvents)) {
                const preferNumeric = wantsNumericFriendCodes(request);
                return reply(200, {
                    friends: rosterCodes(friends, preferNumeric),
                    incoming: rosterCodes(incoming, preferNumeric),
                    outgoing: rosterCodes(outgoing, preferNumeric),
                    events,
                    requestEvents,
                });
            }
        }
        if (result.status === 404) return error(404, "friend_unavailable");
        if (result.status === 409) return error(409, "friends_limit");
        return rpcRejection(
            result,
            result.status === 401 ? "invalid_session" : "invalid_friend_request",
        );
    }

    async function privateGameActivity(request: Request, signal: AbortSignal): Promise<Response> {
        const session = await privateSession(request);
        if (session instanceof Response) return session;
        const command: Command = {
            action: "game_activity",
            ...session,
            ...gameActivityFields(await readJson(request, 4096, signal)),
        };
        const result = await rpc(command, signal, gameActivityRpcUrl);
        if (result.status === 204) return reply(204);
        if (result.status === 200 && Array.isArray(result.players) && Array.isArray(result.activities)) {
            return reply(200, { players: result.players, activities: result.activities });
        }
        return rpcRejection(result, result.status === 401 ? "invalid_session" : "invalid_game_activity");
    }

    let inFlight = 0;
    return async (request) => {
        const url = new URL(request.url);
        const path = url.pathname.replace(/^\/(?:functions\/v1\/)?social(?=\/)/, "");
        const relationshipId = request.method === "GET" ? friendAvatarPath.exec(path)?.[1]?.toLowerCase() : undefined;
        const action = routes.get(`${request.method} ${path}`) ?? (relationshipId ? "avatar" : undefined);
        const community = path.startsWith("/v1/community/");
        if (path === url.pathname || url.hash || (!community && (!action || url.search))) return error(404, "unknown_route");
        if (action === "challenge" && !proofEnabled) return error(404, "unknown_route");
        if (inFlight >= maxInFlight) return reply(429, { code: "rate_limited" }, { "Retry-After": "1" });

        inFlight++;
        try {
            if (community) {
                return await screenshots(request, path, () => privateSession(request)) ?? error(404, "unknown_route");
            }
            const signal = AbortSignal.any([request.signal, AbortSignal.timeout(5_000)]);
            if (action === "challenge") return await requestChallenge(request, signal);
            if (action === "game_activity") return await privateGameActivity(request, signal);
            if (!action) return error(404, "unknown_route");
            if (isFriendAction(action)) return await privateFriends(action, request, signal, relationshipId);
            return await (action === "reserve" || action === "activate" || action === "signin"
                ? credentials(action, request, signal)
                : privateAccount(action, request, signal, path));
        } catch {
            // Errors can contain credentials and profile contents. Send a fixed response without logging them.
            return error(503, "unavailable");
        } finally {
            inFlight--;
        }
    };
}
