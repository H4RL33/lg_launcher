insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values ('loosey-community-media', 'loosey-community-media', false, 1000000, array['image/avif', 'image/jxr']);

create policy loosey_community_media_server_only on storage.objects as restrictive for all to anon, authenticated
using (bucket_id <> 'loosey-community-media') with check (bucket_id <> 'loosey-community-media');

create table social_private.community_media (
    id uuid primary key default gen_random_uuid(),
    owner_id uuid references social_private.accounts (id) on delete set null,
    batch_id uuid not null,
    purpose text not null check (purpose in ('create', 'profile_settings')),
    position integer not null check (position between 0 and 2),
    media_type text not null check (media_type in ('image/avif', 'image/jxr')),
    byte_count integer not null check (byte_count between 1 and 1000000),
    digest social_private.digest_hex not null,
    state text not null default 'staging' check (state in ('staging', 'live', 'deleting')),
    purge_after timestamptz,
    unique (owner_id, batch_id, purpose, position)
);

create index community_media_pending_cleanup on social_private.community_media (purge_after, id)
    where purge_after is not null;

alter table social_private.community_media enable row level security;
revoke all on social_private.community_media from public, anon, authenticated;
grant select, insert, update, delete on social_private.community_media to service_role;

create function social_private.community_media_descriptor(media social_private.community_media) returns jsonb
language sql immutable strict security invoker set search_path = '' as $$
    select jsonb_build_object('id', (media).id, 'mediaType', (media).media_type, 'size', (media).byte_count);
$$;

create function social_private.community_media_stored(media social_private.community_media) returns boolean
language sql stable security invoker set search_path = '' as $$
    select exists (
        select 1 from storage.objects o where o.bucket_id = 'loosey-community-media' and o.name = (media).id::text
            and o.metadata ->> 'size' = (media).byte_count::text and o.metadata ->> 'mimetype' = (media).media_type
    );
$$;

create function social_private.retire_community_media() returns trigger
language plpgsql security invoker set search_path = '' as $$
declare
    object_id uuid;
begin
    if tg_table_name = 'community_post_images' then
        object_id := old.media_id;
    elsif tg_op = 'DELETE' then
        object_id := old.banner_media_id;
    elsif old.banner_media_id is distinct from new.banner_media_id then
        object_id := old.banner_media_id;
    end if;
    update social_private.community_media m
    set state = 'deleting', purge_after = statement_timestamp()
    where m.id = object_id and m.state = 'live';
    return null;
end;
$$;

create function social_private.retire_orphaned_community_media() returns trigger
language plpgsql security invoker set search_path = '' as $$
begin
    new.state := 'deleting';
    -- Preserve a staging lease so a concurrent Storage request has time to settle.
    new.purge_after := coalesce(old.purge_after, statement_timestamp());
    return new;
end;
$$;

create trigger retire_orphaned_community_media before update of owner_id on social_private.community_media
for each row when (old.owner_id is not null and new.owner_id is null)
execute function social_private.retire_orphaned_community_media();

create table social_private.community_posts (
    id uuid primary key default gen_random_uuid(),
    game_id uuid not null references social_private.community_games (id),
    owner_id uuid not null references social_private.accounts (id) on delete cascade,
    request_id uuid not null,
    request_fingerprint bytea not null,
    kind text not null check (kind in ('text', 'gallery', 'poll')),
    title text not null check (octet_length(title) between 1 and 512),
    body text not null check (octet_length(body) <= 16384),
    visibility text not null check (visibility in ('public', 'friends')),
    created_at timestamptz not null,
    storage_bytes integer not null check (storage_bytes > 0),
    unique (owner_id, request_id)
);

create index community_posts_feed on social_private.community_posts (game_id, created_at desc, id desc);
create index community_posts_author_activity on social_private.community_posts (owner_id, created_at desc, id desc);

create table social_private.community_post_images (
    post_id uuid not null references social_private.community_posts (id) on delete cascade,
    position integer not null check (position between 0 and 2),
    media_id uuid not null unique references social_private.community_media (id),
    primary key (post_id, position)
);

create table social_private.community_poll_options (
    post_id uuid not null references social_private.community_posts (id) on delete cascade,
    position integer not null check (position between 0 and 5),
    label text not null check (octet_length(label) between 1 and 160),
    primary key (post_id, position)
);

create table social_private.community_poll_votes (
    post_id uuid not null,
    voter_id uuid not null references social_private.accounts (id) on delete cascade,
    position integer not null,
    created_at timestamptz not null,
    primary key (post_id, voter_id),
    foreign key (post_id, position) references social_private.community_poll_options (post_id, position) on delete cascade
);

create index community_poll_votes_option on social_private.community_poll_votes (post_id, position);
create index community_poll_votes_voter on social_private.community_poll_votes (voter_id, created_at desc, post_id);

