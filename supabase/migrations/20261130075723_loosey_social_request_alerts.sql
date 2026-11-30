-- Existing relationships should not trigger a notice on deployment.
alter table social_private.friendships add column request_notifications boolean not null default false;
alter table social_private.friendships alter column request_notifications set default true;

create or replace function social_private.friend_snapshot(actor uuid, request_at timestamptz) returns jsonb
language sql stable security invoker set search_path = '' as $$
    with connections as materialized (
        select f.id, f.requested_by, f.requested_at, f.accepted_at, f.request_notifications,
            a.id as peer_id, a.username, a.friend_code,
            a.avatar_pixels is not null as has_avatar, a.revision
        from social_private.friendships f
        join social_private.accounts a on a.id = case when f.lower_account = actor then f.higher_account else f.lower_account end
        where actor in (f.lower_account, f.higher_account)
    )
    select jsonb_build_object(
        'status', 200,
        'friends', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', c.id, 'username', c.username, 'friendCode', c.friend_code,
                'status', coalesce(p.status, 'offline'), 'game', p.game, 'hasAvatar', c.has_avatar,
                'avatarRevision', case when c.has_avatar then c.revision end
            ) order by lower(c.username), c.id)
            from connections c
            left join lateral (
                select p.status, p.game
                from social_private.sessions s
                join social_private.friend_presence p on p.session_digest = s.digest
                where s.account_id = c.peer_id and s.valid_until > request_at
                    and p.seen_at > request_at - interval '90 seconds'
                order by p.seen_at desc, p.session_digest
                limit 1
            ) p on true
            where c.accepted_at is not null
        ), '[]'::jsonb),
        'incoming', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', c.id, 'username', c.username, 'friendCode', c.friend_code, 'hasAvatar', c.has_avatar,
                'avatarRevision', case when c.has_avatar then c.revision end
            ) order by c.requested_at, c.id)
            from connections c where c.accepted_at is null and c.requested_by <> actor
        ), '[]'::jsonb),
        'outgoing', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', c.id, 'username', c.username, 'friendCode', c.friend_code, 'hasAvatar', c.has_avatar,
                'avatarRevision', case when c.has_avatar then c.revision end
            ) order by c.requested_at, c.id)
            from connections c where c.accepted_at is null and c.requested_by = actor
        ), '[]'::jsonb),
        'events', coalesce((
            select jsonb_agg(jsonb_build_object('id', e.id, 'friendId', e.friend_id, 'username', e.username, 'game', e.game)
                order by e.started_at, e.id)
            from (
                select e.id, c.id as friend_id, c.username, e.game, e.started_at
                from connections c
                join social_private.sessions s on s.account_id = c.peer_id and s.valid_until > request_at
                join social_private.friend_presence p on p.session_digest = s.digest
                join social_private.friend_game_starts e on e.session_digest = s.digest
                where c.accepted_at <= e.started_at
                    and e.started_at > request_at - interval '2 minutes' and e.game is not null
                    and p.seen_at > request_at - interval '90 seconds'
                order by e.started_at desc, e.id
                limit 64
            ) e
        ), '[]'::jsonb),
        'requestEvents', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', c.id, 'kind', case when c.accepted_at is null then 'incoming' else 'accepted' end,
                'username', c.username
            ) order by coalesce(c.accepted_at, c.requested_at) desc, c.id)
            from connections c
            where c.request_notifications
                and ((c.accepted_at is null and c.requested_by <> actor)
                    or (c.accepted_at is not null and c.requested_by = actor))
                and coalesce(c.accepted_at, c.requested_at) > request_at - interval '7 days'
        ), '[]'::jsonb)
    );
$$;

