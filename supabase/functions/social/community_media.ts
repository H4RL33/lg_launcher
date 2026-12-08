import { encodeBase64, toHex } from "./encoding.ts";
import { communityImage } from "./screenshots.ts";

type Fields = Record<string, unknown>;
type PostResult = Fields & { status: number; error?: string };
type PostRpc = (command: Fields, signal: AbortSignal) => Promise<PostResult>;
type Image = NonNullable<ReturnType<typeof communityImage>>;

const bucket = "loosey-community-media";
const objectId = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/;

function isRecord(value: unknown): value is Fields {
    return typeof value === "object" && value !== null && !Array.isArray(value);
}

function parseObject(value: unknown): { id: string; mediaType: string; size: number } {
    if (
        !isRecord(value) || typeof value.id !== "string" || !objectId.test(value.id) ||
        (value.mediaType !== "image/avif" && value.mediaType !== "image/jxr") ||
        typeof value.size !== "number" || !Number.isInteger(value.size) || value.size < 1 || value.size > 1_000_000
    ) {
        throw new Error("Invalid community media descriptor");
    }
    return { id: value.id, mediaType: value.mediaType, size: value.size };
}

async function descriptor(image: Image): Promise<Fields> {
    const digest = toHex(new Uint8Array(await crypto.subtle.digest("SHA-256", image.bytes)));
    return { mediaType: image.mediaType, size: image.bytes.length, digest };
}

