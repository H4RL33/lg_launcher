import { PGlite } from "npm:@electric-sql/pglite@0.6.1";

type Result = { status: number; error?: string; retryAfter?: number };

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

const source = "11".repeat(32);
const network = "22".repeat(32);
const verifier = "33".repeat(32);
const enrollmentDigest = "44".repeat(32);
const candidate = "55".repeat(32);
const sessionDigest = "66".repeat(32);
const friendCode = "L-" + "77".repeat(16);
const legacy = { source, network };
const reserve = { ...legacy, action: "reserve", verifier, enrollmentDigest };
const activate = { ...legacy, action: "activate", verifier, enrollmentDigest, candidate, sessionDigest, friendCode };
const signin = { ...legacy, action: "signin", verifier, candidate, sessionDigest };

function proof(nonce = crypto.randomUUID().replaceAll("-", "")) {
    return { proofNonce: nonce, proofExpiresAt: new Date(Date.now() + 120_000).toISOString() };
}

Deno.test("proof admission is independent, private, and atomic", async (t) => {
    const database = new PGlite();
    try {
        await database.exec("create role anon; create role authenticated; create role service_role bypassrls");
        for (
            const filename of [
                "20261129235018_loosey_social_accounts.sql",
                "20261130071221_loosey_social_profile_avatars.sql",
                "20261130073501_loosey_social_friends.sql",
                "20261130075723_loosey_social_request_alerts.sql",
            ]
        ) {
            await database.exec(await Deno.readTextFile(new URL("../migrations/" + filename, import.meta.url)));
        }
        await database.exec("set role service_role");

        const invoke = async (command: object): Promise<Result> => {
            const reply = await database.query<{ result: Result }>(
                "select public.loosey_social_v1($1::jsonb) as result",
                [JSON.stringify(command)],
            );
            return reply.rows[0].result;
        };
        const call = async (command: object, status: number, error?: string) => {
            const result = await invoke(command);
            check(
                result.status === status && result.error === error,
                `${JSON.stringify(command)} returned ${JSON.stringify(result)}, expected ${status} ${error ?? ""}`,
            );
            if (status === 429) check((result.retryAfter ?? 0) > 0, "Rate limiting says when to retry");
        };

        const setBucket = async (scope: string, key: string, used: number) => {
            await database.query(
                `
                insert into social_private.admission (scope, scope_key, expires_at, used)
                values ($1, $2, statement_timestamp() + interval '15 minutes', $3)
                on conflict (scope, scope_key) do update set used = excluded.used
            `,
                [scope, key, used],
            );
        };

        const used = async (scope: string, key = "") => {
            const bucket = await database.query<{ used: number }>(
                "select used from social_private.admission where scope = $1 and scope_key = $2",
                [scope, key],
            );
            return bucket.rows[0]?.used ?? 0;
        };

        const originalVerifier = "a4".repeat(32);
        await call({ ...reserve, verifier: originalVerifier }, 201);
        await database.exec("delete from social_private.admission");
        await database.exec("reset role");
        await database.exec(
            await Deno.readTextFile(
                new URL(
                    "../migrations/20261130091436_loosey_social_proof_admission.sql",
                    import.meta.url,
                ),
            ),
        );
        await database.exec("set role service_role");

        await t.step("challenge and verification get independent 80/360/1000 budgets", async () => {
            await call({ ...legacy, action: "challenge" }, 204);
            await call({ ...legacy, action: "verify_proof" }, 204);
            for (const action of ["challenge", "verify_proof"]) {
                const scope = `proof:${action}`;
                const command = { ...legacy, action };
                await setBucket(scope + ":source", source, 79);
                await call(command, 204);
                const spent = await used(scope + ":global");
                await call(command, 429, "rate_limited");
                check(await used(scope + ":global") === spent, "A capped source leaves the global budget alone");
                await setBucket(scope + ":network", network, 359);
                const anotherSource = { ...command, source: "ab".repeat(32) };
                await call(anotherSource, 204);
                await call({ ...command, source: "cd".repeat(32) }, 429, "rate_limited");
                await setBucket(scope + ":global", "", 999);
                const anotherNetwork = { ...command, source: "ef".repeat(32), network: "ed".repeat(32) };
                await call(anotherNetwork, 204);
                await call({ ...anotherNetwork, source: "dc".repeat(32) }, 429, "rate_limited");
            }
            check(await used("global") === 0, "Checking proof does not consume credential admission");
        });

        await t.step("malformed, expired, and replayed proofs have the same rejection", async () => {
            const fresh = proof();
            for (
                const metadata of [
                    { proofNonce: fresh.proofNonce },
                    { proofExpiresAt: fresh.proofExpiresAt },
                    { ...fresh, proofNonce: null },
                    { ...fresh, proofNonce: "A".repeat(32) },
                    { ...fresh, proofExpiresAt: "2026-99-99T12:00:00.000Z" },
                    { ...fresh, proofExpiresAt: "infinity" },
                    { ...fresh, proofExpiresAt: new Date(Date.now() + 300_000).toISOString() },
                    { ...fresh, proofExpiresAt: new Date(Date.now() - 1_000).toISOString() },
                ]
            ) await call({ ...signin, ...metadata }, 409, "invalid_proof");

            await call({ ...signin, ...fresh }, 401, "invalid_credentials");
            await call({ ...reserve, ...fresh }, 409, "invalid_proof");
            check(await used("global") === 1, "Only a first valid use spends credential admission");
            await database.exec("delete from social_private.admission");
        });

        await t.step("successful proof uses separate source and network limits", async () => {
            await setBucket("source", source, 10);
            await setBucket("network", network, 60);
            await call({ ...reserve, proofBacked: true }, 429, "rate_limited");
            await setBucket("proof:source", source, 39);
            await call({ ...reserve, ...proof() }, 201);
            const throttled = proof();
            await call({ ...signin, ...throttled }, 429, "rate_limited");
            await call({ ...signin, ...throttled }, 409, "invalid_proof");
            await setBucket("proof:source", source, 1);
            await setBucket("proof:network", network, 179);
            const collision = proof();
            await call({ ...reserve, ...collision }, 409, "collision");
            await call({ ...reserve, ...collision }, 409, "invalid_proof");
            await call({ ...signin, source: "aa".repeat(32), ...proof() }, 429, "rate_limited");
            check(
                await used("proof:network", network) === 180 && await used("network", network) === 60,
                "Proven requests cannot spend the legacy network allowance",
            );
            await database.exec("delete from social_private.admission");
        });

        await t.step("activation reuses a live proven offer without requiring a second proof", async () => {
            await setBucket("activate:source", source, 5);
            // A wrong enrollment digest does not get to use the proven source lane.
            await call({ ...activate, enrollmentDigest: "99".repeat(32), proofBacked: true }, 429, "rate_limited");
            await setBucket("proof:activate:source", source, 19);
            await call(activate, 201);
            check(await used("proof:activate:source", source) === 20, "Activation used the proven allowance");
            await call(activate, 429, "rate_limited");
            check(await used("activate:source", source) === 5, "Activation did not change the legacy source allowance");
            await database.exec("delete from social_private.admission");
        });

        await t.step("legacy and proven requests share global and candidate caps", async () => {
            await setBucket("global", "", 499);
            const nextSignin = { ...signin, sessionDigest: "9a".repeat(32) };
            await call({ ...nextSignin, ...proof() }, 200);
            await call({ ...nextSignin, sessionDigest: "9b".repeat(32) }, 429, "rate_limited");
            await database.exec("delete from social_private.admission");
            await setBucket("candidate", candidate, 4);
            await call({ ...nextSignin, sessionDigest: "9c".repeat(32) }, 200);
            await call({ ...nextSignin, sessionDigest: "9d".repeat(32), ...proof() }, 429, "rate_limited");
            await setBucket("reserve:global", "", 100);
            await call({ ...reserve, verifier: "a1".repeat(32), ...proof() }, 429, "rate_limited");
            await database.exec("delete from social_private.admission");
            await setBucket("reserve:source", source, 5);
            await setBucket("proof:reserve:source", source, 19);
            await call({ ...reserve, verifier: "a2".repeat(32), ...proof() }, 201);
            await call({ ...reserve, verifier: "a3".repeat(32), ...proof() }, 429, "rate_limited");
            await setBucket("activate:global", "", 100);
            await call({ ...activate, verifier: "a2".repeat(32) }, 429, "rate_limited");
            await database.exec("delete from social_private.admission");
            await setBucket("activate:source", source, 5);
            await call({ ...activate, verifier: originalVerifier }, 429, "rate_limited");
            const oldOffer = { ...activate, verifier: originalVerifier, friendCode: "L-" + "ab".repeat(16) };
            await setBucket("activate:source", source, 4);
            await call({ ...oldOffer, sessionDigest: "ac".repeat(32) }, 201);
            await database.exec("delete from social_private.admission");
        });

        await t.step(
            "an overlapping submission creates one session and a handled collision consumes its proof",
            async () => {
                const metadata = proof();
                const results = await Promise.all([
                    invoke({ ...signin, ...metadata, sessionDigest: "ad".repeat(32) }),
                    invoke({ ...signin, ...metadata, sessionDigest: "ae".repeat(32) }),
                ]);
                check(
                    results.filter((result) => result.status === 200).length === 1 &&
                        results.filter((result) => result.status === 409 && result.error === "invalid_proof").length ===
                            1,
                    "The same proof authorizes only one sign-in",
                );
                const collisionProof = proof();
                await call({ ...signin, ...collisionProof }, 503, "unavailable");
                await call({ ...signin, ...collisionProof, sessionDigest: "af".repeat(32) }, 409, "invalid_proof");
            },
        );

        await t.step("expired nonces are private and pruned", async () => {
            const privacy = await database.query<{ private_only: boolean }>(`
                select not has_function_privilege('anon', 'public.loosey_social_v1(jsonb)', 'execute')
                   and not has_function_privilege('authenticated', 'public.loosey_social_v1(jsonb)', 'execute')
                   and has_function_privilege('service_role', 'public.loosey_social_v1(jsonb)', 'execute')
                   and not has_table_privilege('authenticated', 'social_private.proof_nonces', 'select')
                   and not has_function_privilege('authenticated', 'social_private.consume_proof(jsonb, timestamptz)', 'execute')
                   as private_only
            `);
            check(privacy.rows[0].private_only, "Only the service role can make trusted proof calls");
            const expired = new Date(Date.now() - 1_000).toISOString();
            await database.exec("reset role");
            await database.exec(
                "update social_private.proof_nonces set expires_at = statement_timestamp() - interval '1 second'",
            );
            await database.exec("set role service_role");
            await database.exec("select social_private.prune_expired()");
            const nonces = await database.query("select nonce from social_private.proof_nonces");
            check(nonces.rows.length === 0, "Expired nonces are removed by normal retention");
            await call({ ...signin, ...proof(), proofExpiresAt: expired }, 409, "invalid_proof");
        });
    } finally {
        await database.close();
    }
});
