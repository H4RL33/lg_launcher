alter table social_private.accounts
    add column avatar_pixels bytea check (octet_length(avatar_pixels) = 65536);

create or replace function social_private.profile_result(account social_private.accounts) returns jsonb
language sql security invoker set search_path = '' as $$
    select jsonb_build_object('status', 200, 'revision', (account).revision, 'profile',
        jsonb_build_object('username', (account).username, 'bio', (account).bio,
            'friendCode', (account).friend_code, 'hasAvatar', (account).avatar_pixels is not null));
$$;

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
        if command -> 'includeAvatar' = 'true'::jsonb then
            if owner.avatar_pixels is null then
                return jsonb_build_object('status', 404, 'error', 'avatar_not_found');
            end if;

            return jsonb_build_object('status', 200, 'avatar',
                replace(encode(owner.avatar_pixels, 'base64'), chr(10), ''));
        end if;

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
        update social_private.accounts
        set username = next_username, bio = next_bio, avatar_pixels = next_avatar, revision = gen_random_uuid()
        where id = owner_id
        returning * into owner;
    end if;

    return social_private.profile_result(owner);
end;
$$;
