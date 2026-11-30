# Social proof-of-work benchmark and plan

Aim for a roughly ten-second median on a representative gaming desktop before increasing the shared-IP allowance for successful proofs. Keep existing production limits during benchmarking.

## Reference hardware

AMD's Ryzen 7 9800X3D ranked first by popularity in UL's November 2026 3DMark CPU submissions and in the October 2026 PC Games Hardware dataset. Use it as the primary reference, the Ryzen 7 7800X3D as the Ryzen 7000 reference, and the Ryzen 9 5950X as the measured Ryzen 5000 reference. Valve's October survey reports processor vendors and core counts. A market-wide ranking by exact CPU model remains unknown from that survey. [UL CPU rankings](https://benchmarks.ul.com/compare/best-cpus?amount=0&minRating=0&reverseOrder=true&sortBy=POPULARITY&types=DESKTOP%2CMOBILE) · [PC Games Hardware survey](https://www.pcgameshardware.de/hardwaredata/) · [Steam Hardware Survey](https://store.steampowered.com/hwsurvey/)

## Local measurement

A single worker ran Release-mode .NET 10 on Windows with a Ryzen 9 5950X. Each attempt called `SHA256.HashData` on a 60-byte buffer with a 16-byte challenge, a little-endian 32-bit stage index, the previous 32-byte hash, and a little-endian 64-bit counter. A stage succeeds when the little-endian integer in the first eight digest bytes is below the threshold. Each stage starts its counter at zero and feeds its winning digest into the next stage. The first stage starts with a zeroed prior digest. Thirty-two stages reduce the variance of a single long search and cost the verifier 32 hashes.

After warm-up, three three-second samples produced 4.26, 4.20, and 3.66 million hashes per second. The median throughput gives a prototype threshold of `14,066,934,892,226` for approximately 42 million expected hashes across all stages. Three complete solves at that threshold took 12.00, 13.79, and 7.61 seconds. This is a small sample. Measure full solves on both X3D models and a slower supported PC before selecting a production threshold. Report median and 95th percentile under normal use and while a game runs.

## Rollout

1. Prototype a versioned, short-lived server challenge with one required proof per protected request. Bind it to the action, source, and a server-keyed digest of the normalized request. Keep raw sign-in numbers and tokens out of challenge data and logs. Verify the server signature, expiry, fixed proof length, and all stage results before attempting the protected operation. Atomically consume a challenge nonce in the shared datastore so it can authorize the operation once.
2. Start with enrollment issuance and sign-in on a development endpoint. Reuse the activation offer for the immediate activation step. Run the solver on a cancellable worker and show progress in the modal. Test cancellation, expiry, replay, concurrent submissions, invalid input and interruption. Routine presence updates, avatar reads and sign-out keep their existing paths.
3. Compare client solve time and server verification cost across the reference PCs and optimized solvers. Keep hard endpoint, network, and candidate budgets because optimized hardware can process many challenges. Throttle issuance and verification independently and preserve `Retry-After`.
4. Once the gated flow meets the timing and abuse tests, trial increasing the sign-in source allowance for verified proofs from 10 to 40 per 15 minutes. Keep the five per candidate and the current global allowance during the trial. Evaluate shared-network throttling, solve abandonment, server load and bad-proof volume before increasing other allowances. Keep rollback and compatibility for older launchers explicit in the rollout.
