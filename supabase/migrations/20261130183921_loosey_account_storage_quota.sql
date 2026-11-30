-- Protect the backfill from writes until the accounting triggers replace it.
lock table social_private.accounts, social_private.screenshots in share row exclusive mode;

alter table social_private.accounts
    add column storage_used_bytes bigint not null default 0 check (storage_used_bytes >= 0);

create function social_private.account_storage_limit() returns bigint
language sql immutable security invoker set search_path = '' as $$
    select 1000000000::bigint;
$$;

create function social_private.profile_storage_bytes(profile social_private.accounts) returns bigint
language sql immutable security invoker set search_path = '' as $$
    select octet_length(convert_to((profile).username, 'UTF8'))::bigint
        + octet_length(convert_to((profile).bio, 'UTF8'))
        + coalesce(octet_length((profile).avatar_pixels), 0);
$$;

update social_private.accounts a set storage_used_bytes = social_private.profile_storage_bytes(a) + coalesce((
    select sum(s.size_bytes) from social_private.screenshots s where s.owner_id = a.id
), 0);

create function social_private.checked_storage_bytes(current_bytes bigint, byte_delta bigint) returns bigint
language plpgsql immutable security invoker set search_path = '' as $$
begin
    if byte_delta > 0 and current_bytes + byte_delta > social_private.account_storage_limit() then
        raise sqlstate 'LQ002' using message = 'Account storage quota exceeded';
    end if;
    return current_bytes + byte_delta;
end;
$$;

-- Future content writers can apply their stored byte delta in the same transaction as the content write.
-- The update locks just this account and evaluates the delta against the latest committed total.
create function social_private.adjust_account_storage(owner_id uuid, byte_delta bigint) returns void
language sql security invoker set search_path = '' as $$
    update social_private.accounts a
    set storage_used_bytes = social_private.checked_storage_bytes(a.storage_used_bytes, byte_delta)
    where a.id = owner_id and byte_delta <> 0;
$$;

create function social_private.account_profile_storage() returns trigger
language plpgsql security invoker set search_path = '' as $$
declare
    previous_profile_size bigint := 0;
    current_bytes bigint := 0;
begin
    if tg_op = 'UPDATE' then
        previous_profile_size := social_private.profile_storage_bytes(old);
        current_bytes := old.storage_used_bytes;
    end if;
    new.storage_used_bytes := social_private.checked_storage_bytes(
        current_bytes, social_private.profile_storage_bytes(new) - previous_profile_size
    );
    return new;
end;
$$;

create trigger account_profile_storage before insert or update of username, bio, avatar_pixels
on social_private.accounts for each row execute function social_private.account_profile_storage();

create function social_private.screenshot_storage() returns trigger
language plpgsql security invoker set search_path = '' as $$
begin
    if tg_op = 'INSERT' then
        perform social_private.adjust_account_storage(new.owner_id, new.size_bytes);
    elsif tg_op = 'DELETE' then
        perform social_private.adjust_account_storage(old.owner_id, -old.size_bytes);
    else
        if old.owner_id <> new.owner_id then raise exception 'Screenshot ownership is immutable'; end if;
        perform social_private.adjust_account_storage(new.owner_id, new.size_bytes - old.size_bytes);
    end if;
    return null;
end;
$$;

create trigger screenshot_storage after insert or update of owner_id, size_bytes or delete
on social_private.screenshots for each row execute function social_private.screenshot_storage();

revoke all on function social_private.account_storage_limit(),
    social_private.profile_storage_bytes(social_private.accounts), social_private.checked_storage_bytes(bigint, bigint),
    social_private.adjust_account_storage(uuid, bigint), social_private.account_profile_storage(),
    social_private.screenshot_storage() from public, anon, authenticated;
grant execute on function social_private.account_storage_limit(),
    social_private.profile_storage_bytes(social_private.accounts), social_private.checked_storage_bytes(bigint, bigint),
    social_private.adjust_account_storage(uuid, bigint), social_private.account_profile_storage(),
    social_private.screenshot_storage() to service_role;

