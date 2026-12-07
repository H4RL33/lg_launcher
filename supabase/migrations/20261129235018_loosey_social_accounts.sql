create schema social_private;
revoke all on schema social_private from public, anon, authenticated;
grant usage on schema social_private to service_role;

create domain social_private.digest_hex as text
    check (value ~ '^[0-9a-f]{64}$');
revoke all on domain social_private.digest_hex from public, anon, authenticated;
grant usage on domain social_private.digest_hex to service_role;

create table social_private.accounts (
    id uuid primary key default gen_random_uuid(),
    friend_code text not null unique check (friend_code ~ '^L-[0-9a-f]{32}$'),
    username text not null default '' check (octet_length(username) <= 256),
    bio text not null default '' check (octet_length(bio) <= 4096),
    revision uuid not null default gen_random_uuid()
);

-- Pending and active UINs share the same uniqueness check.
create table social_private.credentials (
    key_version smallint not null default 1 check (key_version > 0),
    verifier social_private.digest_hex not null,
    account_id uuid unique references social_private.accounts (id) on delete cascade,
    enrollment_digest social_private.digest_hex,
    enrollment_expires_at timestamptz,
    primary key (key_version, verifier),
    check (
        (account_id is null and enrollment_digest is not null and enrollment_expires_at is not null)
        or (account_id is not null and enrollment_digest is null and enrollment_expires_at is null)
    )
);

create index credentials_pending_expiry on social_private.credentials (enrollment_expires_at)
    where account_id is null;

create table social_private.sessions (
    digest social_private.digest_hex primary key,
    account_id uuid not null references social_private.accounts (id) on delete cascade,
    expires_at timestamptz not null,
    valid_until timestamptz not null check (valid_until <= expires_at)
);

create index sessions_by_account on social_private.sessions (account_id, valid_until);
create index sessions_expiry on social_private.sessions (valid_until);

create table social_private.admission (
    scope text not null,
    scope_key text not null,
    expires_at timestamptz not null,
    used integer not null check (used > 0),
    primary key (scope, scope_key)
);

create index admission_expiry on social_private.admission (expires_at);

alter table social_private.accounts enable row level security;
alter table social_private.credentials enable row level security;
alter table social_private.sessions enable row level security;
alter table social_private.admission enable row level security;

revoke all on all tables in schema social_private from public, anon, authenticated, service_role;
grant select, insert, update on social_private.accounts to service_role;
grant select, insert, update, delete on social_private.credentials, social_private.sessions,
    social_private.admission to service_role;

create function social_private.spend_bucket(
    bucket_scope text, bucket_key text, attempt_limit integer, request_at timestamptz
) returns integer
language plpgsql security invoker set search_path = '' as $$
declare
    deadline timestamptz;
begin
    insert into social_private.admission as bucket (scope, scope_key, expires_at, used)
    values (bucket_scope, bucket_key, request_at + interval '15 minutes', 1)
    on conflict (scope, scope_key) do update
    set expires_at = case when bucket.expires_at <= request_at then excluded.expires_at else bucket.expires_at end,
        used = case when bucket.expires_at <= request_at then 1 else bucket.used + 1 end
    where bucket.expires_at <= request_at or bucket.used < attempt_limit
    returning bucket.expires_at into deadline;

    if found then
        return 0;
    end if;

    select bucket.expires_at into deadline
    from social_private.admission as bucket
    where bucket.scope = bucket_scope and bucket.scope_key = bucket_key;

    return greatest(1, ceil(extract(epoch from deadline - request_at))::integer);
end;
$$;

create function social_private.prune_expired() returns void
language sql security invoker set search_path = '' as $$
    with expired as (
        select key_version, verifier
        from social_private.credentials
        where account_id is null and enrollment_expires_at <= statement_timestamp()
        order by enrollment_expires_at
        limit 32 for update skip locked
    )
    delete from social_private.credentials as credential using expired
    where credential.key_version = expired.key_version and credential.verifier = expired.verifier;

    with expired as (
        select digest
        from social_private.sessions
        where valid_until <= statement_timestamp()
        order by valid_until
        limit 32 for update skip locked
    )
    delete from social_private.sessions as session using expired
    where session.digest = expired.digest;

    with expired as (
        select scope, scope_key
        from social_private.admission
        where expires_at <= statement_timestamp()
        order by expires_at
        limit 64 for update skip locked
    )
    delete from social_private.admission as bucket using expired
    where bucket.scope = expired.scope and bucket.scope_key = expired.scope_key;
