import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

const author = "10000000-0000-0000-0000-000000000001";
const friend = "10000000-0000-0000-0000-000000000002";
const reader = "10000000-0000-0000-0000-000000000003";
const game = "20000000-0000-0000-0000-000000000001";
const requestId = "30000000-0000-0000-0000-000000000001";
const image = { mediaType: "image/avif", data: "AAAAFGZ0eXBhdmlmAAAAAGF2aWYAAAAMbWV0YQAAAAAAAAAJbWRhdAA=" };
const tokens = { author: "a".repeat(64), friend: "b".repeat(64), reader: "c".repeat(64) };

async function digest(token: string): Promise<string> {
    const bytes = new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(token)));
    return Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
}

function check(value: unknown, message: string): asserts value {
    if (!value) throw new Error(message);
}

Deno.test("community posts, discussions and profiles enforce visibility and transactional quota", async () => {
    const database = new PGlite();
    try {
        await database.exec(`
            create role anon; create role authenticated; create role service_role bypassrls;
            create schema storage;
            create table storage.buckets (
                id text primary key, name text not null, public boolean,
                file_size_limit bigint, allowed_mime_types text[]
            );
            create table storage.objects (name text primary key, bucket_id text, metadata jsonb);
            alter table storage.objects enable row level security;
            grant usage on schema storage to service_role;
            grant select, insert, delete on storage.objects to service_role;
        `);
        const migrations = new URL("../migrations/", import.meta.url);
        const filenames: string[] = [];
        for await (const entry of Deno.readDir(migrations)) {
            if (entry.name.endsWith(".sql") && !entry.name.includes("_schedule_")) filenames.push(entry.name);
        }
        for (const filename of filenames.sort()) {
            await database.exec(await Deno.readTextFile(new URL(filename, migrations)));
        }

        const access = await database.query<{ private: boolean }>(`
            select not has_function_privilege('anon', 'public.loosey_posts_v1(jsonb)', 'execute')
                and not has_function_privilege('authenticated', 'public.loosey_posts_v1(jsonb)', 'execute')
                and not has_function_privilege('authenticated',
                    'social_private.community_profile(jsonb, uuid, timestamptz)', 'execute')
                and exists (select 1 from storage.buckets where id = 'loosey-community-media' and not public) as private
        `);
        check(access.rows[0].private, "The posts RPC must be service-only");
        await database.query(
            `
            insert into social_private.accounts (id, friend_code, username) values
                ($1, 'L-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa', 'Author'),
                ($2, 'L-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', 'Friend'),
                ($3, 'L-cccccccccccccccccccccccccccccccc', 'Reader')
        `,
            [author, friend, reader],
        );
        for (const [id, token] of [[author, tokens.author], [friend, tokens.friend], [reader, tokens.reader]]) {
            await database.query(
                "insert into social_private.sessions values ($1, $2, now() + interval '1 day', now() + interval '1 hour')",
                [await digest(token), id],
            );
        }
        await database.query("insert into social_private.community_games (id, title) values ($1, 'Fixture game')", [
            game,
        ]);
        await database.query(
            `
            insert into social_private.friendships (lower_account, higher_account, requested_by, requested_at, accepted_at)
            values ($1, $2, $1, now(), now())
        `,
            [author, friend],
        );

        const storage = new Map<string, File>();
        let uploadWrites = 0;
        let loseUploadReply = false;
        const handler = createSocialHandler({
            projectUrl: "https://fixture.example",
            serviceKey: "fixture-key",
            verifierKey: "42".repeat(32),
            fetch: async (url, init) => {
                const path = new URL(String(url)).pathname;
                const name = path.split("/").at(-1)!;
                if (path.startsWith("/storage/v1/object/")) {
                    check(path.split("/").includes("loosey-community-media"), "Unexpected storage bucket");
                    if (init?.method === "POST") {
                        const file = (init.body as FormData).get("");
                        check(file instanceof File, "Expected multipart Storage upload");
                        check(new Headers(init.headers).get("x-upsert") === "false", "Uploads are immutable");
                        if (storage.has(name)) return Response.json({}, { status: 409 });
                        storage.set(name, file);
                        uploadWrites++;
                        await database.query(
                            "insert into storage.objects values ($1, 'loosey-community-media', $2::jsonb)",
                            [name, JSON.stringify({ size: file.size, mimetype: file.type })],
                        );
                        if (loseUploadReply) {
                            loseUploadReply = false;
                            throw new Error("Storage reply lost after write");
                        }
                        return Response.json({});
                    }
                    if (init?.method === "DELETE") {
                        const { prefixes } = JSON.parse(String(init.body));
                        for (const id of prefixes) {
                            storage.delete(id);
                            await database.query("delete from storage.objects where name = $1", [id]);
                        }
                        return Response.json([]);
                    }
                    check(path.includes("/authenticated/"), "Reads require the server Storage path");
                    const file = storage.get(name);
                    return file ? new Response(file) : new Response(null, { status: 404 });
                }
                check(name === "loosey_posts_v1" || name === "loosey_reviews_v1", "Unexpected RPC");
                const { command } = JSON.parse(String(init?.body));
                check(!JSON.stringify(command).includes(image.data), "Image bytes must stay outside Postgres");
                const { rows } = await database.query<{ response: unknown }>(
                    `select public.${name}($1::jsonb) as response`,
                    [JSON.stringify(command)],
                );
                return Response.json(rows[0].response);
            },
        });
        await database.exec("set role service_role");

        const call = async (who: keyof typeof tokens | null, expected: number, command: object, route = "posts") => {
            const headers = new Headers({ "cf-connecting-ip": "192.0.2.7", "content-type": "application/json" });
            if (who) headers.set("authorization", "Bearer " + tokens[who]);
            const request = new Request("https://fixture.example/social/v1/community/" + route, {
                method: "POST",
                headers,
                body: JSON.stringify(command),
            });
            // The deployed Deno 2.1 runtime lacks these codecs. Keep exercising that environment on newer test runners.
            const codecs = [
                { target: Uint8Array, name: "fromBase64" },
                { target: Uint8Array.prototype, name: "toBase64" },
                { target: Uint8Array.prototype, name: "toHex" },
            ].map(({ target, name }) => ({ target, name, descriptor: Object.getOwnPropertyDescriptor(target, name) }));
            let response: Response;
            try {
                for (const { target, name } of codecs) Reflect.deleteProperty(target, name);
                response = await handler(request);
            } finally {
                for (const { target, name, descriptor } of codecs) {
                    if (descriptor) Object.defineProperty(target, name, descriptor);
                }
            }
            const body = response.status === 204 ? {} : await response.json();
            check(
                response.status === expected,
                `Expected ${expected} for ${JSON.stringify(command)}, got ${response.status}: ${JSON.stringify(body)}`,
            );
            check(
                response.headers.get("cache-control") === "no-store, no-transform",
                "Community responses are private",
            );
            return body;
        };
        await call(null, 401, { action: "list", gameId: game });
        const draft = {
            action: "create",
            gameId: game,
            requestId,
            title: "Holiday",
            body: "",
            kind: "gallery",
            visibility: "friends",
            images: [image],
        };
        await call("author", 422, { ...draft, images: [{ ...image, data: "aW52YWxpZA==" }] });
        await call("author", 422, { ...draft, images: [{ ...image, data: image.data.slice(0, -1) }] });
        await call("author", 422, { ...draft, images: [{ ...image, data: image.data.slice(0, -2) + "B=" }] });
        await call("author", 422, { action: "storage_cleanup" });
        loseUploadReply = true;
        await call("author", 503, draft);
        const staging = await call("friend", 200, { action: "list", gameId: game });
        check(staging.posts.length === 0, "Interrupted uploads must stay invisible");
        const { post } = await call("author", 201, draft);
        check(Number(uploadWrites) === 1, "Retry should publish the already-written object");
        check((await call("author", 200, draft)).post.id === post.id, "Retry should reuse the same post");
        await call("author", 409, { ...draft, title: "Different" });
        await call("reader", 404, { action: "media", postId: post.id, index: 0 });
        const media = await call("friend", 200, { action: "media", postId: post.id, index: 0 });
        check(media.data === image.data, "Expected the original AVIF payload");
        await call("reader", 404, { action: "comment", postId: post.id, body: "Hidden" });
        await call("friend", 201, { action: "comment", postId: post.id, body: "Nice!" });
        check(
            (await call("author", 200, { action: "read", postId: post.id })).comments[0].username === "Friend",
            "Expected friend comment",
        );

        const poll = {
            ...draft,
            requestId: crypto.randomUUID(),
            kind: "poll",
            visibility: "public",
            images: [],
            options: ["First", "Second"],
        };
        const { post: ballot } = await call("author", 201, poll);
        const vote = { action: "vote", postId: ballot.id, option: 1 };
        await call("reader", 200, vote);
        const repeated = await call("reader", 200, vote);
        check(repeated.post.options[1].votes === 1 && repeated.post.viewerVote === 1, "Retry must preserve one vote");
        await call("reader", 409, { ...vote, option: 0 });

        const settings = {
            action: "profile_settings",
            playedAudience: "friends",
            activityAudience: "public",
            friendsAudience: "friends",
            banner: image,
        };
        const utcOffset = (seconds: number) => new Date(Date.now() + seconds * 1000).toISOString();
        const played = {
            action: "played",
            gameId: game,
            playSegments: [
                { startUtc: utcOffset(-7200), endUtc: utcOffset(-1800) },
                { startUtc: utcOffset(-3600), endUtc: utcOffset(-1800) },
                { startUtc: utcOffset(-15 * 86400), endUtc: utcOffset(-15 * 86400 + 60) },
            ],
        };
        await call("author", 204, played);
        await call("author", 204, settings);
        const { profile: initial } = await call("friend", 200, { action: "profile", profileId: author });
        check(
            initial.canViewRecentlyPlayed === true && initial.canViewActivity === true && initial.canViewFriends === true &&
                initial.recentlyPlayed.length === 0 && initial.friends[0].id === friend,
            "Private play must never become visible retroactively",
        );
        await call("author", 204, played);
        await call("author", 204, played);
        const { profile: view } = await call("friend", 200, { action: "profile", profileId: author });
        const { rows: [relationship] } = await database.query<{ id: string }>(
            "select id from social_private.friendships where lower_account = $1",
            [author],
        );
        const { profile: throughFriendship } = await call("friend", 200, {
            action: "profile",
            relationshipId: relationship.id,
        });
        check(throughFriendship.id === author, "Accepted relations resolve to the other profile");
        const { profile: legacyFriendship } = await call("friend", 200, {
            action: "profile",
            relationshipId: relationship.id,
            profileId: null,
        });
        check(legacyFriendship.id === author, "An unused null profile ID does not break older clients opening a friend profile");
        await call("friend", 422, { action: "profile", relationshipId: relationship.id, profileId: reader });
        await call("reader", 404, { action: "profile", relationshipId: relationship.id });
        check(
            view.recentlyPlayed.length === 1 && view.recentlyPlayed[0].twoWeekPlaySeconds === 5400 &&
                view.banner.data === image.data,
            "Expected one recent game and the banner",
        );
        const { profile: withoutBanner } = await call("friend", 200, {
            action: "profile",
            profileId: author,
            includeBanner: false,
        });
        check(!Object.hasOwn(withoutBanner, "banner") && withoutBanner.recentlyPlayed.length === 1,
            "New clients can omit the profile banner while preserving other profile fields");
        const { profile: stranger } = await call("reader", 200, { action: "profile", profileId: author });
        check(
            stranger.canViewRecentlyPlayed === false && stranger.canViewFriends === false &&
                stranger.canViewActivity === true && stranger.recentlyPlayed.length === 0 && stranger.friends.length === 0 &&
                stranger.activity.length === 1 && stranger.activity[0].postId === ballot.id &&
                stranger.activity[0].activityKind === "post" &&
                Array.isArray(stranger.activeCommunities) && stranger.activeCommunities.length === 1 &&
                stranger.activeCommunities[0].gameId === game && stranger.activeCommunities[0].title === "Fixture game",
            "Public activity must not widen post or profile section access",
        );
        await call("author", 204, { ...settings, banner: undefined, activityAudience: "friends", friendsAudience: "public" });
        const { profile: limitedViewer } = await call("reader", 200, { action: "profile", profileId: author });
        check(
            limitedViewer.canViewActivity === false && limitedViewer.activity.length === 0 && limitedViewer.activeCommunities.length === 0 &&
                limitedViewer.canViewFriends === true && limitedViewer.friends[0].id === friend,
            "A signed-in stranger can see a public friends list but cannot see friends-only activity",
        );
        const { profile: activityViewer } = await call("friend", 200, { action: "profile", profileId: author });
        check(
            activityViewer.canViewActivity === true && activityViewer.activeCommunities[0].gameId === game &&
                activityViewer.activity.some((item: { postId: string }) => item.postId === ballot.id),
            "Accepted friends can see friends-only community activity",
        );
        await call("author", 204, { ...settings, banner: undefined });
        const { review } = await call("author", 200, {
            action: "save",
            gameId: game,
            title: "Review",
            body: "Review body",
            verdict: "recommended",
            visibility: "friends",
        }, "reviews");
        const { profile: reviewVisible } = await call("friend", 200, { action: "profile", profileId: author });
        check(
            reviewVisible.recentlyPlayed[0].reviewId === review.id,
            "Recent rows link an accessible review by the profile owner",
        );
        await call("author", 204, { ...settings, banner: undefined, playedAudience: "public" });
        const { profile: reviewHidden } = await call("reader", 200, { action: "profile", profileId: author });
        check(
            reviewHidden.canViewRecentlyPlayed === true && reviewHidden.recentlyPlayed[0].reviewId === undefined,
            "Public play history cannot reveal a friends-only review",
        );
        await call("author", 204, { ...settings, banner: undefined });
        await call("reader", 404, { action: "read", postId: review.id });
        await call("friend", 201, { action: "comment", postId: review.id, body: "Thanks for your review" });
        const discussion = await call("author", 200, { action: "read", postId: review.id });
        check(discussion.review.id === review.id && discussion.comments.length === 1, "Expected the review discussion");
        await call("author", 204, { action: "delete", reviewId: review.id }, "reviews");

        await database.query("delete from social_private.friendships where lower_account = $1", [author]);
        await call("friend", 404, { action: "media", postId: post.id, index: 0 });
        const { profile: formerFriend } = await call("friend", 200, { action: "profile", profileId: author });
        check(
            formerFriend.canViewRecentlyPlayed === false && formerFriend.canViewFriends === false &&
                formerFriend.recentlyPlayed.length === 0 && formerFriend.friends.length === 0,
            "Removal drops section access",
        );
        await call("reader", 404, { action: "delete", postId: post.id });
        await call("reader", 404, { action: "visibility", postId: post.id, visibility: "public" });
        await call("author", 200, { action: "visibility", postId: post.id, visibility: "public" });
        await call("reader", 200, { action: "media", postId: post.id, index: 0 });
        await call("author", 204, { action: "delete", postId: post.id });
        await call("author", 204, {
            ...settings,
            banner: null,
            playedAudience: "private",
            activityAudience: "private",
            friendsAudience: "private",
        });
        const { profile: owner } = await call("author", 200, { action: "profile" });
        check(owner.canViewRecentlyPlayed === true && owner.canViewActivity === true && owner.canViewFriends === true,
            "The owner can see each section even when all three are private");
        const { profile: privateProfile } = await call("reader", 200, { action: "profile", profileId: author });
        check(privateProfile.canViewRecentlyPlayed === false && privateProfile.canViewActivity === false &&
            privateProfile.canViewFriends === false && privateProfile.recentlyPlayed.length === 0 &&
            privateProfile.activity.length === 0 && privateProfile.activeCommunities.length === 0 && privateProfile.friends.length === 0,
            "Private sections expose a visibility flag without exposing their contents");
        check(storage.size === 0, "Post and banner deletion remove their backing Storage objects");
        await call("author", 204, { action: "delete", postId: ballot.id });
        const interrupted = { ...draft, requestId: crypto.randomUUID() };
        loseUploadReply = true;
        await call("author", 503, interrupted);
        await database.query(
            "update social_private.community_media set purge_after = now() - interval '1 second' where batch_id = $1",
            [interrupted.requestId],
        );
        const replacement = await call("author", 201, interrupted);
        check(Number(storage.size) === 1, "An expired reservation is reclaimed before retrying");
        await call("author", 204, { action: "delete", postId: replacement.post.id });
        await database.query("update social_private.accounts set storage_used_bytes = 1000000000 where id = $1", [
            author,
        ]);
        const quotaRejected = await call("author", 409, { ...draft, requestId: crypto.randomUUID() });
        check(quotaRejected.code === "storage_quota_exceeded", "An atomic create must honor the shared quota");
        check(
            (await call("author", 200, { action: "list", gameId: game })).posts.length === 0,
            "Failed creates leave no rows",
        );
        await database.query(
            "update social_private.accounts a set storage_used_bytes = social_private.profile_storage_bytes(a) where id = $1",
            [author],
        );
        const testIds: string[] = [];
        for (let index = 0; index < 31; index++) {
            const created = await call("author", 201, {
                action: "create",
                gameId: game,
                requestId: crypto.randomUUID(),
                title: "Post " + index,
                body: "Example text",
                visibility: "public",
                kind: "text",
            });
            testIds.push(created.post.id);
        }
        const page = await call("reader", 200, { action: "list", gameId: game });
        check(page.posts.length === 30 && typeof page.nextBefore === "string", "A full page has a continuation");
        const last = await call("reader", 200, { action: "list", gameId: game, before: page.nextBefore });
        check(
            last.posts.length === 1 && last.posts[0].id === testIds[0] && !last.nextBefore,
            "The cursor continues without overlap",
        );
        for (const id of testIds) await call("author", 204, { action: "delete", postId: id });

        const { rows: usage } = await database.query<{ released: boolean }>(
            "select storage_used_bytes = social_private.profile_storage_bytes(accounts) as released from social_private.accounts",
        );
        check(
            usage.every((account) => account.released),
            "Removing posts and banners should release all associated storage",
        );

        const rankedGame = (number: number) => `20000000-0000-0000-0000-${String(number).padStart(12, "0")}`;
        await database.query(`
            insert into social_private.community_games (id, title, steam_app_id)
            select ('20000000-0000-0000-0000-' || lpad(number::text, 12, '0'))::uuid,
                'Ranking game ' || number, case when number = 3 then 12345 end
            from generate_series(2, 11) number
        `);
        const rankingPost = async (number: number, daysAgo: number, owner: string, visibility = "public", kind = "text") => {
            const { rows: [row] } = await database.query<{ id: string }>(`
                insert into social_private.community_posts
                    (game_id, owner_id, request_id, request_fingerprint, kind, title, body, visibility, created_at, storage_bytes)
                values ($1, $2, gen_random_uuid(), ''::bytea, $3, 'Ranking post', '', $4, now() - $5::int * interval '1 day', 1)
                returning id
            `, [rankedGame(number), owner, kind, visibility, daysAgo]);
            return row.id;
        };
        const thread = await rankingPost(2, 30, friend);
        for (const day of [2, 3, 4]) await rankingPost(3, day, author);
        await database.exec("begin");
        await rankingPost(4, 5, author);
        await rankingPost(5, 5, author);
        await database.exec("commit");
        await rankingPost(6, 10, author);
        await rankingPost(7, 20, author);
        await rankingPost(8, 30, author);
        for (const day of [91, 92, 93, 94]) await rankingPost(9, day, author);
        const rankingPoll = await rankingPost(9, 1, friend, "public", "poll");
        const hiddenThread = await rankingPost(10, 1, author, "friends");
        await database.query("insert into social_private.community_poll_options values ($1, 0, 'First')", [rankingPoll]);
        await database.query("insert into social_private.community_poll_votes values ($1, $2, 0, now())", [rankingPoll, author]);
        await database.query(`
            insert into social_private.community_comments (post_id, owner_id, body, created_at)
            values ($1, $2, 'Recent post comment', now() - interval '3 days'), ($3, $2, 'Hidden post comment', now())
        `, [thread, author, hiddenThread]);
        const rankingReview = async (number: number, visibility: string) => {
            const { rows: [row] } = await database.query<{ review_id: string }>(`
                with review as (
                    insert into social_private.community_reviews (game_id, owner_id, visibility, current_revision_id, updated_at)
                    values ($1, $2, $3, gen_random_uuid(), now() - interval '4 days')
                    returning id, current_revision_id
                )
                insert into social_private.community_review_revisions (id, review_id, created_at, title, body, verdict)
                select current_revision_id, id, now() - interval '4 days', 'Current review', 'Body', 'recommended' from review
                union all
                select gen_random_uuid(), id, now() - interval '5 days', 'Earlier review', 'Body', 'recommended' from review
                returning review_id
            `, [rankedGame(number), author, visibility]);
            return row.review_id;
        };
        const visibleRankingReview = await rankingReview(2, "public");
        const hiddenRankingReview = await rankingReview(11, "private");
        await database.query(`
            insert into social_private.community_comments (review_id, owner_id, body, created_at)
            values ($1, $2, 'Recent review comment', now() - interval '3 days'), ($3, $2, 'Hidden review comment', now() - interval '1 day')
        `, [visibleRankingReview, author, hiddenRankingReview]);
        await call("author", 204, { ...settings, banner: undefined });
        const { profile: ranked } = await call("reader", 200, { action: "profile", profileId: author });
        check(
            ranked.activeCommunities.map((row: { gameId: string }) => row.gameId).join() === [3, 2, 4, 5, 6, 7].map(rankedGame).join() &&
                ranked.activeCommunities[0].steamAppId === 12345,
            "Rank at most six visible communities by recent authored events, newest event, then game ID",
        );
        const { profile: rankedOwner } = await call("author", 200, { action: "profile" });
        check(
            rankedOwner.activeCommunities.map((row: { gameId: string }) => row.gameId).join() === [3, 2, 10, 11, 4, 5].map(rankedGame).join(),
            "The owner can count activity from their own friends-only post and private review",
        );
        await database.query("delete from social_private.sessions where account_id = $1", [reader]);
        await call("reader", 401, { action: "list", gameId: game });
    } finally {
        await database.close();
    }
});