export function createCommunityMedia(projectUrl: string, headers: Headers, send: typeof fetch, rpc: PostRpc) {
    const storageUrl = new URL("/storage/v1/object/", projectUrl).href;
    const actions = new Set([
        "list",
        "create",
        "read",
        "comment",
        "vote",
        "visibility",
        "delete",
        "media",
        "profile",
        "profile_settings",
        "played",
    ]);

    async function cleanup(signal: AbortSignal): Promise<void> {
        try {
            const cleanupSignal = AbortSignal.any([signal, AbortSignal.timeout(2_000)]);
            const result = await rpc({ action: "storage_cleanup" }, cleanupSignal);
            if (result.status !== 200 || !Array.isArray(result.objects) || !result.objects.length) return;
            const ids = result.objects;
            if (!ids.every((id) => typeof id === "string" && objectId.test(id))) return;
            const removed = await send(storageUrl + bucket, {
                method: "DELETE",
                headers,
                signal: cleanupSignal,
                redirect: "error",
                body: JSON.stringify({ prefixes: ids }),
            });
            void removed.body?.cancel().catch(() => {});
            if (removed.ok) await rpc({ action: "storage_purged", ids }, cleanupSignal);
        } catch {
            // Keep the objects charged until the next request can reconcile the deletion.
        }
    }

    async function upload(raw: unknown, image: Image, signal: AbortSignal): Promise<void> {
        const { id, size, mediaType } = parseObject(raw);
        if (mediaType !== image.mediaType || size !== image.bytes.length) {
            throw new Error("Unexpected media reservation");
        }
        if ((raw as Fields).stored === true) return;
        const body = new FormData();
        body.append("cacheControl", "0");
        body.append("", new Blob([image.bytes], { type: mediaType }), id);
        const uploadHeaders = new Headers(headers);
        uploadHeaders.delete("Content-Type");
        uploadHeaders.set("x-upsert", "false");
        const stored = await send(storageUrl + bucket + "/" + id, {
            method: "POST",
            headers: uploadHeaders,
            body,
            signal,
            redirect: "error",
        });
        void stored.body?.cancel().catch(() => {});
        // Storage may report a duplicate while a concurrent retry writes the same reservation.
        // The commit verifies that all reserved objects exist with the expected metadata.
    }

    async function download(raw: unknown, signal: AbortSignal): Promise<Fields> {
        const { id, size, mediaType } = parseObject(raw);
        const stored = await send(storageUrl + "authenticated/" + bucket + "/" + id, {
            method: "GET",
            headers,
            signal,
            redirect: "error",
        });
        if (
            !stored.ok || !stored.body ||
            (stored.headers.has("content-length") && stored.headers.get("content-length") !== String(size))
        ) {
            void stored.body?.cancel().catch(() => {});
            throw new Error("Community media download failed");
        }
        const bytes = new Uint8Array(size);
        const reader = stored.body.getReader();
        let length = 0;
        try {
            for (;;) {
                const { done, value } = await reader.read();
                if (done) break;
                if (value.length > size - length) {
                    void reader.cancel().catch(() => {});
                    throw new Error("Unexpected community object size");
                }
                bytes.set(value, length);
                length += value.length;
            }
        } finally {
            reader.releaseLock();
        }
        if (length !== size) throw new Error("Unexpected community object size");
        return { mediaType, data: encodeBase64(bytes) };
    }

    async function stage(command: Fields, images: Image[], endpoint: PostRpc, signal: AbortSignal): Promise<PostResult | null> {
        const preparation = { ...command, storagePrepare: true };
        let prepared = await endpoint(preparation, signal);
        if (prepared.status === 409) {
            await cleanup(signal);
            prepared = await endpoint(preparation, signal);
        }
        if (prepared.status !== 200 || !Array.isArray(prepared.staged)) return prepared;
        if (prepared.staged.length !== images.length) throw new Error("Incomplete community media reservation");
        const staged = prepared.staged;
        await Promise.all(images.map((image, index) => upload(staged[index], image, signal)));
        return null;
    }

    async function posts(command: Fields, signal: AbortSignal): Promise<PostResult> {
        const { action } = command;
        if (typeof action !== "string" || !actions.has(action)) {
            return { status: 422, error: "invalid_community_action" };
        }
        // Storage preparation flags and batch IDs are server controlled.
        command = { ...command, storagePrepare: false, storageBatch: null };
        const images: Image[] = [];
        if (action === "create" && Object.hasOwn(command, "images")) {
            if (!Array.isArray(command.images) || command.images.length > 3) {
                return { status: 422, error: "invalid_community_image" };
            }
            for (const item of command.images) {
                const image = communityImage(item, true);
                if (!image) return { status: 422, error: "invalid_community_image" };
                images.push(image);
            }
            command.images = await Promise.all(images.map(descriptor));
        } else if (action === "profile_settings" && Object.hasOwn(command, "banner") && command.banner !== null) {
            const image = communityImage(command.banner, false);
            if (!image) return { status: 422, error: "invalid_community_image" };
            images.push(image);
            command.banner = await descriptor(image);
            command.storageBatch = crypto.randomUUID();
        }

        if (images.length) {
            const failed = await stage(command, images, rpc, signal);
            if (failed) return failed;
        }

        const result = await rpc(command, signal);
        if (
            (result.status === 204 && (action === "delete" || action === "profile_settings")) ||
            (result.status === 201 && images.length > 0)
        ) {
            await cleanup(signal);
        }
        if (result.status === 200 && action === "media") {
            return { status: result.status, ...await download(result.object, signal) };
        }
        if (result.status === 200 && action === "profile" && isRecord(result.profile) && result.profile.banner) {
            const { banner, ...profile } = result.profile;
            if (command.includeBanner === false) return { ...result, profile };
            return { ...result, profile: { ...profile, banner: await download(banner, signal) } };
        }
        return result;
    }

    async function catalogue(command: Fields, endpoint: PostRpc, signal: AbortSignal): Promise<PostResult> {
        command = { ...command, storagePrepare: false };
        if (command.action === "artwork") {
            const result = await endpoint(command, signal);
            return result.status === 200 ? { status: 200, ...await download(result.object, signal) } : result;
        }

        const images: Image[] = [];
        for (const kind of ["banner", "logo"]) {
            if (command[kind] === undefined || command[kind] === null) continue;
            const image = communityImage(command[kind], false);
            if (!image) return { status: 422, error: "invalid_community_image" };
            images.push(image);
            command[kind] = await descriptor(image);
        }
        if (images.length) {
            if (typeof command.requestId !== "string" || !objectId.test(command.requestId)) {
                return { status: 422, error: "invalid_community_image" };
            }
            const failed = await stage(command, images, endpoint, signal);
            if (failed) return failed;
        }
        const result = await endpoint(command, signal);
        if (result.status === 201 && images.length) await cleanup(signal);
        return result;
    }

    return { posts, catalogue };
}