create or replace function social_private.handle_session(command jsonb, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    session_digest social_private.digest_hex := command ->> 'sessionDigest';
    supplied_revision text := command ->> 'revision';
    request_error text := command ->> 'error';
    owner social_private.accounts;
    owner_id uuid;
    next_username text;
    next_bio text;
    next_avatar bytea;
    encoded_avatar text;
begin
    if action = 'revoke' then
        delete from social_private.sessions where digest = session_digest;
        return jsonb_build_object('status', 204);
    end if;

    update social_private.sessions
    set valid_until = greatest(valid_until, least(expires_at, request_at + interval '1 hour'))
    where digest = session_digest and valid_until > request_at
    returning account_id into owner_id;

    if not found then
        return jsonb_build_object('status', 401, 'error', 'invalid_session');
    end if;

    if action = 'get' then
        select * into strict owner from social_private.accounts where id = owner_id;
        if command -> 'includeStorage' = 'true'::jsonb then
            return jsonb_build_object('status', 200, 'usedBytes', owner.storage_used_bytes,
                'limitBytes', social_private.account_storage_limit());
        end if;
        if command -> 'includeAvatar' = 'true'::jsonb then
            if owner.avatar_pixels is null then
                return jsonb_build_object('status', 404, 'error', 'avatar_not_found');
            end if;

            return jsonb_build_object('status', 200, 'avatar',
                replace(encode(owner.avatar_pixels, 'base64'), chr(10), ''));
        end if;

        return social_private.profile_result(owner);
    end if;

    select * into strict owner from social_private.accounts where id = owner_id for no key update;

    if request_error = 'precondition_required' or (supplied_revision is null and request_error is null) then
        return jsonb_build_object('status', 428, 'error', 'precondition_required');
    end if;

    if supplied_revision is distinct from owner.revision::text then
        return jsonb_build_object('status', 412, 'error', 'revision_conflict');
    end if;

    if request_error = 'body_too_large' then
        return jsonb_build_object('status', 413, 'error', request_error);
    end if;

    if request_error is not null then
        return jsonb_build_object('status', 422, 'error', 'invalid_profile');
    end if;

    next_username := coalesce(command ->> 'username', owner.username);
    next_bio := coalesce(command ->> 'bio', owner.bio);
    next_avatar := owner.avatar_pixels;
    if command ? 'avatar' then
        if command -> 'avatar' = 'null'::jsonb then
            next_avatar := null;
        else
            encoded_avatar := command ->> 'avatar';
            if jsonb_typeof(command -> 'avatar') <> 'string' or length(encoded_avatar) <> 87384 or
                encoded_avatar !~ '^[A-Za-z0-9+/]+[AQgw]==$' then
                return jsonb_build_object('status', 422, 'error', 'invalid_profile');
            end if;
            next_avatar := decode(encoded_avatar, 'base64');
        end if;
    end if;

    if (next_username, next_bio, next_avatar) is distinct from (owner.username, owner.bio, owner.avatar_pixels) then
        begin
            update social_private.accounts
            set username = next_username, bio = next_bio, avatar_pixels = next_avatar, revision = gen_random_uuid()
            where id = owner_id
            returning * into owner;
        exception when sqlstate 'LQ002' then
            return jsonb_build_object('status', 409, 'error', 'storage_quota_exceeded');
        end;
    end if;

    return social_private.profile_result(owner);
end;
$$;

create or replace function public.loosey_screenshots_v1(command jsonb) returns jsonb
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
        -- Batch cleanup takes account locks in the same order as other multi-account mutations.
        perform a.id from social_private.accounts a
        where a.id in (select s.owner_id from social_private.screenshots s
            where s.state = 'deleting' and s.id = any(purge_ids))
        order by a.id for no key update;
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
        -- Serialize idempotency lookup and reservation on this account only.
        perform id from social_private.accounts where id = actor for no key update;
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
        begin
            insert into social_private.screenshots (
                owner_id, steam_app_id, state, visibility, media_type, size_bytes, notify_friends, upload_key,
                upload_fingerprint, purge_after
            ) values (
                actor, app_id, 'staging', requested_visibility, media_type, size_bytes,
                coalesce((command ->> 'notifyFriends')::boolean, false), idempotency_key, fingerprint,
                clock_timestamp() + interval '10 minutes'
            ) returning * into post;
        exception when sqlstate 'LQ002' then
            return jsonb_build_object('status', 409, 'error', 'storage_quota_exceeded');
        end;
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
