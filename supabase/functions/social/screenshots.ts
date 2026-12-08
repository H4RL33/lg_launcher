interface ScreenshotOptions {
    projectUrl: string;
    headers: HeadersInit;
    fetch?: typeof fetch;
}

interface ScreenshotSession {
    sessionDigest: string;
    source: string;
    network: string;
}

type Authenticate = () => Promise<ScreenshotSession | Response>;
type MediaType = "image/avif" | "image/jxr";

interface StoredScreenshot {
    id: string;
    mediaType: MediaType;
}

interface ScreenshotResult extends Partial<StoredScreenshot> {
    status: number;
    error?: string;
    retryAfter?: number;
    screenshot?: object;
    screenshots?: unknown[];
    notifications?: unknown[];
    nextBefore?: string | null;
    objects?: StoredScreenshot[];
    resume?: boolean;
}

const uuid = "[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}";
const idPattern = new RegExp(`^${uuid}$`);
const gamePath = new RegExp(`^/v1/community/games/([1-9][0-9]{0,9})/screenshots(?:/(${uuid})(/image)?)?$`);
const cursorPattern = new RegExp(`^(\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}\\.\\d{6}Z)\\|(${uuid})$`);
const notificationPath = "/v1/community/screenshot-notifications";
const bucket = "loosey-screenshots";
const maxBytes = 6_000_000;
const maxActiveUploads = 4;
const decoder = new TextDecoder("utf-8", { fatal: true });
const encoder = new TextEncoder();

function responseHeaders(extra?: HeadersInit): Headers {
    const headers = new Headers(extra);
    headers.set("Cache-Control", "no-store, no-transform");
    headers.set("X-Content-Type-Options", "nosniff");
    return headers;
}

function json(status: number, value?: object, extra?: HeadersInit): Response {
    const headers = responseHeaders(extra);
    return value === undefined ? new Response(null, { status, headers }) : Response.json(value, { status, headers });
}

function reject(status: number, code: string, extra?: HeadersInit): Response {
    return json(status, { code }, extra);
}

function unavailable(): Response {
    return reject(503, "unavailable");
}

function rpcRejection(result: ScreenshotResult): Response {
    switch (result.status) {
        case 401:
            return reject(401, "invalid_session");
        case 404:
            return reject(404, "screenshot_not_found");
        case 409:
            if (result.error === "storage_quota_exceeded" || result.error === "screenshot_quota_exceeded") {
                return reject(409, "storage_quota_exceeded");
            }
            if (result.error === "screenshot_upload_conflict") return reject(409, result.error);
            return unavailable();
        case 422:
            return reject(422, "invalid_screenshot_request");
        case 429:
            if (
                typeof result.retryAfter !== "number" || !Number.isSafeInteger(result.retryAfter) ||
                result.retryAfter <= 0
            ) {
                return unavailable();
            }
            return reject(429, "rate_limited", { "Retry-After": String(result.retryAfter) });
        default:
            return unavailable();
    }
}

function routeFor(method: string, path: string): string | undefined {
    if (path === notificationPath) return method === "GET" ? "notifications" : undefined;
    const match = gamePath.exec(path);
    if (!match || Number(match[1]) > 4_294_967_295) return undefined;
    if (!match[2]) {
        if (method === "GET") return "list";
        if (method === "POST") return "upload";
    } else if (match[3]) {
        if (method === "GET") return "image";
    } else {
        if (method === "PATCH") return "patch";
        if (method === "DELETE") return "delete";
    }
    return undefined;
}

async function readBytes(
    request: Request,
    limit: number,
    signal: AbortSignal,
): Promise<Uint8Array<ArrayBuffer> | null> {
    if (Number(request.headers.get("content-length")) > limit) return null;
    if (!request.body) return new Uint8Array(0);
    const chunks: Uint8Array[] = [];
    let size = 0;
    const reader = request.body.getReader();
    const cancel = () => void reader.cancel().catch(() => {});
    signal.addEventListener("abort", cancel, { once: true });
    try {
        while (true) {
            signal.throwIfAborted();
            const { value, done } = await reader.read();
            if (done) break;
            size += value.byteLength;
            if (size > limit) {
                cancel();
                return null;
            }
            chunks.push(value);
        }
        signal.throwIfAborted();
    } finally {
        signal.removeEventListener("abort", cancel);
        reader.releaseLock();
    }
    const bytes = new Uint8Array(size);
    let offset = 0;
    for (const chunk of chunks) {
        bytes.set(chunk, offset);
        offset += chunk.byteLength;
    }
    return bytes;
}

