insert into storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
values ('loosey-screenshots', 'loosey-screenshots', false, 6000000, array['image/avif', 'image/jxr']);

-- Keep this bucket private even if another bucket adds a permissive client policy later.
create policy loosey_screenshots_server_only on storage.objects as restrictive for all to anon, authenticated
using (bucket_id <> 'loosey-screenshots') with check (bucket_id <> 'loosey-screenshots');

create table social_private.screenshots (
    id uuid primary key default gen_random_uuid(),
    owner_id uuid not null references social_private.accounts (id),
    steam_app_id bigint not null check (steam_app_id between 1 and 4294967295),
    state text not null check (state in ('staging', 'ready', 'deleting')),
    visibility text not null check (visibility in ('friends', 'public')),
    media_type text not null check (media_type in ('image/avif', 'image/jxr')),
    object_key text generated always as (id::text || case when media_type = 'image/avif' then '.avif' else '.jxr' end) stored,
    size_bytes integer not null check (size_bytes between 1 and 6000000),
    notify_friends boolean not null default false,
    upload_key uuid,
    upload_fingerprint social_private.digest_hex,
    published_at timestamptz,
    purge_after timestamptz,
    check ((upload_key is null) = (upload_fingerprint is null)),
    check (
        (state = 'ready' and published_at is not null and purge_after is null)
        or (state = 'staging' and published_at is null and purge_after is not null)
        or (state = 'deleting' and purge_after is not null)
    )
);

create index screenshots_by_game on social_private.screenshots (steam_app_id, published_at desc, id desc)
    where state = 'ready';
create index screenshots_by_owner on social_private.screenshots (owner_id);
create unique index screenshots_by_upload_key on social_private.screenshots (owner_id, upload_key)
    where upload_key is not null;
create index screenshots_for_notifications on social_private.screenshots (owner_id, published_at desc, id desc)
    where state = 'ready' and notify_friends;
create index screenshots_for_cleanup on social_private.screenshots (purge_after) where purge_after is not null;

alter table social_private.screenshots enable row level security;
revoke all on social_private.screenshots from public, anon, authenticated, service_role;
grant select, insert, update, delete on social_private.screenshots to service_role;

create function social_private.screenshot_card(post social_private.screenshots, actor uuid) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_build_object(
        'id', post.id, 'kind', 'screenshot', 'steamAppId', post.steam_app_id,
        'username', a.username, 'visibility', post.visibility, 'mediaType', post.media_type,
        'sizeBytes', post.size_bytes, 'createdAt', post.published_at, 'canManage', post.owner_id = actor
    )
    from social_private.accounts a where a.id = post.owner_id;
$$;

create function social_private.can_view_screenshot(post social_private.screenshots, actor uuid) returns boolean
language sql stable security invoker set search_path = '' as $$
    select post.owner_id = actor or post.visibility = 'public' or exists (
        select 1 from social_private.friendships f
        where f.lower_account = least(post.owner_id, actor) and f.higher_account = greatest(post.owner_id, actor)
            and f.accepted_at is not null
    );
$$;

create function public.loosey_screenshots_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    action text := command ->> 'action';
    actor uuid;
    post_id uuid := (command ->> 'id')::uuid;
    purge_ids uuid[];
    app_id bigint := (command ->> 'steamAppId')::bigint;
    size_bytes integer := (command ->> 'sizeBytes')::integer;
    requested_visibility text := command ->> 'visibility';
    media_type text := command ->> 'mediaType';
    idempotency_key uuid := (command ->> 'uploadKey')::uuid;
    fingerprint social_private.digest_hex := command ->> 'uploadFingerprint';
    cursor_time timestamptz := (command ->> 'cursorTime')::timestamptz;
    cursor_id uuid := (command ->> 'cursorId')::uuid;
    retry_after integer;
    post social_private.screenshots;
    used_bytes bigint;
    project_bytes bigint;
    project_posts bigint;
    rows_json jsonb;
    next_before text;
