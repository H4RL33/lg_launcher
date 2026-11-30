export type ProofAction = "reserve" | "signin";

const encoder = new TextEncoder();
const stageCount = 32;
const lifetimeSeconds = 120;
const challengePattern = /^([A-Za-z0-9_-]{32})\.([A-Za-z0-9_-]{43})$/;
const stampPattern = /^[0-9a-f]{16}$/;
export const defaultProofThreshold = 14_066_934_892_226n;

interface ProofContext {
    action: ProofAction;
    source: string;
    digits?: string;
    threshold: bigint;
}

function encode(bytes: Uint8Array): string {
    return btoa(String.fromCharCode(...bytes)).replaceAll("+", "-").replaceAll("/", "_").replace(/=+$/, "");
}

function decode(value: string): Uint8Array<ArrayBuffer> {
    return Uint8Array.from(atob(value.replaceAll("-", "+").replaceAll("_", "/")), (character) => character.charCodeAt(0));
}

function signatureInput(payload: string, context: ProofContext) {
    return encoder.encode(JSON.stringify([
        "loosey-social/v1:proof-token",
        payload,
        context.action,
        context.source,
        context.digits ?? "",
        context.threshold.toString(),
    ]));
}

function seedHex(bytes: Uint8Array): string {
    return Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
}

export async function issueChallenge(key: CryptoKey, context: ProofContext, now: number) {
    const data = new Uint8Array(24);
    crypto.getRandomValues(data.subarray(0, 16));
    const expiresAt = BigInt(now + lifetimeSeconds * 1000);
    new DataView(data.buffer).setBigUint64(16, expiresAt, true);
    const payload = encode(data);
    const signature = await crypto.subtle.sign("HMAC", key, signatureInput(payload, context));
    return {
        version: 1,
        challenge: payload + "." + encode(new Uint8Array(signature)),
        seed: seedHex(data.subarray(0, 16)),
        threshold: context.threshold.toString(),
        stages: stageCount,
        expiresIn: lifetimeSeconds,
    };
}

export async function verifyProof(
    key: CryptoKey,
    context: ProofContext,
    value: unknown,
    now: number,
    signal: AbortSignal,
) {
    if (!value || typeof value !== "object" || Array.isArray(value)) return null;
    const { challenge, stamps } = value as Record<string, unknown>;
    if (Object.keys(value).length !== 2 || typeof challenge !== "string" || !Array.isArray(stamps) ||
        stamps.length !== stageCount || stamps.some((stamp) => typeof stamp !== "string" || !stampPattern.test(stamp))) {
        return null;
    }
    const match = challengePattern.exec(challenge);
    if (!match) return null;
    const [, payload, signature] = match;
    if (!await crypto.subtle.verify("HMAC", key, decode(signature), signatureInput(payload, context))) return null;

    const data = decode(payload);
    const expiration = new DataView(data.buffer).getBigUint64(16, true);
    if (expiration <= BigInt(now) || expiration > BigInt(now + (lifetimeSeconds + 5) * 1000)) return null;

    const seed = data.subarray(0, 16);
    const input = new Uint8Array(60);
    const fields = new DataView(input.buffer);
    input.set(seed);
    for (let stage = 0; stage < stageCount; stage++) {
        signal.throwIfAborted();
        fields.setUint32(16, stage, true);
        fields.setBigUint64(52, BigInt("0x" + stamps[stage]), true);
        const digest = await crypto.subtle.digest("SHA-256", input);
        if (new DataView(digest).getBigUint64(0, true) >= context.threshold) return null;
        input.set(new Uint8Array(digest), 20);
    }
    return { proofNonce: seedHex(seed), proofExpiresAt: new Date(Number(expiration)).toISOString() };
}
