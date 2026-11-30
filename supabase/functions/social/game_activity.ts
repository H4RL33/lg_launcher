type ActivityKind = "added" | "first_played" | "played";
type ActivityEvent = [number, ActivityKind];

interface ActivityBody {
    fields: Record<string, unknown> | null;
    unique: boolean;
    tooLarge?: boolean;
}

function steamAppId(value: unknown): value is number {
    return typeof value === "number" && Number.isInteger(value) && value > 0 &&
        value <= 2_147_483_647;
}

function isEvent(value: unknown): value is ActivityEvent {
    return Array.isArray(value) && value.length === 2 && steamAppId(value[0]) &&
        (value[1] === "added" || value[1] === "first_played" ||
            value[1] === "played");
}

export function gameActivityFields(body: ActivityBody) {
    if (body.tooLarge) return { error: "body_too_large", errorStatus: 413 };
    const invalid = { error: "invalid_game_activity", errorStatus: 422 };
    const fields = body.fields;
    if (!fields || !body.unique) return invalid;

    const keys = Object.keys(fields);
    if (keys.length === 1 && steamAppId(fields.steamAppId)) {
        return { steamAppId: fields.steamAppId };
    }
    if (keys.some((key) => key !== "sharing" && key !== "events")) {
        return invalid;
    }
    const { sharing, events } = fields;
    if (sharing !== undefined && typeof sharing !== "boolean") return invalid;
    if (
        events !== undefined &&
        (!Array.isArray(events) || events.length > 32 || !events.every(isEvent))
    ) {
        return invalid;
    }
    if (sharing === false && events !== undefined) return invalid;
    if (
        sharing === undefined && (!Array.isArray(events) || events.length === 0)
    ) return invalid;
    return { sharing, events };
}