begin
    -- These two commands are used by the Edge Function to reconcile object storage.
    if action = 'cleanup' then
        with candidates as (
            select id from social_private.screenshots where purge_after <= request_at
            order by purge_after, id limit 8 for update skip locked
        ), removed as (
            update social_private.screenshots s set state = 'deleting'
            from candidates c where s.id = c.id returning s.id, s.media_type
        )
        select coalesce(jsonb_agg(jsonb_build_object('id', r.id, 'mediaType', r.media_type)), '[]'::jsonb)
        into rows_json from removed r;
        return jsonb_build_object('status', 200, 'objects', rows_json);
    elsif action = 'purged' then
        select array_agg(value::uuid) into purge_ids from jsonb_array_elements_text(command -> 'ids');
        delete from social_private.screenshots s where s.state = 'deleting' and s.id = any(purge_ids)
            and not exists (select 1 from storage.objects o
                where o.bucket_id = 'loosey-screenshots' and o.name = s.object_key);
        if exists (select 1 from social_private.screenshots s where s.state = 'deleting' and s.id = any(purge_ids)) then
            return jsonb_build_object('status', 503);
        end if;
        return jsonb_build_object('status', 204);
    end if;

    if action in ('reserve', 'publish') then
        select account_id into actor from social_private.sessions
        where digest = command ->> 'sessionDigest' and valid_until > request_at;
    else
        if command ->> 'source' is null or command ->> 'network' is null then
            return jsonb_build_object('status', 503);
        end if;
        begin
            retry_after := social_private.spend_bucket('screenshots:global', '', 6000, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
            retry_after := social_private.spend_bucket('screenshots:network', command ->> 'network', 1200, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
            retry_after := social_private.spend_bucket('screenshots:source', command ->> 'source', 480, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
            update social_private.sessions
            set valid_until = greatest(valid_until, least(expires_at, request_at + interval '1 hour'))
            where digest = command ->> 'sessionDigest' and valid_until > request_at
            returning account_id into actor;
            if action = 'upload' and actor is not null then
                retry_after := social_private.spend_bucket('screenshots:upload', actor::text, 12, request_at);
                if retry_after > 0 then raise sqlstate 'LQ001'; end if;
            end if;
        exception when sqlstate 'LQ001' then
            return jsonb_build_object('status', 429, 'retryAfter', retry_after);
        end;
    end if;
    if actor is null then return jsonb_build_object('status', 401, 'error', 'invalid_session'); end if;

    if action = 'upload' then return jsonb_build_object('status', 204); end if;

    if action = 'notifications' then
        select coalesce(jsonb_agg(n.card order by n.published_at desc, n.id desc), '[]'::jsonb)
        into rows_json from (
            select s.published_at, s.id, jsonb_build_object(
                'id', s.id, 'kind', 'screenshot', 'steamAppId', s.steam_app_id,
                'username', a.username, 'createdAt', s.published_at
            ) as card
            from social_private.friendships f
            join social_private.screenshots s on s.owner_id = case when f.lower_account = actor
                then f.higher_account else f.lower_account end
            join social_private.accounts a on a.id = s.owner_id
            where actor in (f.lower_account, f.higher_account) and f.accepted_at <= s.published_at
                and s.state = 'ready' and s.notify_friends and s.published_at > request_at - interval '7 days'
            order by s.published_at desc, s.id desc limit 40
        ) n;
        return jsonb_build_object('status', 200, 'notifications', rows_json);
    end if;

    if not coalesce(app_id between 1 and 4294967295, false) then return jsonb_build_object('status', 422); end if;

    if action = 'reserve' then
        if not coalesce(size_bytes between 1 and 6000000, false)
            or not coalesce(media_type in ('image/avif', 'image/jxr'), false)
            or not coalesce(requested_visibility in ('friends', 'public'), false) then
            return jsonb_build_object('status', 422);
        end if;
        -- Every state occupies the measured bytes until the Storage API confirms removal.
        -- Serialize reservations across accounts to protect the shared Free-plan capacity.
        perform pg_advisory_xact_lock(521045, 1);
        if idempotency_key is not null then
            select s.* into post from social_private.screenshots s
            where s.owner_id = actor and s.upload_key = idempotency_key;
            if found then
                if post.upload_fingerprint is distinct from fingerprint or post.state = 'deleting' then
                    return jsonb_build_object('status', 409, 'error', 'screenshot_upload_conflict');
                end if;
                if post.state = 'ready' then
                    return jsonb_build_object('status', 200, 'screenshot', social_private.screenshot_card(post, actor));
                end if;
                if post.purge_after <= request_at then return jsonb_build_object('status', 503); end if;
                return jsonb_build_object('status', 201, 'id', post.id, 'mediaType', post.media_type, 'resume', true);
            end if;
        end if;
        select coalesce(sum(s.size_bytes) filter (where s.owner_id = actor), 0),
            coalesce(sum(s.size_bytes), 0), count(*)
        into used_bytes, project_bytes, project_posts from social_private.screenshots s;
        if used_bytes + size_bytes > 1000000000 then
            return jsonb_build_object('status', 409, 'error', 'screenshot_quota_exceeded');
        end if;
        if project_bytes + size_bytes > 900000000 or project_posts >= 10000 then
            return jsonb_build_object('status', 409, 'error', 'screenshot_storage_full');
        end if;
        insert into social_private.screenshots (
            owner_id, steam_app_id, state, visibility, media_type, size_bytes, notify_friends, upload_key,
            upload_fingerprint, purge_after
        ) values (
            actor, app_id, 'staging', requested_visibility, media_type, size_bytes,
            coalesce((command ->> 'notifyFriends')::boolean, false), idempotency_key, fingerprint,
            clock_timestamp() + interval '10 minutes'
        ) returning * into post;
        return jsonb_build_object('status', 201, 'id', post.id, 'mediaType', post.media_type);
    end if;

    if action = 'list' then
        with page as (
            select s as post, row_number() over (order by s.published_at desc, s.id desc) as position
            from social_private.screenshots s
            where s.steam_app_id = app_id and s.state = 'ready'
                and (cursor_time is null or (s.published_at, s.id) < (cursor_time, cursor_id))
                and social_private.can_view_screenshot(s, actor)
            order by s.published_at desc, s.id desc limit 41
        )
        select coalesce(jsonb_agg(social_private.screenshot_card(page.post, actor) order by page.position)
                filter (where page.position <= 40), '[]'::jsonb),
            case when count(*) > 40 then max(to_char((page.post).published_at at time zone 'UTC',
                'YYYY-MM-DD"T"HH24:MI:SS.US"Z"') || '|' || (page.post).id) filter (where page.position = 40) end
        into rows_json, next_before from page;
        return jsonb_build_object('status', 200, 'screenshots', rows_json, 'nextBefore', next_before);
    end if;

    if action = 'image' then
        select s.* into post from social_private.screenshots s
        where s.id = post_id and s.steam_app_id = app_id and s.state = 'ready'
            and social_private.can_view_screenshot(s, actor);
        if found then return jsonb_build_object('status', 200, 'id', post.id, 'mediaType', post.media_type); end if;
    elsif action = 'delete' then
        update social_private.screenshots s set state = 'deleting', purge_after = request_at
        where s.id = post_id and s.owner_id = actor and s.steam_app_id = app_id and s.published_at is not null
        returning s.* into post;
        if found then return jsonb_build_object('status', 200, 'id', post.id, 'mediaType', post.media_type); end if;
    elsif action = 'patch' then
        if not coalesce(requested_visibility in ('friends', 'public'), false) then
            return jsonb_build_object('status', 422);
        end if;
        update social_private.screenshots s set visibility = requested_visibility
        where s.id = post_id and s.owner_id = actor and s.steam_app_id = app_id and s.state = 'ready'
        returning s.* into post;
        if found then return jsonb_build_object('status', 200, 'screenshot', social_private.screenshot_card(post, actor)); end if;
    elsif action = 'publish' then
        update social_private.screenshots s set state = 'ready', published_at = clock_timestamp(), purge_after = null
        where s.id = post_id and s.owner_id = actor and s.steam_app_id = app_id
            and s.state = 'staging' and s.purge_after > request_at
            and exists (select 1 from storage.objects o where o.bucket_id = 'loosey-screenshots' and o.name = s.object_key
                and o.metadata ->> 'size' = s.size_bytes::text and o.metadata ->> 'mimetype' = s.media_type)
        returning s.* into post;
        if not found then
            select s.* into post from social_private.screenshots s
            where s.id = post_id and s.owner_id = actor and s.steam_app_id = app_id and s.state = 'ready';
        end if;
        if post.id is not null then
            return jsonb_build_object('status', 201, 'screenshot', social_private.screenshot_card(post, actor));
        end if;
    end if;
    return jsonb_build_object('status', 404, 'error', 'screenshot_not_found');
end;
$$;

revoke all on function social_private.screenshot_card(social_private.screenshots, uuid),
    social_private.can_view_screenshot(social_private.screenshots, uuid), public.loosey_screenshots_v1(jsonb)
    from public, anon, authenticated;
grant execute on function social_private.screenshot_card(social_private.screenshots, uuid),
    social_private.can_view_screenshot(social_private.screenshots, uuid), public.loosey_screenshots_v1(jsonb)
    to service_role;
