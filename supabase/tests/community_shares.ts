import { PGlite } from "npm:@electric-sql/pglite@0.6.1";
import { createSocialHandler } from "../functions/social/handler.ts";

const accounts = {
  author: "10000000-0000-0000-0000-000000000001",
  recipient: "10000000-0000-0000-0000-000000000002",
  other: "10000000-0000-0000-0000-000000000003",
};
const tokens = {
  author: "a".repeat(64),
  recipient: "b".repeat(64),
  other: "c".repeat(64),
};
const friendship = "20000000-0000-0000-0000-000000000001";
const pending = "20000000-0000-0000-0000-000000000002";
const otherFriendship = "20000000-0000-0000-0000-000000000003";
const game = "30000000-0000-0000-0000-000000000001";

function check(value: unknown, message: string): asserts value {
  if (!value) throw new Error(message);
}

Deno.test("community shares are private, revocable, and deduplicated across retries", async () => {
  const database = new PGlite();
  try {
    await database.exec(
      "create role anon; create role authenticated; create role service_role bypassrls;" +
        "create schema storage;" +
        "create table storage.buckets (id text primary key, name text, public boolean, " +
        "file_size_limit bigint, allowed_mime_types text[]);" +
        "create table storage.objects (name text primary key, bucket_id text, metadata jsonb);" +
        "alter table storage.objects enable row level security;" +
        "grant usage on schema storage to service_role;" +
        "grant select, insert, delete on storage.objects to service_role;",
    );
    const migrations = new URL("../migrations/", import.meta.url);
    const filenames: string[] = [];
    for await (const entry of Deno.readDir(migrations)) {
      if (entry.name.endsWith(".sql") && !entry.name.includes("_schedule_")) {
        filenames.push(entry.name);
      }
    }
    for (const filename of filenames.sort()) {
      await database.exec(
        await Deno.readTextFile(new URL(filename, migrations)),
      );
    }

    for (const who of ["author", "recipient", "other"] as const) {
      await database.query(
        "insert into social_private.accounts (id, friend_code, username) values ($1, $2, $3)",
        [
          accounts[who],
          "L-" + tokens[who].slice(0, 32),
          who,
        ],
      );
      const hash = await crypto.subtle.digest(
        "SHA-256",
        new TextEncoder().encode(tokens[who]),
      );
      const digest = Array.from(
        new Uint8Array(hash),
        (byte) => byte.toString(16).padStart(2, "0"),
      ).join("");
      await database.query(
        "insert into social_private.sessions values ($1, $2, now() + interval '1 day', now() + interval '1 hour')",
        [digest, accounts[who]],
      );
    }
    await database.query(
      "insert into social_private.community_games (id, title) values ($1, 'Fixture game')",
      [game],
    );
    await database.query(
      "insert into social_private.friendships " +
        "(id, lower_account, higher_account, requested_by, requested_at, accepted_at) values " +
        "($1, $2, $3, $2, now(), now()), ($4, $3, $5, $3, now(), null), ($6, $2, $5, $2, now(), now())",
      [
        friendship,
        accounts.author,
        accounts.recipient,
        pending,
        accounts.other,
        otherFriendship,
      ],
    );

    const handler = createSocialHandler({
      projectUrl: "https://fixture.example",
      serviceKey: "fixture-key",
      verifierKey: "42".repeat(32),
      fetch: async (url, init) => {
        const name = new URL(String(url)).pathname.split("/").at(-1)!;
        check(
          ["loosey_posts_v1", "loosey_reviews_v1", "loosey_shares_v1"].includes(
            name,
          ),
          "Unexpected RPC",
        );
        const { command } = JSON.parse(String(init?.body));
        const { rows } = await database.query<{ response: unknown }>(
          "select public." + name + "($1::jsonb) as response",
          [JSON.stringify(command)],
        );
        return Response.json(rows[0].response);
      },
    });
    type Viewer = keyof typeof accounts;
    const call = async (
      who: Viewer | "revoked" | null,
      expected: number,
      command: object | string,
      route = "shares",
    ) => {
      const headers = new Headers({
        "cf-connecting-ip": "192.0.2.7",
        "content-type": "application/json",
      });
      if (who) {
        headers.set(
          "authorization",
          "Bearer " + (who === "revoked" ? "d".repeat(64) : tokens[who]),
        );
      }
      const response = await handler(
        new Request("https://fixture.example/social/v1/community/" + route, {
          method: "POST",
          headers,
          body: typeof command === "string" ? command : JSON.stringify(command),
        }),
      );
      const body = response.status === 204 ? null : await response.json();
      check(
        response.status === expected,
        route + ": expected " + expected + ", received " +
          response.status + " " + JSON.stringify(body),
      );
      check(
        response.headers.get("cache-control") === "no-store, no-transform",
        "Shares must stay out of caches",
      );
      return body;
    };
    const list = async (who: Viewer) =>
      (await call(who, 200, { action: "list" })).events;
    const send = (
      postId: string,
      kind = "post",
      relationshipId = friendship,
    ) => ({
      action: "send",
      postId,
      kind,
      relationshipId,
    });

    await database.exec("set role service_role");
    await call(null, 401, { action: "list" });
    await call("revoked", 401, { action: "list" });
    check(
      (await list("recipient")).length === 0,
      "An account starts with no notices",
    );
    await call("author", 413, { action: "list", padding: "x".repeat(4096) });
    await call("author", 422, '{"action":"list","action":"send"}');
    await call("author", 422, send("bad-id"));
    await call("author", 422, send(crypto.randomUUID(), "screenshot"));

    const createPost = async (who: Viewer, visibility: string) =>
      (await call(who, 201, {
        action: "create",
        requestId: crypto.randomUUID(),
        gameId: game,
        kind: "text",
        title: "Original title",
        body: "Original body",
        visibility,
      }, "posts")).post.id;
    const post = await createPost("author", "public");
    const otherPost = await createPost("other", "friends");
    await call("recipient", 404, send(post, "post", pending));
    await call("author", 404, send(post, "post", pending));
    await call("recipient", 404, send(post, "post", otherFriendship));
    await call("author", 404, send(otherPost));
    await call("recipient", 404, send(otherPost));
    await call("author", 404, send(post, "review"));

    await call("author", 204, {
      ...send(post),
      gameId: crypto.randomUUID(),
      recipientId: accounts.other,
      actor: accounts.other,
      sessionDigest: "f".repeat(64),
    });
    const initial = await list("recipient");
    check(
      initial.length === 1,
      "Only the selected friend should receive a notice",
    );
    await call("author", 204, send(post));
    const repeated = await list("recipient");
    check(
      repeated.length === 1 && repeated[0].id === initial[0].id,
      "A retry preserves the existing event",
    );
    check(
      JSON.stringify(Object.keys(repeated[0]).sort()) ===
          '["gameId","id","kind","postId","username"]' &&
        repeated[0].gameId === game && repeated[0].postId === post &&
        repeated[0].kind === "post" &&
        repeated[0].username === "author",
      "Notices contain only canonical navigation metadata and the sender name",
    );
    check(
      (await list("author")).length === 0 && (await list("other")).length === 0,
      "No sender or third-party copy",
    );

    const reviewDraft = {
      action: "save",
      gameId: game,
      title: "Original review",
      body: "Original review body",
      verdict: "recommended",
      visibility: "private",
    };
    const { review } = await call("author", 200, reviewDraft, "reviews");
    await call("author", 404, send(review.id, "review"));
    let revision = review.revision.id;
    const setReviewVisibility = async (visibility: string) => {
      const result = await call("author", 200, {
        ...reviewDraft,
        visibility,
        expectedRevision: revision,
      }, "reviews");
      revision = result.review.revision.id;
    };
    await setReviewVisibility("friends");
    await call("author", 204, send(review.id, "review"));
    const withReview = await list("recipient");
    check(
      withReview.length === 2 && withReview[0].postId === review.id &&
        withReview[0].kind === "review",
      "Reviews are included and sorted newest first",
    );
    await setReviewVisibility("private");
    check(
      (await list("recipient")).length === 1,
      "A review becoming private revokes its notice",
    );

    const thirdPartyPost = await createPost("other", "public");
    await call("author", 204, send(thirdPartyPost));
    await call("other", 200, {
      action: "visibility",
      postId: thirdPartyPost,
      visibility: "friends",
    }, "posts");
    check(
      (await list("recipient")).length === 1,
      "A visibility change revokes a third-party post notice",
    );
    await call(
      "other",
      204,
      { action: "delete", postId: thirdPartyPost },
      "posts",
    );

    await database.query(
      "update social_private.community_share_events set shared_at = now() - interval '8 days' where post_id = $1",
      [post],
    );
    check(
      (await list("recipient")).length === 0,
      "Expired notices stay hidden between cleanup runs",
    );
    await call("author", 204, send(post));
    const resent = await list("recipient");
    check(
      resent.length === 1 && resent[0].id !== initial[0].id,
      "Sharing again after expiry creates a new notice",
    );
    await database.query(
      "update social_private.community_share_events set shared_at = now() - interval '8 days' where review_id = $1",
      [review.id],
    );
    await database.exec("reset role");
    await database.exec("select social_private.prune_community_share_events()");
    const pruned = await database.query<{ pruned: boolean }>(
      "select not exists (select 1 from social_private.community_share_events where review_id = $1) as pruned",
      [review.id],
    );
    check(pruned.rows[0].pruned, "The retention routine removes expired rows");

    const seeded = await database.query<{ id: string }>(
      "with posts as (insert into social_private.community_posts " +
        "(game_id, owner_id, request_id, request_fingerprint, kind, title, body, visibility, created_at, storage_bytes) " +
        "select $1, $2, gen_random_uuid(), '\\x00', 'text', 'Title', 'Body', 'public', " +
        "now() - interval '1 day' + position * interval '1 minute', 1 " +
        "from generate_series(1, 101) as position returning id, created_at), " +
        "notices as (insert into social_private.community_share_events " +
        "(relationship_id, sender_id, recipient_id, post_id, shared_at) " +
        "select $3, $2, $4, id, created_at from posts returning id, shared_at) " +
        "select id from notices order by shared_at desc limit 1",
      [game, accounts.author, friendship, accounts.recipient],
    );
    const access = await database.query<{ private: boolean }>(
      "select not has_function_privilege('anon', 'public.loosey_shares_v1(jsonb)', 'execute') " +
        "and not has_function_privilege('authenticated', 'public.loosey_shares_v1(jsonb)', 'execute') " +
        "and not has_table_privilege('anon', 'social_private.community_share_events', 'select') " +
        "and not has_table_privilege('authenticated', 'social_private.community_share_events', 'select') " +
        "and relrowsecurity as private from pg_catalog.pg_class " +
        "where oid = 'social_private.community_share_events'::regclass",
    );
    check(
      access.rows[0].private,
      "The share table and RPC must be private and use RLS",
    );
    await database.exec("set role service_role");
    const bounded = await list("recipient");
    check(
      bounded.length === 100 && bounded[0].id === resent[0].id &&
        bounded[1].id === seeded.rows[0].id,
      "A poll returns only the 100 newest notices",
    );
    await call("recipient", 204, send(post));
    check(
      (await list("author")).length === 1,
      "Either side of an accepted friendship can send",
    );
    await database.query(
      "delete from social_private.friendships where id = $1",
      [friendship],
    );
    check(
      (await list("recipient")).length === 0,
      "Removing friendship revokes public-post notices too",
    );
    await call("author", 404, send(post));
    await database.query(
      "select social_private.spend_bucket('community:share', $1, 30, statement_timestamp()) from generate_series(1, 30)",
      [accounts.author],
    );
    await call("author", 429, send(post));
    check(
      (await list("author")).length === 0,
      "The send limit leaves notification polling available",
    );
  } finally {
    await database.close();
  }
});