create table social_private.community_comments (
    id uuid primary key default gen_random_uuid(),
    post_id uuid references social_private.community_posts (id) on delete cascade,
    review_id uuid references social_private.community_reviews (id) on delete cascade,
    owner_id uuid not null references social_private.accounts (id) on delete cascade,
    body text not null check (octet_length(body) between 1 and 4096),
    created_at timestamptz not null,
    check (num_nonnulls(post_id, review_id) = 1)
);

create index community_comments_post_thread on social_private.community_comments (post_id, created_at, id)
    where post_id is not null;
create index community_comments_review_thread on social_private.community_comments (review_id, created_at, id)
    where review_id is not null;
create index community_comments_author on social_private.community_comments (owner_id, created_at desc, id desc);

alter table social_private.accounts
    add column played_audience text not null default 'private' check (played_audience in ('private', 'friends', 'public')),
    add column activity_audience text not null default 'private' check (activity_audience in ('private', 'friends', 'public')),
    add column friends_audience text not null default 'private' check (friends_audience in ('private', 'friends', 'public')),
    add column banner_media_id uuid unique references social_private.community_media (id);

create trigger retire_community_post_images after delete on social_private.community_post_images
for each row execute function social_private.retire_community_media();

create trigger retire_community_profile_banner after update of banner_media_id or delete on social_private.accounts
for each row execute function social_private.retire_community_media();

create table social_private.community_recent_games (
    owner_id uuid not null references social_private.accounts (id) on delete cascade,
    game_id uuid not null references social_private.community_games (id),
    played_at timestamptz not null,
    play_segments tstzmultirange,
    primary key (owner_id, game_id)
);

create index community_recent_games_by_game on social_private.community_recent_games (game_id);
create index community_recent_games_recency on social_private.community_recent_games (owner_id, played_at desc, game_id);

alter table social_private.community_posts enable row level security;
alter table social_private.community_post_images enable row level security;
alter table social_private.community_poll_options enable row level security;
alter table social_private.community_poll_votes enable row level security;
alter table social_private.community_comments enable row level security;
alter table social_private.community_recent_games enable row level security;

revoke all on social_private.community_posts, social_private.community_post_images,
    social_private.community_poll_options, social_private.community_poll_votes, social_private.community_comments,
    social_private.community_recent_games from public, anon, authenticated;
grant select, insert, update, delete on social_private.community_posts, social_private.community_post_images,
    social_private.community_poll_options, social_private.community_poll_votes, social_private.community_comments,
    social_private.community_recent_games to service_role;

create function social_private.can_view_community_audience(audience text, owner_id uuid, viewer_id uuid) returns boolean
language sql stable security invoker set search_path = '' as $$
    select viewer_id is not null and (
        viewer_id = owner_id or audience = 'public' or (
            audience = 'friends' and exists (
                select 1 from social_private.friendships f
                where f.lower_account = least(owner_id, viewer_id) and f.higher_account = greatest(owner_id, viewer_id)
                    and f.accepted_at is not null
            )
        )
    );
$$;

create function social_private.community_post_storage_release() returns trigger
language plpgsql security invoker set search_path = '' as $$
begin
    perform social_private.adjust_account_storage(old.owner_id, -old.storage_bytes);
    return old;
end;
$$;

create trigger community_post_storage_release after delete on social_private.community_posts
for each row execute function social_private.community_post_storage_release();

create function social_private.community_comment_storage_release() returns trigger
language plpgsql security invoker set search_path = '' as $$
begin
    perform social_private.adjust_account_storage(old.owner_id, -octet_length(old.body));
    return old;
end;
$$;

create trigger community_comment_storage_release after delete on social_private.community_comments
for each row execute function social_private.community_comment_storage_release();

create function social_private.community_image_payload(media_type text, image_bytes bytea) returns jsonb
language sql immutable strict security invoker set search_path = '' as $$
    select jsonb_build_object('mediaType', media_type, 'data', replace(encode(image_bytes, 'base64'), E'\n', ''));
$$;

create function social_private.community_post_card(post social_private.community_posts, actor uuid) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_strip_nulls(jsonb_build_object(
        'id', (post).id, 'gameId', (post).game_id, 'authorId', a.id, 'username', a.username,
        'kind', (post).kind, 'title', (post).title, 'body', (post).body, 'visibility', (post).visibility,
        'createdAt', (post).created_at, 'canManage', actor = a.id,
        'imageCount', (select count(*) from social_private.community_post_images i where i.post_id = (post).id),
        'options', coalesce((
            select jsonb_agg(jsonb_build_object('label', o.label, 'votes', (
                select count(*) from social_private.community_poll_votes v
                where v.post_id = o.post_id and v.position = o.position
            )) order by o.position)
            from social_private.community_poll_options o where o.post_id = (post).id
        ), '[]'::jsonb),
        'viewerVote', (select v.position from social_private.community_poll_votes v where v.post_id = (post).id and v.voter_id = actor)
    ))
    from social_private.accounts a where a.id = (post).owner_id;
$$;

