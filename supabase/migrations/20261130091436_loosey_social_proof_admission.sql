create table social_private.proof_nonces (
    nonce bytea primary key check (octet_length(nonce) = 16),
    expires_at timestamptz not null
);
create index proof_nonces_expiry on social_private.proof_nonces (expires_at);

alter table social_private.proof_nonces enable row level security;
revoke all on social_private.proof_nonces from public, anon, authenticated, service_role;
grant select, insert, delete, update (expires_at) on social_private.proof_nonces to service_role;

alter table social_private.credentials add column proof_backed boolean not null default false,
    add check (not proof_backed or account_id is null);

create or replace function social_private.prune_expired() returns void
language sql security invoker set search_path = '' as $$
    with expired as (
        select key_version, verifier from social_private.credentials
        where account_id is null and enrollment_expires_at <= statement_timestamp()
        order by enrollment_expires_at limit 32 for update skip locked
    )
    delete from social_private.credentials as credential using expired
    where credential.key_version = expired.key_version and credential.verifier = expired.verifier;

    with expired as (
        select digest from social_private.sessions
        where valid_until <= statement_timestamp()
        order by valid_until limit 32 for update skip locked
    )
    delete from social_private.sessions as session using expired where session.digest = expired.digest;

    -- Challenge issuance and verification add independent source and network buckets.
    with expired as (
        select scope, scope_key from social_private.admission
        where expires_at <= statement_timestamp()
        order by expires_at limit 512 for update skip locked
    )
    delete from social_private.admission as bucket using expired
    where bucket.scope = expired.scope and bucket.scope_key = expired.scope_key;

    with expired as (
        select nonce from social_private.proof_nonces
        where expires_at <= statement_timestamp()
        order by expires_at limit 128 for update skip locked
    )
    delete from social_private.proof_nonces as proof using expired where proof.nonce = expired.nonce;

    with expired as (
        select session_digest from social_private.friend_presence
        where seen_at <= statement_timestamp() - interval '90 seconds'
        order by seen_at limit 64 for update skip locked
    )
    delete from social_private.friend_presence p using expired e where p.session_digest = e.session_digest;

    with expired as (
        select id from social_private.friend_game_starts
        where game is not null and started_at <= statement_timestamp() - interval '2 minutes'
        order by started_at limit 128 for update skip locked
    )
    update social_private.friend_game_starts s set game = null, session_digest = null
    from expired e where s.id = e.id;

    with expired as (
        select id from social_private.friend_game_starts
        where started_at <= statement_timestamp() - interval '24 hours'
        order by started_at limit 128 for update skip locked
    )
    delete from social_private.friend_game_starts s using expired e where s.id = e.id;
$$;

-- Only the server-only RPC calls this after the Edge Function verifies the signature and work.
create function social_private.consume_proof(command jsonb, request_at timestamptz) returns boolean
language plpgsql security invoker set search_path = '' as $$
declare
    proof_nonce text := command ->> 'proofNonce';
    proof_expiry timestamptz;
begin
    if not coalesce(
        jsonb_typeof(command -> 'proofNonce') = 'string' and proof_nonce ~ '^[0-9a-f]{32}$'
        and jsonb_typeof(command -> 'proofExpiresAt') = 'string'
        and command ->> 'proofExpiresAt' ~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}([.][0-9]{1,6})?Z$',
        false
    ) then
        return false;
    end if;

    begin
        proof_expiry := (command ->> 'proofExpiresAt')::timestamptz;
    exception when invalid_datetime_format or datetime_field_overflow or invalid_time_zone_displacement_value then
        return false;
    end;

    if proof_expiry <= clock_timestamp() or proof_expiry > request_at + interval '125 seconds' then
        return false;
    end if;

    insert into social_private.proof_nonces (nonce, expires_at)
    values (decode(proof_nonce, 'hex'), proof_expiry)
    on conflict (nonce) do nothing;

    -- Insertion can wait on a competing transaction. Recheck expiry after that wait.
    return found and proof_expiry > clock_timestamp();
end;
$$;

create function social_private.admit(command jsonb, request_at timestamptz, proof_backed boolean) returns integer
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    source_digest social_private.digest_hex := command ->> 'source';
    network_digest social_private.digest_hex := command ->> 'network';
    candidate_digest social_private.digest_hex := command ->> 'candidate';
    session_action boolean := action in ('get', 'patch', 'revoke');
    proof_action boolean := action in ('challenge', 'verify_proof');
    enrollment_action boolean := action in ('reserve', 'activate');
    global_scope text := case
        when proof_action then 'proof:' || action || ':global'
        when session_action then 'session:global'
        else 'global' end;
    network_scope text := case
        when proof_action then 'proof:' || action || ':network'
        when session_action then 'session:network'
        when proof_backed then 'proof:network'
        else 'network' end;
    source_scope text := case
        when proof_action then 'proof:' || action || ':source'
        when session_action then 'session:source'
        when proof_backed then 'proof:source'
        else 'source' end;
    enrollment_source_scope text := case when proof_backed then 'proof:' else '' end || action || ':source';
    global_limit integer := case when proof_action then 1000 when session_action then 1500 else 500 end;
    network_limit integer := case
        when proof_action then 360 when session_action then 240 when proof_backed then 180 else 60 end;
    source_limit integer := case
        when proof_action then 80 when session_action then 120 when proof_backed then 40 else 10 end;
    enrollment_source_limit integer := case when proof_backed then 20 else 5 end;
    retry_after integer;
