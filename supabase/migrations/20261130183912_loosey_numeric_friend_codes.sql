-- Keep the original code as an alias for existing clients and previously shared codes.
create sequence social_private.friend_code_number minvalue 0 maxvalue 899999999 start 0 no cycle;
revoke all on sequence social_private.friend_code_number from public, anon, authenticated;
grant usage on sequence social_private.friend_code_number to service_role;

-- The multiplier is coprime to 900,000,000. This permutes the sequence across
-- the nine-digit space without collisions or consecutive public codes.
alter table social_private.accounts add column numeric_friend_code text not null
    default ((100000000 + (nextval('social_private.friend_code_number'::regclass) * 174162587 + 412731209) % 900000000)::text)
    unique check (numeric_friend_code ~ '^[0-9]{9}$');

create or replace function social_private.profile_result(account social_private.accounts) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_build_object('status', 200, 'revision', (account).revision,
        'profile', jsonb_build_object('username', (account).username, 'bio', (account).bio,
            'friendCode', (account).friend_code, 'numericFriendCode', (account).numeric_friend_code,
            'hasAvatar', (account).avatar_pixels is not null));
$$;

create or replace function social_private.friend_snapshot(actor uuid, request_at timestamptz) returns jsonb
language sql stable security invoker set search_path = '' as $$
    with connections as materialized (
        select f.id, f.requested_by, f.requested_at, f.accepted_at, f.request_notifications,
            a.id as peer_id, a.username, a.friend_code, a.numeric_friend_code,
            a.avatar_pixels is not null as has_avatar, a.revision
        from social_private.friendships f
        join social_private.accounts a on a.id = case when f.lower_account = actor then f.higher_account else f.lower_account end
        where actor in (f.lower_account, f.higher_account)
    )
    select jsonb_build_object(
        'status', 200,
        'friends', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', c.id, 'username', c.username, 'friendCode', c.friend_code, 'numericFriendCode', c.numeric_friend_code,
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
                'id', c.id, 'username', c.username, 'friendCode', c.friend_code, 'numericFriendCode', c.numeric_friend_code, 'hasAvatar', c.has_avatar,
                'avatarRevision', case when c.has_avatar then c.revision end
            ) order by c.requested_at, c.id)
            from connections c where c.accepted_at is null and c.requested_by <> actor
        ), '[]'::jsonb),
        'outgoing', coalesce((
            select jsonb_agg(jsonb_build_object(
                'id', c.id, 'username', c.username, 'friendCode', c.friend_code, 'numericFriendCode', c.numeric_friend_code, 'hasAvatar', c.has_avatar,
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

create or replace function public.loosey_friends_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    action text := command ->> 'action';
    device social_private.digest_hex := command ->> 'sessionDigest';
    actor uuid;
    retry_after integer;
    avatar bytea;
    requested_code text := command ->> 'friendCode';
    legacy_code text;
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
        if action = 'request' and not coalesce(requested_code ~ '^(L-[a-f0-9]{32}|[0-9]{9})$', false) then
            return jsonb_build_object('status', 422);
        end if;
        retry_after := social_private.spend_bucket(
            case when action = 'request' then 'friends:request' else 'friends:change' end,
            actor::text, case when action = 'request' then 15 else 64 end, request_at
        );
        if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;
        if action = 'request' and requested_code ~ '^[0-9]{9}$' then
            -- Resolve the alias only after authentication and the per-account request limit.
            select a.friend_code into legacy_code from social_private.accounts a
            where a.numeric_friend_code = requested_code;
            if not found then return jsonb_build_object('status', 404); end if;
            command := jsonb_set(command, '{friendCode}', to_jsonb(legacy_code));
        end if;
        return social_private.change_friendship(actor, command);
    end if;

    return jsonb_build_object('status', 422);
end;
$$;