create function social_private.community_comment_card(comment social_private.community_comments) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_build_object('id', (comment).id, 'authorId', a.id, 'username', a.username,
        'body', (comment).body, 'createdAt', (comment).created_at)
    from social_private.accounts a where a.id = (comment).owner_id;
$$;

create function social_private.stage_community_media(actor uuid, batch uuid, purpose text, images jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    media social_private.community_media;
    image jsonb;
    image_position integer := 0;
    media_size integer;
    media_digest social_private.digest_hex;
    results jsonb := '[]'::jsonb;
begin
    perform a.id from social_private.accounts a where a.id = actor for no key update;
    for image in select value from jsonb_array_elements(images) loop
        media_size := (image ->> 'size')::integer;
        media_digest := image ->> 'digest';
        if media_digest is null or not coalesce(media_size between 1 and 1000000, false)
            or not coalesce(image ->> 'mediaType' in ('image/avif', 'image/jxr'), false) then
            raise sqlstate 'LQ004';
        end if;
        select m.* into media from social_private.community_media m
        where m.owner_id = actor and m.batch_id = batch and m.position = image_position
            and m.purpose = stage_community_media.purpose for no key update;
        if found then
            if media.state <> 'staging' or media.purge_after <= statement_timestamp()
                or media.byte_count <> media_size or media.digest <> media_digest
                or media.media_type <> image ->> 'mediaType' then
                raise sqlstate 'LQ005';
            end if;
        else
            perform social_private.adjust_account_storage(actor, media_size);
            insert into social_private.community_media (owner_id, batch_id, purpose, position, media_type, byte_count, digest, purge_after)
            values (actor, batch, purpose, image_position, image ->> 'mediaType', media_size, media_digest,
                statement_timestamp() + interval '5 minutes') returning * into media;
        end if;
        results := results || jsonb_build_array(social_private.community_media_descriptor(media)
            || jsonb_build_object('stored', social_private.community_media_stored(media)));
        image_position := image_position + 1;
    end loop;
    return jsonb_build_object('status', 200, 'staged', results);
end;
$$;

create function social_private.claim_community_media(actor uuid, batch uuid, purpose text, images jsonb) returns uuid[]
language plpgsql security invoker set search_path = '' as $$
declare
    media social_private.community_media;
    image jsonb;
    image_position integer := 0;
    media_ids uuid[] := '{}'::uuid[];
begin
    for image in select value from jsonb_array_elements(images) loop
        select m.* into media from social_private.community_media m
        where m.owner_id = actor and m.batch_id = batch and m.position = image_position
            and m.purpose = claim_community_media.purpose and m.state = 'staging'
            and m.purge_after > statement_timestamp() for no key update;
        if not found or media.digest is distinct from image ->> 'digest'
            or media.media_type is distinct from image ->> 'mediaType'
            or media.byte_count is distinct from (image ->> 'size')::integer
            or not social_private.community_media_stored(media) then
            raise sqlstate 'LQ003';
        end if;
        update social_private.community_media m set state = 'live', purge_after = null where m.id = media.id;
        media_ids := array_append(media_ids, media.id);
        image_position := image_position + 1;
    end loop;
    return media_ids;
end;
$$;

create function social_private.cleanup_community_media(command jsonb, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    ids uuid[];
    removed record;
    objects jsonb;
begin
    if command ->> 'action' = 'storage_cleanup' then
        with candidates as (
            select id from social_private.community_media m where m.purge_after <= request_at
            order by m.purge_after, m.id limit 12 for update skip locked
        ), expired as (
            update social_private.community_media m set state = 'deleting'
            from candidates c where m.id = c.id returning m.id
        )
        select coalesce(jsonb_agg(id), '[]'::jsonb) into objects from expired;
        return jsonb_build_object('status', 200, 'objects', objects);
    end if;

    select array_agg(value::uuid) into ids from jsonb_array_elements_text(command -> 'ids');
    -- Match the reservation lock order across accounts when reclaiming a batch.
    perform a.id from social_private.accounts a
    where a.id in (select m.owner_id from social_private.community_media m where m.id = any(ids))
    order by a.id for no key update;
    for removed in
        delete from social_private.community_media m
        where m.id = any(ids) and m.state = 'deleting' and not exists (
            select 1 from storage.objects o where o.bucket_id = 'loosey-community-media' and o.name = m.id::text
        )
        returning m.owner_id, m.byte_count
    loop
        perform social_private.adjust_account_storage(removed.owner_id, -removed.byte_count);
    end loop;
    return jsonb_build_object('status', 204);
end;
$$;

create function social_private.create_community_post(command jsonb, actor uuid, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    requested_game_id uuid := (command ->> 'gameId')::uuid;
    client_request_id uuid := (command ->> 'requestId')::uuid;
    post_title text := btrim(command ->> 'title');
    post_body text := btrim(coalesce(command ->> 'body', ''));
    post_kind text := command ->> 'kind';
    post_visibility text := command ->> 'visibility';
    images jsonb := coalesce(command -> 'images', '[]'::jsonb);
    options jsonb := coalesce(command -> 'options', '[]'::jsonb);
    labels text[] := '{}'::text[];
    media_ids uuid[];
    item jsonb;
    label text;
    storage_size integer;
    fingerprint bytea;
    post social_private.community_posts;
    preparation jsonb;
    position integer;
begin
    if client_request_id is null
        or not coalesce(octet_length(post_title) between 1 and 512, false)
        or octet_length(post_body) > 16384
        or jsonb_typeof(command -> 'title') is distinct from 'string'
        or (command ? 'body' and jsonb_typeof(command -> 'body') is distinct from 'string')
        or not coalesce(post_kind in ('text', 'gallery', 'poll'), false)
        or not coalesce(post_visibility in ('public', 'friends'), false)
        or jsonb_typeof(images) is distinct from 'array' or jsonb_typeof(options) is distinct from 'array' then
        return jsonb_build_object('status', 422, 'error', 'invalid_community_post');
    end if;

    if (post_kind = 'gallery' and jsonb_array_length(images) not between 1 and 3)
        or (post_kind = 'text' and (jsonb_array_length(images) > 1 or post_body = ''))
        or (post_kind = 'poll' and (jsonb_array_length(images) <> 0 or jsonb_array_length(options) not between 2 and 6))
        or (post_kind <> 'poll' and jsonb_array_length(options) <> 0) then
        return jsonb_build_object('status', 422, 'error', 'invalid_community_post');
    end if;

    for item in select value from jsonb_array_elements(options) loop
        label := btrim(item #>> '{}');
        if jsonb_typeof(item) <> 'string' or not coalesce(octet_length(label) between 1 and 160, false)
            or exists (select 1 from unnest(labels) previous where lower(previous) = lower(label)) then
            return jsonb_build_object('status', 422, 'error', 'invalid_poll_options');
        end if;
        labels := array_append(labels, label);
    end loop;

    if not exists (select 1 from social_private.community_games g where g.id = requested_game_id) then
        return jsonb_build_object('status', 404, 'error', 'community_game_not_found');
    end if;

    fingerprint := sha256(convert_to(jsonb_build_array(requested_game_id, post_kind, post_title, post_body, post_visibility,
        labels, images)::text, 'UTF8'));
    -- Serialize retry lookup and quota changes across this account's sessions.
    perform a.id from social_private.accounts a where a.id = actor for no key update;
    select p.* into post from social_private.community_posts p
    where p.owner_id = actor and p.request_id = client_request_id;
    if found then
        if post.request_fingerprint <> fingerprint then
            return jsonb_build_object('status', 409, 'error', 'community_post_conflict');
        end if;
        return jsonb_build_object('status', 200, 'post', social_private.community_post_card(post, actor));
    end if;

    storage_size := octet_length(post_title) + octet_length(post_body)
        + coalesce((select sum(octet_length(option)) from unnest(labels) option), 0);
    if command -> 'storagePrepare' = 'true'::jsonb then
        preparation := social_private.stage_community_media(actor, client_request_id, 'create', images);
        perform social_private.checked_storage_bytes(a.storage_used_bytes, storage_size)
        from social_private.accounts a where a.id = actor;
        return preparation;
    end if;

    media_ids := social_private.claim_community_media(actor, client_request_id, 'create', images);
    perform social_private.adjust_account_storage(actor, storage_size);
    insert into social_private.community_posts (game_id, owner_id, request_id, request_fingerprint, kind,
        title, body, visibility, created_at, storage_bytes)
    values (requested_game_id, actor, client_request_id, fingerprint, post_kind, post_title, post_body, post_visibility, request_at, storage_size)
    returning * into post;

    for position in 1..cardinality(media_ids) loop
        insert into social_private.community_post_images (post_id, position, media_id)
        values (post.id, position - 1, media_ids[position]);
    end loop;

    insert into social_private.community_poll_options (post_id, position, label)
    select post.id, option.ordinality - 1, option.label from unnest(labels) with ordinality option(label, ordinality);
    return jsonb_build_object('status', 201, 'post', social_private.community_post_card(post, actor));
end;
$$;

create function social_private.community_profile_activity(owner_id uuid, actor uuid) returns jsonb
language sql stable security invoker set search_path = '' as $$
    with events as (
        select p.game_id, p.id as post_id, p.title, p.kind, p.created_at, p.id as event_id, 'post' as activity_kind
        from social_private.community_posts p
        where p.owner_id = community_profile_activity.owner_id
            and social_private.can_view_community_audience(p.visibility, p.owner_id, actor)
        union all
        select r.game_id, r.id, revision.title, 'review', revision.created_at, r.id, 'review'
        from social_private.community_reviews r
        join social_private.community_review_revisions revision on revision.id = r.current_revision_id
        where r.owner_id = community_profile_activity.owner_id and social_private.can_view_review(r, actor)
        union all
        select coalesce(p.game_id, r.game_id), coalesce(p.id, r.id), coalesce(p.title, revision.title),
            case when r.id is not null then 'review' else p.kind end, c.created_at, c.id, 'comment'
        from social_private.community_comments c
        left join social_private.community_posts p on p.id = c.post_id
        left join social_private.community_reviews r on r.id = c.review_id
        left join social_private.community_review_revisions revision on revision.id = r.current_revision_id
        where c.owner_id = community_profile_activity.owner_id and (
            (p.id is not null and social_private.can_view_community_audience(p.visibility, p.owner_id, actor))
            or (r.id is not null and social_private.can_view_review(r, actor))
        )
        union all
        select p.game_id, p.id, p.title, p.kind, v.created_at, p.id, 'poll_vote'
        from social_private.community_poll_votes v
        join social_private.community_posts p on p.id = v.post_id
        where v.voter_id = community_profile_activity.owner_id
            and social_private.can_view_community_audience(p.visibility, p.owner_id, actor)
    ), recent_events as (
        select * from events order by created_at desc, event_id desc limit 20
    )
    select coalesce(jsonb_agg(jsonb_build_object('gameId', event.game_id, 'postId', event.post_id,
        'title', event.title, 'kind', event.kind, 'activityKind', event.activity_kind, 'createdAt', event.created_at)
        order by event.created_at desc, event.event_id desc), '[]'::jsonb)
    from recent_events event;
$$;

create function social_private.community_profile(command jsonb, actor uuid, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    profile_id uuid;
    requested_game_id uuid;
    owner social_private.accounts;
    recent jsonb := '[]'::jsonb;
    activity jsonb := '[]'::jsonb;
    friends jsonb := '[]'::jsonb;
    banner uuid;
    banner_media social_private.community_media;
    banner_batch uuid;
    relationship_id uuid;
    submitted_history tstzmultirange;
    rolling_window tstzmultirange := tstzmultirange(tstzrange(request_at - interval '336 hours', request_at, '[)'));
    new_played_audience text := command ->> 'playedAudience';
    new_activity_audience text := command ->> 'activityAudience';
    new_friends_audience text := command ->> 'friendsAudience';
begin
    if action = 'profile_settings' then
        if not coalesce(new_played_audience in ('private', 'friends', 'public'), false)
            or not coalesce(new_activity_audience in ('private', 'friends', 'public'), false)
            or not coalesce(new_friends_audience in ('private', 'friends', 'public'), false) then
            return jsonb_build_object('status', 422, 'error', 'invalid_profile_audience');
        end if;

        select a.* into owner from social_private.accounts a where a.id = actor for no key update;
        banner := owner.banner_media_id;
        if command ? 'banner' then
            if command -> 'banner' = 'null'::jsonb then
                banner := null;
            else
                if command -> 'banner' ->> 'mediaType' is distinct from 'image/avif' then
                    return jsonb_build_object('status', 422, 'error', 'invalid_community_image');
                end if;
                banner_batch := (command ->> 'storageBatch')::uuid;
                if command -> 'storagePrepare' = 'true'::jsonb then
                    return social_private.stage_community_media(actor, banner_batch, 'profile_settings',
                        jsonb_build_array(command -> 'banner'));
                end if;
                banner := (social_private.claim_community_media(actor, banner_batch, 'profile_settings',
                    jsonb_build_array(command -> 'banner')))[1];
            end if;
        end if;

        update social_private.accounts a
        set played_audience = new_played_audience, activity_audience = new_activity_audience,
            friends_audience = new_friends_audience, banner_media_id = banner
        where a.id = actor;

        if new_played_audience = 'private' then
            delete from social_private.community_recent_games g where g.owner_id = actor;
        end if;
        return jsonb_build_object('status', 204);
    end if;

    if action = 'played' then
        requested_game_id := (command ->> 'gameId')::uuid;
        if not exists (select 1 from social_private.community_games g where g.id = requested_game_id) then
            return jsonb_build_object('status', 404, 'error', 'community_game_not_found');
        end if;

        -- Serialize play writes with audience changes across sessions.
        select a.* into owner from social_private.accounts a where a.id = actor for no key update;
        if owner.played_audience <> 'private' then
            if command ? 'playSegments' then
                if jsonb_typeof(command -> 'playSegments') is distinct from 'array'
                    or jsonb_array_length(command -> 'playSegments') > 4096 then
                    return jsonb_build_object('status', 422, 'error', 'invalid_profile_playtime');
                end if;
                with segments as materialized (
                    select (value ->> 'startUtc')::timestamptz as start_at,
                        (value ->> 'endUtc')::timestamptz as end_at
                    from jsonb_array_elements(command -> 'playSegments')
                )
                select coalesce(range_agg(tstzrange(start_at, end_at, '[)')), '{}'::tstzmultirange) * rolling_window
                into submitted_history
                from segments
                where isfinite(start_at) and isfinite(end_at) and start_at < end_at;
                if isempty(submitted_history) then return jsonb_build_object('status', 204); end if;
            end if;
            insert into social_private.community_recent_games as recent_game (owner_id, game_id, played_at, play_segments)
            values (actor, requested_game_id, coalesce(upper(submitted_history), request_at), submitted_history)
            on conflict on constraint community_recent_games_pkey do update
            set played_at = greatest(recent_game.played_at, excluded.played_at),
                play_segments = case
                    when recent_game.play_segments is null then excluded.play_segments
                    when excluded.play_segments is null then recent_game.play_segments * rolling_window
                    else (recent_game.play_segments + excluded.play_segments) * rolling_window
                end;
            delete from social_private.community_recent_games r
            using (
                select latest.game_id from social_private.community_recent_games latest
                where latest.owner_id = actor
                order by latest.played_at desc, latest.game_id offset 12
            ) stale
            where r.owner_id = actor and r.game_id = stale.game_id;
        end if;
        return jsonb_build_object('status', 204);
    end if;

    relationship_id := (command ->> 'relationshipId')::uuid;
    if relationship_id is not null then
        if command ? 'profileId' then return jsonb_build_object('status', 422, 'error', 'invalid_community_profile'); end if;
        select case when f.lower_account = actor then f.higher_account else f.lower_account end into profile_id
        from social_private.friendships f where f.id = relationship_id
            and actor in (f.lower_account, f.higher_account) and f.accepted_at is not null;
        if not found then return jsonb_build_object('status', 404, 'error', 'community_profile_not_found'); end if;
    else
        profile_id := coalesce((command ->> 'profileId')::uuid, actor);
    end if;
    select a.* into owner from social_private.accounts a where a.id = profile_id;
    if not found then return jsonb_build_object('status', 404, 'error', 'community_profile_not_found'); end if;

    if social_private.can_view_community_audience(owner.played_audience, profile_id, actor) then
        select coalesce(jsonb_agg(jsonb_build_object('gameId', g.game_id, 'title', g.title, 'playedAt', g.played_at,
            'steamAppId', g.steam_app_id, 'reviewId', g.review_id,
            'twoWeekPlaySeconds', case when g.play_segments is not null then coalesce((
                select floor(sum(extract(epoch from (upper(segment) - lower(segment)))))::bigint
                from unnest(g.play_segments * rolling_window) as segment
            ), 0) end)
            order by g.played_at desc, g.game_id), '[]'::jsonb)
        into recent
        from (
            select recent_game.game_id, game.title, game.steam_app_id, recent_game.played_at,
                recent_game.play_segments, review.id as review_id
            from social_private.community_recent_games recent_game
            join social_private.community_games game on game.id = recent_game.game_id
            left join social_private.community_reviews review on review.owner_id = profile_id and review.game_id = game.id
                and social_private.can_view_review(review, actor)
            where recent_game.owner_id = profile_id
            order by recent_game.played_at desc, recent_game.game_id limit 3
        ) g;
    end if;

    if social_private.can_view_community_audience(owner.activity_audience, profile_id, actor) then
        activity := social_private.community_profile_activity(profile_id, actor);
    end if;

    if social_private.can_view_community_audience(owner.friends_audience, profile_id, actor) then
        select coalesce(jsonb_agg(jsonb_build_object('id', a.id, 'username', a.username) order by a.username, a.id), '[]'::jsonb)
        into friends
        from social_private.friendships f
        join social_private.accounts a on a.id = case when f.lower_account = profile_id then f.higher_account else f.lower_account end
        where profile_id in (f.lower_account, f.higher_account) and f.accepted_at is not null;
    end if;

    select m.* into banner_media from social_private.community_media m
    where m.id = owner.banner_media_id and m.state = 'live';
    return jsonb_build_object('status', 200, 'profile', jsonb_strip_nulls(jsonb_build_object(
        'id', owner.id, 'username', owner.username, 'bio', owner.bio,
        'avatar', case when social_private.can_view_community_audience('friends', profile_id, actor)
            then social_private.community_image_payload('application/octet-stream', owner.avatar_pixels) end,
        'banner', case when banner_media.id is not null then social_private.community_media_descriptor(banner_media) end,
        'own', profile_id = actor, 'playedAudience', owner.played_audience,
        'activityAudience', owner.activity_audience, 'friendsAudience', owner.friends_audience,
        'recentlyPlayed', recent, 'activity', activity, 'friends', friends
    )));
end;
$$;

create function social_private.list_community_posts(command jsonb, actor uuid) returns jsonb
language plpgsql stable security invoker set search_path = '' as $$
declare
    requested_game_id uuid := (command ->> 'gameId')::uuid;
    cursor_text text := command ->> 'before';
    cursor_time timestamptz;
    cursor_id uuid;
    posts jsonb;
    next_before text;
begin
    if not exists (select 1 from social_private.community_games g where g.id = requested_game_id) then
        return jsonb_build_object('status', 404, 'error', 'community_game_not_found');
    end if;

    if cursor_text is not null then
        if length(cursor_text) > 86 or array_length(string_to_array(cursor_text, '|'), 1) is distinct from 2 then
            return jsonb_build_object('status', 422, 'error', 'invalid_community_cursor');
        end if;
        cursor_time := split_part(cursor_text, '|', 1)::timestamptz;
        cursor_id := split_part(cursor_text, '|', 2)::uuid;
        if not isfinite(cursor_time) then return jsonb_build_object('status', 422, 'error', 'invalid_community_cursor'); end if;
    end if;

    with visible as materialized (
        select p from social_private.community_posts p
        where p.game_id = requested_game_id
            and (cursor_time is null or (p.created_at, p.id) < (cursor_time, cursor_id))
            and social_private.can_view_community_audience(p.visibility, p.owner_id, actor)
        order by p.created_at desc, p.id desc limit 31
    ), page as (
        select p from visible order by (p).created_at desc, (p).id desc limit 30
    )
    select coalesce(jsonb_agg(social_private.community_post_card(p, actor)
        order by (p).created_at desc, (p).id desc), '[]'::jsonb),
        case when (select count(*) from visible) > 30 then (
            select (last_post.p).created_at::text || '|' || (last_post.p).id::text
            from page last_post order by (last_post.p).created_at, (last_post.p).id limit 1
        ) end
    into posts, next_before from page;

    return jsonb_strip_nulls(jsonb_build_object('status', 200, 'posts', posts, 'nextBefore', next_before));
end;
$$;

create function public.loosey_posts_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    action text := command ->> 'action';
    admission jsonb;
    actor uuid;
    post_id uuid;
    option_index integer;
    retry_after integer;
    existing_vote integer;
    comment_body text;
    comment_count integer;
    post_visibility text;
    post social_private.community_posts;
    review social_private.community_reviews;
    media social_private.community_media;
    comment social_private.community_comments;
    comments jsonb;
begin
    -- Invoked only by the Edge Function, outside the public HTTP action allowlist.
    if action in ('storage_cleanup', 'storage_purged') then
        return social_private.cleanup_community_media(command, request_at);
    end if;
    admission := social_private.admit_community(command, request_at);
    if (admission ->> 'status')::integer <> 200 then return admission; end if;
    actor := (admission ->> 'actor')::uuid;

    -- Charge bounded writes separately, including payloads which later fail validation.
    if action in ('create', 'comment', 'profile_settings') then
        retry_after := social_private.spend_bucket('community:content', actor::text, 60, request_at);
        if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;
    end if;

    begin
        if action in ('profile', 'profile_settings', 'played') then
            return social_private.community_profile(command, actor, request_at);
        elsif action = 'create' then
            return social_private.create_community_post(command, actor, request_at);
        elsif action = 'list' then
            return social_private.list_community_posts(command, actor);
        elsif not coalesce(action in ('read', 'comment', 'vote', 'delete', 'visibility', 'media'), false) then
            return jsonb_build_object('status', 422, 'error', 'invalid_community_action');
        end if;

        post_id := (command ->> 'postId')::uuid;
        if post_id is null then return jsonb_build_object('status', 422, 'error', 'invalid_community_post'); end if;

        if action = 'delete' then
            delete from social_private.community_posts p where p.id = post_id and p.owner_id = actor;
            if found then return jsonb_build_object('status', 204); end if;
            return jsonb_build_object('status', 404, 'error', 'community_post_not_found');
        elsif action = 'visibility' then
            post_visibility := command ->> 'visibility';
            if not coalesce(post_visibility in ('public', 'friends'), false) then
                return jsonb_build_object('status', 422, 'error', 'invalid_community_post');
            end if;
            update social_private.community_posts p set visibility = post_visibility
            where p.id = post_id and p.owner_id = actor returning p.* into post;
            if found then return jsonb_build_object('status', 200, 'post', social_private.community_post_card(post, actor)); end if;
            return jsonb_build_object('status', 404, 'error', 'community_post_not_found');
        end if;

        if action in ('comment', 'vote') then
            -- Serialize mutations with visibility changes, and cap each comment thread.
            select p.* into post from social_private.community_posts p where p.id = post_id for no key update;
            if not found and action = 'comment' then
                select r.* into review from social_private.community_reviews r where r.id = post_id for no key update;
            end if;
        else
            select p.* into post from social_private.community_posts p where p.id = post_id;
            if not found and action = 'read' then
                select r.* into review from social_private.community_reviews r where r.id = post_id;
            end if;
        end if;

        if not (coalesce(social_private.can_view_community_audience(post.visibility, post.owner_id, actor), false)
            or coalesce(social_private.can_view_review(review, actor), false)) then
            return jsonb_build_object('status', 404, 'error', 'community_post_not_found');
        end if;

        if action = 'media' then
            option_index := (command ->> 'index')::integer;
            select m.* into media from social_private.community_post_images i
            join social_private.community_media m on m.id = i.media_id and m.state = 'live'
            where i.post_id = post.id and i.position = option_index;
            if not found then return jsonb_build_object('status', 404, 'error', 'community_image_not_found'); end if;
            return jsonb_build_object('status', 200, 'object', social_private.community_media_descriptor(media));
        elsif action = 'read' then
            select coalesce(jsonb_agg(social_private.community_comment_card(c) order by c.created_at, c.id), '[]'::jsonb)
            into comments
            from social_private.community_comments c where c.post_id = post.id or c.review_id = review.id;
            if review.id is not null then
                return jsonb_build_object('status', 200, 'review', social_private.review_card(review, actor), 'comments', comments);
            end if;
            return jsonb_build_object('status', 200, 'post', social_private.community_post_card(post, actor), 'comments', comments);
        elsif action = 'comment' then
            comment_body := btrim(command ->> 'body');
            if jsonb_typeof(command -> 'body') is distinct from 'string'
                or not coalesce(octet_length(comment_body) between 1 and 4096, false) then
                return jsonb_build_object('status', 422, 'error', 'invalid_community_comment');
            end if;
            select count(*) into comment_count from social_private.community_comments c
            where c.post_id = post.id or c.review_id = review.id;
            if comment_count >= 200 then return jsonb_build_object('status', 409, 'error', 'community_thread_full'); end if;
            perform social_private.adjust_account_storage(actor, octet_length(comment_body));
            insert into social_private.community_comments (post_id, review_id, owner_id, body, created_at)
            values (post.id, review.id, actor, comment_body, request_at) returning * into comment;
            return jsonb_build_object('status', 201, 'comment', social_private.community_comment_card(comment));
        end if;

        option_index := (command ->> 'option')::integer;
        if not exists (select 1 from social_private.community_poll_options o where o.post_id = post.id and o.position = option_index) then
            return jsonb_build_object('status', 422, 'error', 'invalid_poll_option');
        end if;
        select v.position into existing_vote from social_private.community_poll_votes v
        where v.post_id = post.id and v.voter_id = actor;
        if found and existing_vote <> option_index then return jsonb_build_object('status', 409, 'error', 'poll_already_voted'); end if;
        if not found then
            insert into social_private.community_poll_votes (post_id, voter_id, position, created_at)
            values (post.id, actor, option_index, request_at);
        end if;
        return jsonb_build_object('status', 200, 'post', social_private.community_post_card(post, actor));
    exception
        when sqlstate 'LQ003' then return jsonb_build_object('status', 409, 'error', 'community_upload_pending');
        when sqlstate 'LQ004' then return jsonb_build_object('status', 422, 'error', 'invalid_community_image');
        when sqlstate 'LQ005' then return jsonb_build_object('status', 409, 'error', 'community_upload_conflict');
        when sqlstate 'LQ002' then return jsonb_build_object('status', 409, 'error', 'storage_quota_exceeded');
        when invalid_text_representation or numeric_value_out_of_range or invalid_datetime_format or datetime_field_overflow then
            return jsonb_build_object('status', 422, 'error', 'invalid_community_request');
    end;
end;
$$;

revoke all on function
    social_private.can_view_community_audience(text, uuid, uuid),
    social_private.community_post_storage_release(),
    social_private.community_comment_storage_release(),
    social_private.community_media_descriptor(social_private.community_media),
    social_private.community_media_stored(social_private.community_media),
    social_private.retire_community_media(),
    social_private.retire_orphaned_community_media(),
    social_private.stage_community_media(uuid, uuid, text, jsonb),
    social_private.claim_community_media(uuid, uuid, text, jsonb),
    social_private.cleanup_community_media(jsonb, timestamptz),
    social_private.community_image_payload(text, bytea),
    social_private.community_post_card(social_private.community_posts, uuid),
    social_private.community_comment_card(social_private.community_comments),
    social_private.create_community_post(jsonb, uuid, timestamptz),
    social_private.community_profile_activity(uuid, uuid),
    social_private.community_profile(jsonb, uuid, timestamptz),
    social_private.list_community_posts(jsonb, uuid),
    public.loosey_posts_v1(jsonb) from public, anon, authenticated;
grant execute on function
    social_private.can_view_community_audience(text, uuid, uuid),
    social_private.community_post_storage_release(),
    social_private.community_comment_storage_release(),
    social_private.community_media_descriptor(social_private.community_media),
    social_private.community_media_stored(social_private.community_media),
    social_private.retire_community_media(),
    social_private.retire_orphaned_community_media(),
    social_private.stage_community_media(uuid, uuid, text, jsonb),
    social_private.claim_community_media(uuid, uuid, text, jsonb),
    social_private.cleanup_community_media(jsonb, timestamptz),
    social_private.community_image_payload(text, bytea),
    social_private.community_post_card(social_private.community_posts, uuid),
    social_private.community_comment_card(social_private.community_comments),
    social_private.create_community_post(jsonb, uuid, timestamptz),
    social_private.community_profile_activity(uuid, uuid),
    social_private.community_profile(jsonb, uuid, timestamptz),
    social_private.list_community_posts(jsonb, uuid),
    public.loosey_posts_v1(jsonb) to service_role;