function fourCc(view: DataView, offset: number, label: string): boolean {
    return [...label].every((character, index) => view.getUint8(offset + index) === character.charCodeAt(0));
}

function isAvif(bytes: Uint8Array<ArrayBuffer>): boolean {
    if (bytes.length < 20) return false;
    const view = new DataView(bytes.buffer);
    const fileTypeSize = view.getUint32(0);
    if (fileTypeSize < 16 || fileTypeSize > bytes.length || fileTypeSize % 4 !== 0 || !fourCc(view, 4, "ftyp")) {
        return false;
    }
    let still = fourCc(view, 8, "avif");
    for (let brand = 16; brand < fileTypeSize; brand += 4) still ||= fourCc(view, brand, "avif");
    if (!still) return false;
    let meta = false;
    let data = false;
    for (let offset = fileTypeSize; offset < bytes.length;) {
        if (bytes.length - offset < 8) return false;
        const length = view.getUint32(offset) || bytes.length - offset;
        if (length < 8 || length > bytes.length - offset || fourCc(view, offset + 4, "moov")) return false;
        meta ||= length >= 12 && fourCc(view, offset + 4, "meta");
        data ||= length > 8 && fourCc(view, offset + 4, "mdat");
        offset += length;
    }
    return meta && data;
}

function isJxr(bytes: Uint8Array<ArrayBuffer>): boolean {
    if (bytes.length < 14 || bytes[0] !== 0x49 || bytes[1] !== 0x49 || bytes[2] !== 0xbc || bytes[3] !== 0x01) {
        return false;
    }
    const view = new DataView(bytes.buffer);
    const directory = view.getUint32(4, true);
    if (directory < 8 || directory > bytes.length - 6) return false;
    const tags = view.getUint16(directory, true);
    return tags > 0 && directory + 6 + 12 * tags <= bytes.length;
}

function mediaTypeOf(value: unknown): MediaType | undefined {
    if (value === "image/avif" || value === "image/jxr") return value;
    return undefined;
}

function storagePath(post: Partial<StoredScreenshot>): string {
    if (!post.id || !idPattern.test(post.id) || !mediaTypeOf(post.mediaType)) {
        throw new Error("Invalid screenshot object");
    }
    return post.id + (post.mediaType === "image/avif" ? ".avif" : ".jxr");
}

async function sha256(bytes: Uint8Array<ArrayBuffer>): Promise<string> {
    const digest = new Uint8Array(await crypto.subtle.digest("SHA-256", bytes));
    return Array.from(digest, (value) => value.toString(16).padStart(2, "0")).join("");
}