begin
    -- Already throttled sources and networks can return without taking the global row lock.
    select ceil(extract(epoch from max(expires_at) - request_at))::integer into retry_after
    from social_private.admission
    where expires_at > request_at and (
        (scope = network_scope and scope_key = network_digest and used >= network_limit)
        or (scope = source_scope and scope_key = source_digest and used >= source_limit)
        or (enrollment_action and scope = enrollment_source_scope and scope_key = source_digest
            and used >= enrollment_source_limit)
    );
    if retry_after is not null then
        return retry_after;
    end if;

    -- Keep broad-to-narrow lock ordering and roll back charges on a narrower rejection.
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
            retry_after := social_private.spend_bucket(enrollment_source_scope, source_digest, enrollment_source_limit, request_at);
            if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        end if;
    exception when sqlstate 'LQ001' then
        return retry_after;
    end;

    -- Candidate rejections still consume coarse budget, which bounds repeated blocked guesses.
    if not session_action and not proof_action and candidate_digest is not null then
        return social_private.spend_bucket('candidate', candidate_digest, 5, request_at);
    end if;

    return 0;
end;
$$;

create or replace function social_private.admit(command jsonb, request_at timestamptz) returns integer
language sql security invoker set search_path = '' as $$
    select social_private.admit(command, request_at, false);
$$;

create function social_private.enroll_or_sign_in(
    command jsonb, request_at timestamptz, proof_backed boolean
) returns jsonb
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

        insert into social_private.credentials (verifier, enrollment_digest, enrollment_expires_at, proof_backed)
        values (verifier_digest, presented_enrollment_digest, reservation_expiry, proof_backed)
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

        begin
            return social_private.issue_session(owner_id, session_digest, request_at, 200);
        exception when unique_violation then
            return jsonb_build_object('status', 503, 'error', 'unavailable');
        end;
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
        set account_id = owner_id, enrollment_digest = null, enrollment_expires_at = null, proof_backed = false
        where credential.key_version = 1 and credential.verifier = verifier_digest;

        return social_private.issue_session(owner_id, session_digest, request_at, 201);
    exception when unique_violation then
        return jsonb_build_object('status', 503, 'error', 'unavailable');
    end;
end;
$$;

create or replace function public.loosey_social_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    request_at timestamptz := statement_timestamp();
    proof_backed boolean := false;
    retry_after integer;
begin
    if action is null or action not in ('reserve', 'activate', 'signin', 'get', 'patch', 'revoke', 'challenge', 'verify_proof') then
        return jsonb_build_object('status', 422, 'error', 'invalid_request');
    end if;

    if command ->> 'source' is null or command ->> 'network' is null then
        return jsonb_build_object('status', 503, 'error', 'unavailable');
    end if;

    -- The Edge Function supplies these fields only after validating the signed challenge and the work.
    if command ?| array['proofNonce', 'proofExpiresAt'] then
        if action not in ('reserve', 'signin') or not social_private.consume_proof(command, request_at) then
            return jsonb_build_object('status', 409, 'error', 'invalid_proof');
        end if;
        proof_backed := true;
    elsif action = 'activate' then
        select exists (
            select 1 from social_private.credentials as credential
            where credential.key_version = 1 and credential.verifier = command ->> 'verifier'
                and credential.enrollment_digest = command ->> 'enrollmentDigest'
                and credential.enrollment_expires_at > request_at and credential.proof_backed
        ) into proof_backed;
    end if;

    -- Consume the nonce outside the admission subtransaction so handled errors cannot restore it.
    retry_after := social_private.admit(command, request_at, proof_backed);
    if retry_after > 0 then
        return jsonb_build_object('status', 429, 'error', 'rate_limited', 'retryAfter', retry_after);
    end if;

    if action in ('challenge', 'verify_proof') then
        return jsonb_build_object('status', 204);
    end if;

    if action in ('reserve', 'activate', 'signin') then
        return social_private.enroll_or_sign_in(command, request_at, proof_backed);
    end if;

    return social_private.handle_session(command, request_at);
end;
$$;

drop function social_private.enroll_or_sign_in(jsonb, timestamptz);

revoke all on function social_private.consume_proof(jsonb, timestamptz),
    social_private.admit(jsonb, timestamptz, boolean),
    social_private.enroll_or_sign_in(jsonb, timestamptz, boolean) from public, anon, authenticated;
grant execute on function social_private.consume_proof(jsonb, timestamptz),
    social_private.admit(jsonb, timestamptz, boolean),
    social_private.enroll_or_sign_in(jsonb, timestamptz, boolean) to service_role;
