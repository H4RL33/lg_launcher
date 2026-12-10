// Match whole words and their common inflections. Broad fragments would also catch ordinary names.
const words = [
    "asshole",
    "assholes",
    "bitch",
    "bitches",
    "bullshit",
    "bullshitting",
    "cunt",
    "cunts",
    "douchebag",
    "douchebags",
    "fuck",
    "fucked",
    "fucker",
    "fuckers",
    "fucking",
    "fucks",
    "motherfucker",
    "motherfuckers",
    "motherfucking",
    "shit",
    "shitting",
    "shits",
    "shitty",
    "slut",
    "sluts",
    "whore",
    "whores",
    "chink",
    "chinks",
    "fag",
    "fags",
    "faggot",
    "faggots",
    "kike",
    "kikes",
    "nigga",
    "niggas",
    "nigger",
    "niggers",
    "retard",
    "retarded",
    "retards",
    "spic",
    "spics",
    "tranny",
    "trannies",
];

const withinWord = "[.*_-]{0,3}";
const wordCharacters = "[\\p{L}\\p{M}\\p{N}]";
const terms = new RegExp(
    `(?<!${wordCharacters})(?:${
        words.map((word) => [...word].join(withinWord)).join("|")
    })(?!${wordCharacters})`,
    "gu",
);
const substitutions: Record<string, string> = {
    "0": "o",
    "1": "i",
    "3": "e",
    "4": "a",
    "5": "s",
    "7": "t",
    "8": "b",
    "@": "a",
    "$": "s",
};
const encoder = new TextEncoder();

export function maskLanguage(text: string): string {
    // Fold only for matching. Offsets keep normalization out of the original display text.
    const offsets: number[] = [];
    let folded = "";
    let offset = 0;
    for (const character of text) {
        const normalized = character.normalize("NFKD").toLowerCase().replace(
            /[\p{M}\p{Cf}]/gu,
            "",
        );
        for (const unit of normalized) {
            const letter = substitutions[unit] ?? unit;
            folded += letter;
            for (let index = 0; index < letter.length; index++) {
                offsets.push(offset);
            }
        }
        offset += character.length;
    }

    let written = 0;
    let result = "";
    for (const match of folded.matchAll(terms)) {
        const start = offsets[match.index];
        const end = offsets[match.index + match[0].length] ?? text.length;
        result += text.slice(written, start) +
            "*".repeat([...text.slice(start, end)].length);
        written = end;
    }
    return result + text.slice(written);
}

export function maskBoundedLanguage(value: unknown, limit: number): unknown {
    if (typeof value !== "string") return value;
    // The SQL commands trim ASCII spaces before applying their UTF-8 limits.
    const start = value.search(/[^ ]/);
    if (start < 0) return value;
    const trimmed = value.slice(start).replace(/ +$/, "");
    if (trimmed.length > limit || encoder.encode(trimmed).length > limit) {
        return value;
    }
    return value.slice(0, start) + maskLanguage(trimmed) +
        value.slice(start + trimmed.length);
}
