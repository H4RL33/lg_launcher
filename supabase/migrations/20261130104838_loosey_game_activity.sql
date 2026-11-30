create table social_private.game_activity_opt_out (
    account_id uuid primary key references social_private.accounts (id) on delete cascade
);

create table social_private.game_activity (
    account_id uuid not null references social_private.accounts (id) on delete cascade,
    steam_app_id integer not null check (steam_app_id > 0),
    added_at timestamptz,
    played_at timestamptz,
    first_played boolean not null default false,
    primary key (account_id, steam_app_id),
    check (added_at is not null or played_at is not null),
    check (not first_played or played_at is not null)
);

alter table social_private.game_activity_opt_out enable row level security;
alter table social_private.game_activity enable row level security;
revoke all on social_private.game_activity_opt_out, social_private.game_activity
    from public, anon, authenticated, service_role;
grant select, insert, delete on social_private.game_activity_opt_out to service_role;
grant select, insert, update, delete on social_private.game_activity to service_role;

create function social_private.game_activity_snapshot(actor uuid, app_id integer) returns jsonb
language sql security invoker set search_path = '' as $$
    with peers as (
        select id, higher_account as account_id, accepted_at
        from social_private.friendships where lower_account = actor and accepted_at is not null
        union all
        select id, lower_account, accepted_at
        from social_private.friendships where higher_account = actor and accepted_at is not null
    ), matching as (
        select p.id, p.accepted_at, a.username, a.avatar_pixels is not null as has_avatar,
            case when a.avatar_pixels is not null then a.revision end as avatar_revision,
            g.added_at, g.played_at, g.first_played
        from peers p
        join social_private.game_activity g on g.account_id = p.account_id and g.steam_app_id = app_id
        join social_private.accounts a on a.id = p.account_id
        where not exists (select from social_private.game_activity_opt_out o where o.account_id = a.id)
    ), feed as (
        select m.id, m.username, e.kind, e.occurred_at
        from matching m
        cross join lateral (values
            ('added', m.added_at), (case when m.first_played then 'first_played' else 'played' end, m.played_at)
        ) e(kind, occurred_at)
        where e.occurred_at >= m.accepted_at
        order by e.occurred_at desc, m.id, e.kind
        limit 16
    )
    select jsonb_build_object(
        'status', 200,
        'players', coalesce((
            select jsonb_agg(jsonb_build_object('id', id, 'username', username, 'hasAvatar', has_avatar,
                'avatarRevision', avatar_revision) order by lower(username), id)
            from matching where played_at is not null
        ), '[]'::jsonb),
        'activities', coalesce((
            select jsonb_agg(jsonb_build_object('friendId', id, 'username', username, 'kind', kind,
                'occurredAt', occurred_at) order by occurred_at desc, id, kind)
            from feed
        ), '[]'::jsonb)
    );
$$;

