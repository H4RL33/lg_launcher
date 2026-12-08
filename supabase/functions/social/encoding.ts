export function toHex(bytes: Uint8Array): string {
    return Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
}

export function decodeBase64(data: string): Uint8Array<ArrayBuffer> | null {
    const normalized = data.replace(/[\t\n\f\r ]/g, "");
    if (normalized.length % 4 !== 0) return null;

    let decoded: string;
    try {
        decoded = atob(normalized);
    } catch (error) {
        if (error instanceof DOMException && error.name === "InvalidCharacterError") return null;
        throw error;
    }
    // Require canonical padding and zero trailing bits, which atob alone does not enforce.
    if (btoa(decoded) !== normalized) return null;

    const bytes = new Uint8Array(decoded.length);
    for (let offset = 0; offset < decoded.length; offset++) {
        bytes[offset] = decoded.charCodeAt(offset);
    }
    return bytes;
}

export function encodeBase64(bytes: Uint8Array): string {
    const chunkSize = 8192;
    const chunks: string[] = [];
    for (let offset = 0; offset < bytes.length; offset += chunkSize) {
        chunks.push(String.fromCharCode(...bytes.subarray(offset, offset + chunkSize)));
    }
    return btoa(chunks.join(""));
}