create or replace function social_private.change_friendship(actor uuid, command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    connection_id uuid := (command ->> 'id')::uuid;
    low_id uuid;
    high_id uuid;
    peer uuid;
    connection social_private.friendships;
begin
    if action = 'request' then
        select id into peer from social_private.accounts where friend_code = command ->> 'friendCode';
        if peer is null then return jsonb_build_object('status', 404); end if;
        if peer = actor then return jsonb_build_object('status', 422); end if;
        low_id := least(actor, peer);
        high_id := greatest(actor, peer);
    else
        select f.lower_account, f.higher_account into low_id, high_id
        from social_private.friendships f where f.id = connection_id and actor in (f.lower_account, f.higher_account);
        if not found then
            return jsonb_build_object('status', case when action = 'remove' then 204 else 404 end);
        end if;
    end if;

    -- Serialize mutations of either account's roster and keep a fixed lock order.
    perform id from social_private.accounts where id in (low_id, high_id) order by id for update;
    select * into connection from social_private.friendships f
    where f.lower_account = low_id and f.higher_account = high_id
        and (action = 'request' or f.id = connection_id);

    if action = 'remove' then
        delete from social_private.friendships where id = connection.id;
        return jsonb_build_object('status', 204);
    end if;

    if action = 'request' then
        if connection.id is not null then return jsonb_build_object('status', 204); end if;
    elsif connection.id is null or connection.requested_by = actor then
        return jsonb_build_object('status', 404);
    elsif connection.accepted_at is not null then
        return jsonb_build_object('status', 204);
    end if;

    -- Count inbound and outbound pending requests together to bound each roster.
    if exists (
        select a.id
        from (values (low_id), (high_id)) a(id)
        join social_private.friendships f on a.id in (f.lower_account, f.higher_account)
        where (f.accepted_at is null) = (action = 'request')
        group by a.id
        having count(*) >= case when action = 'request' then 32 else 64 end
    ) then return jsonb_build_object('status', 409); end if;

    if action = 'request' then
        insert into social_private.friendships (lower_account, higher_account, requested_by, requested_at)
        values (low_id, high_id, actor, clock_timestamp());
    else
        update social_private.friendships
        set accepted_at = clock_timestamp(), request_notifications = true
        where id = connection.id;
    end if;
    return jsonb_build_object('status', 204);
end;
$$;

create or replace function public.loosey_friends_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    action text := command ->> 'action';
    device social_private.digest_hex := command ->> 'sessionDigest';
    actor uuid;
    retry_after integer;
    avatar bytea;
    uuid_pattern constant text := '^[a-f0-9]{8}-([a-f0-9]{4}-){3}[a-f0-9]{12}$';
begin
    if command ->> 'source' is null or command ->> 'network' is null then
        return jsonb_build_object('status', 503);
    end if;
    begin
        retry_after := case when action = 'sync' then social_private.admit_friend_sync(command, request_at)
            else social_private.admit(command || '{"action":"get"}'::jsonb, request_at) end;
        if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;

        update social_private.sessions
        set valid_until = greatest(valid_until, least(expires_at, request_at + interval '1 hour'))
        where digest = device and valid_until > request_at
        returning account_id into actor;
        if not found then return jsonb_build_object('status', 401); end if;

        if action = 'sync' then
            retry_after := social_private.spend_bucket('friends:sync:account', actor::text, 150, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        end if;
    exception when sqlstate 'LQ001' then
        -- A capped account must not spend shared capacity on subsequent sync attempts.
        return jsonb_build_object('status', 429, 'retryAfter', retry_after);
    end;

    if command ->> 'errorStatus' = '413' then return jsonb_build_object('status', 413); end if;
    if command ->> 'error' is not null then return jsonb_build_object('status', 422); end if;

    if action in ('accept', 'remove', 'avatar') and not coalesce(command ->> 'id' ~ uuid_pattern, false) then
        return jsonb_build_object('status', 422);
    end if;
    if action = 'avatar' then
        select a.avatar_pixels into avatar from social_private.friendships f
        join social_private.accounts a on a.id = case when f.lower_account = actor then f.higher_account else f.lower_account end
        where f.id = (command ->> 'id')::uuid and actor in (f.lower_account, f.higher_account);
        if avatar is null then return jsonb_build_object('status', 404); end if;
        return jsonb_build_object('status', 200, 'avatar', replace(encode(avatar, 'base64'), E'\n', ''));
    end if;

    if action = 'sync' then
        if command ->> 'status' = 'playing' then
            if not coalesce(command ->> 'activityId' ~ uuid_pattern, false)
                or not coalesce(octet_length(command ->> 'game') between 1 and 256, false) then
                return jsonb_build_object('status', 422);
            end if;
        elsif not coalesce(command ->> 'status' in ('online', 'away', 'offline'), false)
            or command ->> 'game' is not null or command ->> 'activityId' is not null then
            return jsonb_build_object('status', 422);
        end if;
        return social_private.sync_friend_presence(actor, device, command, request_at);
    end if;

    if action in ('request', 'accept', 'remove') then
        if action = 'request' and not coalesce(command ->> 'friendCode' ~ '^L-[a-f0-9]{32}$', false) then
            return jsonb_build_object('status', 422);
        end if;
        retry_after := social_private.spend_bucket(
            case when action = 'request' then 'friends:request' else 'friends:change' end,
            actor::text, case when action = 'request' then 15 else 64 end, request_at
        );
        if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;
        return social_private.change_friendship(actor, command);
    end if;

    return jsonb_build_object('status', 422);
end;
$$;
