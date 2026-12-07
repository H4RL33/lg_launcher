-- Remembered sessions use the existing opaque bearer and per-account session limit.
create function social_private.issue_session(
    owner_id uuid, session_digest social_private.digest_hex, request_at timestamptz, success_status integer, remember_session boolean
) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    absolute_expiry timestamptz := case when remember_session then 'infinity' else request_at + interval '24 hours' end;
    first_expiry timestamptz;
    active_count bigint;
begin
    -- Serialize session issuance for the same account without touching its other sessions.
    perform 1 from social_private.accounts where id = owner_id for update;
    select count(*), min(valid_until) into active_count, first_expiry
    from social_private.sessions
    where account_id = owner_id and valid_until > request_at;

    if active_count >= 8 then
        if not isfinite(first_expiry) then
            return jsonb_build_object('status', 409, 'error', 'session_limit_reached');
        end if;
        return jsonb_build_object('status', 429, 'error', 'rate_limited', 'retryAfter',
            greatest(1, ceil(extract(epoch from first_expiry - request_at))::integer));
    end if;

    insert into social_private.sessions (digest, account_id, expires_at, valid_until)
    values (session_digest, owner_id, absolute_expiry,
        case when remember_session then 'infinity' else request_at + interval '1 hour' end);

    -- Keep expiresAt readable by existing v1 clients. PostgreSQL stores true infinity.
    return jsonb_build_object('status', success_status, 'expiresAt',
        case when remember_session then timestamptz '9999-12-31 00:00:00+00' else absolute_expiry end);
end;
$$;

create or replace function social_private.enroll_or_sign_in(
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
    remember_session boolean := command -> 'rememberSession' is not distinct from 'true'::jsonb;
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
            return social_private.issue_session(owner_id, session_digest, request_at, 200, remember_session);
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

        return social_private.issue_session(owner_id, session_digest, request_at, 201, remember_session);
    exception when unique_violation then
        return jsonb_build_object('status', 503, 'error', 'unavailable');
    end;
end;
$$;

drop function social_private.issue_session(uuid, social_private.digest_hex, timestamptz, integer);
revoke all on function social_private.issue_session(uuid, social_private.digest_hex, timestamptz, integer, boolean)
    from public, anon, authenticated;
grant execute on function social_private.issue_session(uuid, social_private.digest_hex, timestamptz, integer, boolean)
    to service_role;