create function social_private.write_game_activity(actor uuid, command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    events jsonb := command -> 'events';
    sharing jsonb := command -> 'sharing';
    event jsonb;
    steam_id integer;
    kind text;
    occurred_at timestamptz;
begin
    if (sharing is not null and jsonb_typeof(sharing) <> 'boolean')
        or (sharing = 'false'::jsonb and events is not null)
        or (sharing is null and events is null) then
        return jsonb_build_object('status', 422);
    end if;
    if events is not null then
        if jsonb_typeof(events) <> 'array' then return jsonb_build_object('status', 422); end if;
        if jsonb_array_length(events) > 32
            or (jsonb_array_length(events) = 0 and sharing is null) then
            return jsonb_build_object('status', 422);
        end if;
        for event in select value from jsonb_array_elements(events) loop
            if jsonb_typeof(event) <> 'array' then return jsonb_build_object('status', 422); end if;
            if jsonb_array_length(event) <> 2 or jsonb_typeof(event -> 0) <> 'number'
                or not coalesce(event ->> 0 ~ '^[1-9][0-9]{0,9}$', false)
                or not coalesce(event ->> 1 in ('added', 'first_played', 'played'), false) then
                return jsonb_build_object('status', 422);
            end if;
            if (event ->> 0)::bigint > 2147483647 then return jsonb_build_object('status', 422); end if;
        end loop;
    end if;

    -- An opt-out and uploads from different sessions share this account lock.
    perform id from social_private.accounts where id = actor for update;
    if sharing = 'false'::jsonb then
        insert into social_private.game_activity_opt_out values (actor) on conflict do nothing;
        delete from social_private.game_activity where account_id = actor;
        return jsonb_build_object('status', 204);
    elsif sharing = 'true'::jsonb then
        delete from social_private.game_activity_opt_out where account_id = actor;
    elsif exists (select from social_private.game_activity_opt_out where account_id = actor) then
        return jsonb_build_object('status', 204);
    end if;
    if events is null then return jsonb_build_object('status', 204); end if;

    occurred_at := clock_timestamp();
    for event in select value from jsonb_array_elements(events) loop
        steam_id := (event ->> 0)::integer;
        kind := event ->> 1;
        if kind = 'added' then
            insert into social_private.game_activity as target (account_id, steam_app_id, added_at)
            values (actor, steam_id, occurred_at)
            on conflict (account_id, steam_app_id) do update
            set added_at = excluded.added_at where target.added_at is null;
        else
            insert into social_private.game_activity as target (account_id, steam_app_id, played_at, first_played)
            values (actor, steam_id, occurred_at, kind = 'first_played')
            on conflict (account_id, steam_app_id) do update
            set played_at = excluded.played_at, first_played = excluded.first_played
            where target.played_at is null;
        end if;
    end loop;
    return jsonb_build_object('status', 204);
end;
$$;

create function public.loosey_game_activity_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    device social_private.digest_hex := command ->> 'sessionDigest';
    actor uuid;
    retry_after integer;
    app_id text := command ->> 'steamAppId';
begin
    if command ->> 'source' is null or command ->> 'network' is null then
        return jsonb_build_object('status', 503);
    end if;
    begin
        retry_after := social_private.admit_friend_sync(command, request_at);
        if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;
        update social_private.sessions
        set valid_until = greatest(valid_until, least(expires_at, request_at + interval '1 hour'))
        where digest = device and valid_until > request_at
        returning account_id into actor;
        if not found then return jsonb_build_object('status', 401); end if;
        -- Closing sharing must be possible even after exhausting the per-account activity bucket.
        if command -> 'sharing' is distinct from 'false'::jsonb then
            retry_after := social_private.spend_bucket('game-activity:account', actor::text, 90, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        end if;
    exception when sqlstate 'LQ001' then
        return jsonb_build_object('status', 429, 'retryAfter', retry_after);
    end;

    if command ->> 'errorStatus' = '413' then return jsonb_build_object('status', 413); end if;
    if command ->> 'error' is not null or command ->> 'action' is distinct from 'game_activity' then
        return jsonb_build_object('status', 422);
    end if;
    if command ? 'steamAppId' then
        if jsonb_typeof(command -> 'steamAppId') <> 'number' or not coalesce(app_id ~ '^[1-9][0-9]{0,9}$', false)
            or command ? 'events' or command ? 'sharing' then
            return jsonb_build_object('status', 422);
        end if;
        if app_id::bigint > 2147483647 then return jsonb_build_object('status', 422); end if;
        return social_private.game_activity_snapshot(actor, app_id::integer);
    end if;
    return social_private.write_game_activity(actor, command);
end;
$$;

revoke all on function social_private.game_activity_snapshot(uuid, integer),
    social_private.write_game_activity(uuid, jsonb), public.loosey_game_activity_v1(jsonb)
    from public, anon, authenticated;
grant execute on function social_private.game_activity_snapshot(uuid, integer),
    social_private.write_game_activity(uuid, jsonb), public.loosey_game_activity_v1(jsonb)
    to service_role;