$$;

create function social_private.admit(command jsonb, request_at timestamptz) returns integer
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    source_digest social_private.digest_hex := command ->> 'source';
    network_digest social_private.digest_hex := command ->> 'network';
    candidate_digest social_private.digest_hex := command ->> 'candidate';
    session_action boolean := action in ('get', 'patch', 'revoke');
    enrollment_action boolean := action in ('reserve', 'activate');
    global_scope text := case when session_action then 'session:global' else 'global' end;
    network_scope text := case when session_action then 'session:network' else 'network' end;
    source_scope text := case when session_action then 'session:source' else 'source' end;
    global_limit integer := case when session_action then 1500 else 500 end;
    network_limit integer := case when session_action then 240 else 60 end;
    source_limit integer := case when session_action then 120 else 10 end;
    retry_after integer;
begin
    -- Already throttled sources and networks can return without taking the global row lock.
    select ceil(extract(epoch from max(expires_at) - request_at))::integer into retry_after
    from social_private.admission
    where expires_at > request_at and (
        (scope = network_scope and scope_key = network_digest and used >= network_limit)
        or (scope = source_scope and scope_key = source_digest and used >= source_limit)
        or (enrollment_action and scope = action || ':source' and scope_key = source_digest and used >= 5)
    );
    if retry_after is not null then
        return retry_after;
    end if;

    -- Roll back earlier charges if a narrower source or network rejects the request.
    -- Keep broad-to-narrow lock ordering and never allocate a candidate before coarse admission.
    begin
        retry_after := social_private.spend_bucket(global_scope, '', global_limit, request_at);
        if retry_after > 0 then
            return retry_after;
        end if;

        if enrollment_action then
            retry_after := social_private.spend_bucket(action || ':global', '', 100, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        end if;

        retry_after := social_private.spend_bucket(network_scope, network_digest, network_limit, request_at);
        if retry_after > 0 then raise sqlstate 'LQ001'; end if;

        retry_after := social_private.spend_bucket(source_scope, source_digest, source_limit, request_at);
        if retry_after > 0 then raise sqlstate 'LQ001'; end if;

        if enrollment_action then
            retry_after := social_private.spend_bucket(action || ':source', source_digest, 5, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        end if;
    exception when sqlstate 'LQ001' then
        return retry_after;
    end;

    -- Candidate rejections still consume coarse budget, which bounds repeated blocked guesses.
    if not session_action and candidate_digest is not null then
        return social_private.spend_bucket('candidate', candidate_digest, 5, request_at);
    end if;

    return 0;
end;
$$;

create function social_private.issue_session(
    owner_id uuid, session_digest social_private.digest_hex, request_at timestamptz, success_status integer
) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    absolute_expiry timestamptz := request_at + interval '24 hours';
    first_expiry timestamptz;
    active_count bigint;
begin
    -- Serialize session issuance for the same account without touching its other sessions.
    perform 1 from social_private.accounts where id = owner_id for update;
    select count(*), min(valid_until) into active_count, first_expiry
    from social_private.sessions
    where account_id = owner_id and valid_until > request_at;

    if active_count >= 8 then
        return jsonb_build_object('status', 429, 'error', 'rate_limited', 'retryAfter',
            greatest(1, ceil(extract(epoch from first_expiry - request_at))::integer));
    end if;

    insert into social_private.sessions (digest, account_id, expires_at, valid_until)
    values (session_digest, owner_id, absolute_expiry, request_at + interval '1 hour');

    return jsonb_build_object('status', success_status, 'expiresAt', absolute_expiry);
end;
$$;

create function social_private.profile_result(account social_private.accounts) returns jsonb
language sql security invoker set search_path = '' as $$
    select jsonb_build_object('status', 200, 'revision', (account).revision, 'profile',
        jsonb_build_object('username', (account).username, 'bio', (account).bio,
            'friendCode', (account).friend_code, 'hasAvatar', false));
$$;

create function social_private.enroll_or_sign_in(command jsonb, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    verifier_digest social_private.digest_hex := command ->> 'verifier';
    presented_enrollment_digest social_private.digest_hex := command ->> 'enrollmentDigest';
    session_digest social_private.digest_hex := command ->> 'sessionDigest';
    request_error text := command ->> 'error';
    reservation_expiry timestamptz := request_at + interval '10 minutes';
    owner_id uuid;
begin
    perform social_private.prune_expired();

    if request_error = 'body_too_large' then
        return jsonb_build_object('status', 413, 'error', request_error);
    end if;

    if action = 'reserve' then
        if request_error is not null or verifier_digest is null or presented_enrollment_digest is null then
            return jsonb_build_object('status', 422, 'error', 'invalid_registration');
        end if;

        insert into social_private.credentials (verifier, enrollment_digest, enrollment_expires_at)
        values (verifier_digest, presented_enrollment_digest, reservation_expiry)
        on conflict (key_version, verifier) do nothing;

        if not found then
            return jsonb_build_object('status', 409, 'error', 'collision');
        end if;

        return jsonb_build_object('status', 201, 'expiresAt', reservation_expiry);
    end if;

    if request_error is not null or verifier_digest is null or session_digest is null then
        return jsonb_build_object('status', 401, 'error', 'invalid_credentials');
    end if;

    if action = 'signin' then
        select account_id into owner_id
        from social_private.credentials as credential
        where credential.key_version = 1 and credential.verifier = verifier_digest;

        if owner_id is null then
            return jsonb_build_object('status', 401, 'error', 'invalid_credentials');
        end if;

        return social_private.issue_session(owner_id, session_digest, request_at, 200);
    end if;

    perform 1 from social_private.credentials as credential
    where credential.key_version = 1 and credential.verifier = verifier_digest
        and credential.enrollment_digest = presented_enrollment_digest
        and credential.enrollment_expires_at > request_at and credential.account_id is null
    for update;

    if not found then
        return jsonb_build_object('status', 401, 'error', 'invalid_credentials');
    end if;

    -- A generated code or session digest collision must preserve the pending offer.
    begin
        insert into social_private.accounts (friend_code)
        values (command ->> 'friendCode')
        returning id into owner_id;

        update social_private.credentials as credential
        set account_id = owner_id, enrollment_digest = null, enrollment_expires_at = null
        where credential.key_version = 1 and credential.verifier = verifier_digest;

        return social_private.issue_session(owner_id, session_digest, request_at, 201);
    exception when unique_violation then
        return jsonb_build_object('status', 503, 'error', 'unavailable');
    end;
end;
$$;

create function social_private.handle_session(command jsonb, request_at timestamptz) returns jsonb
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
        return social_private.profile_result(owner);
    end if;

    select * into strict owner from social_private.accounts where id = owner_id for update;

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
    if (next_username, next_bio) is distinct from (owner.username, owner.bio) then
        update social_private.accounts
        set username = next_username, bio = next_bio, revision = gen_random_uuid()
        where id = owner_id
        returning * into owner;
    end if;

    return social_private.profile_result(owner);
end;
$$;

create function public.loosey_social_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    request_at timestamptz := statement_timestamp();
    retry_after integer;
begin
    if action is null or action not in ('reserve', 'activate', 'signin', 'get', 'patch', 'revoke') then
        return jsonb_build_object('status', 422, 'error', 'invalid_request');
    end if;

    if command ->> 'source' is null or command ->> 'network' is null then
        return jsonb_build_object('status', 503, 'error', 'unavailable');
    end if;

    retry_after := social_private.admit(command, request_at);
    if retry_after > 0 then
        return jsonb_build_object('status', 429, 'error', 'rate_limited', 'retryAfter', retry_after);
    end if;

    if action in ('reserve', 'activate', 'signin') then
        return social_private.enroll_or_sign_in(command, request_at);
    end if;

    return social_private.handle_session(command, request_at);
end;
$$;

revoke all on all functions in schema social_private from public, anon, authenticated;
grant execute on all functions in schema social_private to service_role;
revoke all on function public.loosey_social_v1(jsonb) from public, anon, authenticated;
grant execute on function public.loosey_social_v1(jsonb) to service_role;