export function createScreenshotHandler(options: ScreenshotOptions) {
    const { projectUrl, fetch: send = fetch } = options;
    const rpcUrl = new URL("/rest/v1/rpc/loosey_screenshots_v1", projectUrl).href;
    const storageUrl = new URL("/storage/v1/object/", projectUrl).href;
    const jsonHeaders = new Headers(options.headers);
    jsonHeaders.set("Content-Type", "application/json");

    async function rpc(command: object, signal: AbortSignal): Promise<ScreenshotResult> {
        const result = await send(rpcUrl, {
            method: "POST",
            headers: jsonHeaders,
            body: JSON.stringify({ command }),
            signal,
            redirect: "error",
        });
        if (!result.ok) {
            void result.body?.cancel().catch(() => {});
            throw new Error("Screenshot datastore request failed");
        }
        return await result.json();
    }

    async function purge(posts: Partial<StoredScreenshot>[], signal: AbortSignal): Promise<void> {
        if (!posts.length) return;
        const removed = await send(storageUrl + bucket, {
            method: "DELETE",
            headers: jsonHeaders,
            signal,
            redirect: "error",
            body: JSON.stringify({ prefixes: posts.map(storagePath) }),
        });
        void removed.body?.cancel().catch(() => {});
        if (!removed.ok) throw new Error("Screenshot object removal failed");
        const completed = await rpc({ action: "purged", ids: posts.map((post) => post.id) }, signal);
        if (completed.status !== 204) throw new Error("Screenshot quota release failed");
    }

    async function upload(
        request: Request,
        url: URL,
        command: Record<string, unknown>,
        signal: AbortSignal,
    ): Promise<Response> {
        const visibility = url.searchParams.get("visibility") ?? "friends";
        const notify = url.searchParams.get("notifyFriends") ?? "false";
        const uploadKey = request.headers.get("idempotency-key")?.toLowerCase();
        if (
            (visibility !== "friends" && visibility !== "public") || (notify !== "true" && notify !== "false") ||
            (uploadKey !== undefined && !idPattern.test(uploadKey))
        ) {
            return reject(422, "invalid_screenshot_request");
        }
        const mediaType = mediaTypeOf(request.headers.get("content-type"));
        const contentEncoding = request.headers.get("content-encoding");
        if (!mediaType || (contentEncoding && contentEncoding !== "identity")) {
            return reject(415, "unsupported_screenshot_format");
        }
        const admission = await rpc({ ...command, action: "upload" }, signal);
        if (admission.status !== 204) return rpcRejection(admission);
        const bytes = await readBytes(request, maxBytes, signal);
        if (!bytes) return reject(413, "body_too_large");
        if (!(mediaType === "image/avif" ? isAvif(bytes) : isJxr(bytes))) {
            return reject(415, "unsupported_screenshot_format");
        }

        // Staging leases leave time for an interrupted object write to settle before cleanup.
        try {
            const cleanupSignal = AbortSignal.any([signal, AbortSignal.timeout(2_000)]);
            const cleanup = await rpc({ action: "cleanup" }, cleanupSignal);
            if (cleanup.status === 200 && cleanup.objects) await purge(cleanup.objects, cleanupSignal);
        } catch {
            // A later upload or deletion can retry cleanup. The outstanding entries remain charged.
        }
        const uploadFingerprint = uploadKey === undefined ? undefined : await sha256(encoder.encode(JSON.stringify(
            [command.steamAppId, visibility, notify, mediaType, await sha256(bytes)],
        )));
        const reserved = await rpc({
            ...command,
            action: "reserve",
            sizeBytes: bytes.length,
            mediaType,
            visibility,
            notifyFriends: notify === "true",
            uploadKey,
            uploadFingerprint,
        }, signal);
        if (reserved.status === 200 && reserved.screenshot) return json(201, reserved.screenshot);
        if (reserved.status !== 201) return rpcRejection(reserved);
        if (!reserved.resume) {
            const key = storagePath(reserved);
            const form = new FormData();
            form.append("cacheControl", "0");
            form.append("", new Blob([bytes], { type: mediaType }), key);
            const headers = new Headers(options.headers);
            headers.delete("Content-Type");
            headers.set("x-upsert", "false");
            const stored = await send(storageUrl + bucket + "/" + key, {
                method: "POST",
                body: form,
                headers,
                signal,
                redirect: "error",
            });
            void stored.body?.cancel().catch(() => {});
            if (!stored.ok) return unavailable();
        }
        // Retries can publish bytes already written by the original upload. Each object receives at most one write.
        const published = await rpc({ ...command, action: "publish", id: reserved.id }, signal);
        if (published.status === 404) {
            return reserved.resume ? reject(409, "screenshot_upload_pending", { "Retry-After": "2" }) : unavailable();
        }
        return published.status === 201 && published.screenshot
            ? json(201, published.screenshot)
            : rpcRejection(published);
    }

    async function handle(
        request: Request,
        action: string,
        path: string,
        authenticate: Authenticate,
    ): Promise<Response> {
        const url = new URL(request.url);
        const allowed = action === "upload" ? ["visibility", "notifyFriends"] : action === "list" ? ["before"] : [];
        if (
            url.hash || Array.from(url.searchParams).some(([key]) =>
                !allowed.includes(key) ||
                url.searchParams.getAll(key).length !== 1
            )
        ) {
            return reject(422, "invalid_screenshot_request");
        }
        const session = await authenticate();
        if (session instanceof Response) return session;
        const signal = AbortSignal.any([request.signal, AbortSignal.timeout(20_000)]);
        const game = gamePath.exec(path);
        const command = { ...session, action, steamAppId: game && Number(game[1]), id: game?.[2] };
        if (action === "upload") return await upload(request, url, command, signal);

        const fields: { cursorTime?: string; cursorId?: string; visibility?: unknown } = {};
        if (url.searchParams.has("before")) {
            const before = cursorPattern.exec(url.searchParams.get("before")!);
            if (!before || !Number.isFinite(Date.parse(before[1])) || Number(before[1].slice(0, 4)) === 0) {
                return reject(422, "invalid_screenshot_request");
            }
            const utcDate = new Date(before[1]).toISOString();
            if (utcDate.slice(0, 19) !== before[1].slice(0, 19)) return reject(422, "invalid_screenshot_request");
            [, fields.cursorTime, fields.cursorId] = before;
        }
        if (action === "patch") {
            const contentType = request.headers.get("content-type") ?? "";
            if (!/^application\/json(?:\s*;\s*charset\s*=\s*utf-8)?$/i.test(contentType)) {
                return reject(415, "unsupported_screenshot_format");
            }
            const body = await readBytes(request, 512, signal);
            if (!body) return reject(413, "body_too_large");
            try {
                const patch = JSON.parse(decoder.decode(body));
                if (
                    Object.keys(patch).length === 1 && (patch.visibility === "friends" || patch.visibility === "public")
                ) {
                    fields.visibility = patch.visibility;
                }
            } catch {
                // The same invalid-input response covers JSON and visibility validation.
            }
            if (!fields.visibility) return reject(422, "invalid_screenshot_request");
        }

        const result = await rpc({ ...command, ...fields }, signal);
        if (result.status !== 200) return rpcRejection(result);
        if (action === "list" && Array.isArray(result.screenshots)) {
            return json(200, { screenshots: result.screenshots, nextBefore: result.nextBefore });
        }
        if (action === "notifications" && Array.isArray(result.notifications)) {
            return json(200, { notifications: result.notifications });
        }
        if (action === "patch" && result.screenshot) return json(200, result.screenshot);
        if (action === "delete") {
            await purge([result], signal);
            return json(204);
        }
        if (action === "image") {
            const object = await send(storageUrl + "authenticated/" + bucket + "/" + storagePath(result), {
                method: "GET",
                headers: options.headers,
                signal,
                redirect: "error",
            });
            if (!object.ok || !object.body) {
                void object.body?.cancel().catch(() => {});
                return unavailable();
            }
            return new Response(object.body, { headers: responseHeaders({ "Content-Type": result.mediaType! }) });
        }
        return unavailable();
    }

    let uploads = 0;
    async function dispatch(
        request: Request,
        action: string,
        path: string,
        authenticate: Authenticate,
    ): Promise<Response> {
        if (action === "upload") {
            if (uploads >= maxActiveUploads) return reject(429, "rate_limited", { "Retry-After": "1" });
            uploads++;
        }
        try {
            return await handle(request, action, path, authenticate);
        } catch {
            return unavailable();
        } finally {
            if (action === "upload") uploads--;
        }
    }

    return (request: Request, path: string, authenticate: Authenticate): Promise<Response> | undefined => {
        const action = routeFor(request.method, path);
        return action === undefined ? undefined : dispatch(request, action, path, authenticate);
    };
}

export function communityImage(value: unknown, allowJxr: boolean): { mediaType: MediaType; bytes: Uint8Array<ArrayBuffer> } | null {
    if (typeof value !== "object" || value === null || Array.isArray(value)) return null;
    const { mediaType, data } = value as Record<string, unknown>;
    if (
        (mediaType !== "image/avif" && !(allowJxr && mediaType === "image/jxr")) ||
        typeof data !== "string" || data.length > 1_333_336
    ) {
        return null;
    }
    try {
        const bytes = Uint8Array.fromBase64(data, { lastChunkHandling: "strict" });
        if (bytes.length > 1_000_000 || !(mediaType === "image/avif" ? isAvif(bytes) : isJxr(bytes))) return null;
        return { mediaType, bytes };
    } catch (error) {
        if (error instanceof SyntaxError) return null;
        throw error;
    }
}
