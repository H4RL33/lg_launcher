create table social_private.community_reviews (
    id uuid primary key default gen_random_uuid(),
    game_id uuid not null references social_private.community_games (id),
    owner_id uuid not null references social_private.accounts (id) on delete cascade,
    visibility text not null check (visibility in ('private', 'friends', 'public')),
    current_revision_id uuid not null,
    updated_at timestamptz not null,
    share_current_playtime boolean not null default false,
    current_play_seconds bigint check (current_play_seconds between 0 and 9007199254740991),
    current_playtime_updated_at timestamptz,
    unique (owner_id, game_id),
    check (share_current_playtime or current_play_seconds is null),
    check ((current_play_seconds is null) = (current_playtime_updated_at is null))
);

create table social_private.community_review_revisions (
    id uuid primary key default gen_random_uuid(),
    review_id uuid not null references social_private.community_reviews (id) on delete cascade,
    created_at timestamptz not null,
    title text not null check (octet_length(title) between 1 and 320),
    body text not null check (octet_length(body) between 1 and 16000),
    verdict text not null check (verdict in ('recommended', 'mixed', 'not_recommended')),
    specs text check (octet_length(specs) <= 2048),
    source text check (octet_length(source) <= 320),
    review_play_seconds bigint check (review_play_seconds between 0 and 9007199254740991),
    current_play_seconds bigint check (current_play_seconds between 0 and 9007199254740991),
    unique (review_id, id)
);

alter table social_private.community_reviews add constraint community_review_current_revision
    foreign key (id, current_revision_id) references social_private.community_review_revisions (review_id, id)
    deferrable initially deferred;

create index community_reviews_by_game on social_private.community_reviews (game_id, updated_at desc, id desc);
create index community_review_history on social_private.community_review_revisions (review_id, created_at desc, id desc);

alter table social_private.community_reviews enable row level security;
alter table social_private.community_review_revisions enable row level security;
revoke all on social_private.community_reviews, social_private.community_review_revisions
    from public, anon, authenticated, service_role;
grant select, insert, update, delete on social_private.community_reviews to service_role;
grant select, insert, update on social_private.community_review_revisions to service_role;

create function social_private.can_view_review(review social_private.community_reviews, actor uuid) returns boolean
language sql stable security invoker set search_path = '' as $$
    select actor is not null and (
        review.owner_id = actor or review.visibility = 'public'
        or (review.visibility = 'friends' and exists (
            select 1 from social_private.friendships f
            where f.lower_account = least(review.owner_id, actor)
                and f.higher_account = greatest(review.owner_id, actor)
                and f.accepted_at is not null
        ))
    );
$$;

create function social_private.review_revision_card(revision social_private.community_review_revisions) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_build_object(
        'id', revision.id, 'createdAt', revision.created_at, 'title', revision.title,
        'body', revision.body, 'verdict', revision.verdict, 'specs', revision.specs, 'source', revision.source,
        'reviewPlaySeconds', revision.review_play_seconds, 'currentPlaySeconds', revision.current_play_seconds
    );
$$;

create function social_private.review_card(review social_private.community_reviews, actor uuid) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_build_object(
        'id', review.id, 'gameId', review.game_id, 'authorId', review.owner_id, 'username', a.username,
        'canManage', review.owner_id = actor, 'visibility', review.visibility,
        'revision', social_private.review_revision_card(r), 'shareCurrentPlaytime', review.share_current_playtime,
        'currentPlaySeconds', review.current_play_seconds, 'currentPlaytimeUpdatedAt', review.current_playtime_updated_at
    )
    from social_private.community_review_revisions r join social_private.accounts a on a.id = review.owner_id
    where r.review_id = review.id and r.id = review.current_revision_id
        and social_private.can_view_review(review, actor);
$$;

create function social_private.review_revision_storage(revision social_private.community_review_revisions) returns bigint
language sql immutable security invoker set search_path = '' as $$
    select octet_length(revision.title) + octet_length(revision.body)
        + coalesce(octet_length(revision.specs), 0) + coalesce(octet_length(revision.source), 0)
        + case when revision.review_play_seconds is null then 0 else 8 end
        + case when revision.current_play_seconds is null then 0 else 8 end;
$$;

create function social_private.review_page(game uuid, actor uuid, cursor_at timestamptz, cursor_id uuid) returns jsonb
language sql stable security invoker set search_path = '' as $$
    with candidates as (
        select r as review, r.updated_at, r.id from social_private.community_reviews r
        where r.game_id = game and social_private.can_view_review(r, actor)
            and (cursor_at is null or (r.updated_at, r.id) < (cursor_at, cursor_id))
        order by r.updated_at desc, r.id desc limit 41
    ), page as (
        select * from candidates order by updated_at desc, id desc limit 40
    ), summary as (
        select jsonb_build_object(
            'recommended', count(*) filter (where revision.verdict = 'recommended'),
            'mixed', count(*) filter (where revision.verdict = 'mixed'),
            'notRecommended', count(*) filter (where revision.verdict = 'not_recommended')
        ) as data
        from social_private.community_reviews r join social_private.community_review_revisions revision
            on revision.id = r.current_revision_id and revision.review_id = r.id
        where r.game_id = game and r.visibility = 'public'
    )
    select jsonb_build_object(
        'status', 200, 'summary', (select data from summary),
        'reviews', coalesce((select jsonb_agg(social_private.review_card(review, actor)
            order by updated_at desc, id desc) from page), '[]'::jsonb),
        'nextBefore', case when (select count(*) from candidates) = 41 then
            (select updated_at::text || '/' || id::text from page order by updated_at, id limit 1) end
    );
$$;

create function social_private.review_history(parent uuid, actor uuid, cursor_at timestamptz, cursor_id uuid) returns jsonb
language sql stable security invoker set search_path = '' as $$
    with visible as (
        select id from social_private.community_reviews r where r.id = parent and social_private.can_view_review(r, actor)
    ), candidates as (
        select r as revision, r.created_at, r.id from social_private.community_review_revisions r
        where r.review_id = (select id from visible) and (cursor_at is null or (r.created_at, r.id) < (cursor_at, cursor_id))
        order by r.created_at desc, r.id desc limit 41
    ), page as (
        select * from candidates order by created_at desc, id desc limit 40
    )
    select case when not exists (select 1 from visible) then jsonb_build_object('status', 404, 'error', 'review_not_found')
    else jsonb_build_object(
        'status', 200, 'revisions', coalesce((select jsonb_agg(social_private.review_revision_card(revision)
            order by created_at desc, id desc) from page), '[]'::jsonb),
        'nextBefore', case when (select count(*) from candidates) = 41 then
            (select created_at::text || '/' || id::text from page order by created_at, id limit 1) end
    ) end;
$$;

create function social_private.save_community_review(
    command jsonb, actor uuid, game uuid, request_at timestamptz
) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    review social_private.community_reviews;
    revision social_private.community_review_revisions;
    expected uuid := (command ->> 'expectedRevision')::uuid;
    requested_visibility text := command ->> 'visibility';
    share_live boolean := coalesce(command -> 'shareCurrentPlaytime' = 'true'::jsonb, false);
begin
    revision.title := nullif(btrim(command ->> 'title'), '');
    revision.body := nullif(btrim(command ->> 'body'), '');
    revision.verdict := command ->> 'verdict';
    revision.specs := nullif(btrim(command ->> 'specs'), '');
    revision.source := nullif(btrim(command ->> 'gameSource'), '');
    revision.review_play_seconds := (command ->> 'reviewPlaySeconds')::bigint;
    revision.current_play_seconds := case when share_live then (command ->> 'currentPlaySeconds')::bigint end;
    if not coalesce(requested_visibility in ('private', 'friends', 'public'), false)
        or not coalesce(revision.verdict in ('recommended', 'mixed', 'not_recommended'), false)
        or jsonb_typeof(command -> 'title') is distinct from 'string'
        or jsonb_typeof(command -> 'body') is distinct from 'string'
        or revision.title is null or revision.body is null
        or (revision.specs is not null and jsonb_typeof(command -> 'specs') <> 'string')
        or (revision.source is not null and jsonb_typeof(command -> 'gameSource') <> 'string')
        or (revision.review_play_seconds is not null and jsonb_typeof(command -> 'reviewPlaySeconds') <> 'number')
        or (revision.current_play_seconds is not null and jsonb_typeof(command -> 'currentPlaySeconds') <> 'number')
        or (command ? 'shareCurrentPlaytime' and jsonb_typeof(command -> 'shareCurrentPlaytime') <> 'boolean') then
        return jsonb_build_object('status', 422);
    end if;

    select * into review from social_private.community_reviews where game_id = game and owner_id = actor;
    if review.current_revision_id is distinct from expected then
        return jsonb_build_object('status', 412, 'error', 'revision_conflict');
    end if;
    revision.id := gen_random_uuid();
    revision.created_at := request_at;
    if share_live and review.share_current_playtime and review.current_play_seconds is not null then
        review.current_play_seconds := greatest(revision.current_play_seconds, review.current_play_seconds);
        if review.current_play_seconds = revision.current_play_seconds then
            review.current_playtime_updated_at := request_at;
        end if;
    else
        review.current_play_seconds := revision.current_play_seconds;
        review.current_playtime_updated_at := case when revision.current_play_seconds is not null then request_at end;
    end if;

    if review.id is null then
        insert into social_private.community_reviews (
            game_id, owner_id, visibility, current_revision_id, updated_at,
            share_current_playtime, current_play_seconds, current_playtime_updated_at
        ) values (
            game, actor, requested_visibility, revision.id, request_at,
            share_live, review.current_play_seconds, review.current_playtime_updated_at
        ) returning * into review;
    else
        update social_private.community_reviews
        set visibility = requested_visibility, current_revision_id = revision.id, updated_at = request_at,
            share_current_playtime = share_live, current_play_seconds = review.current_play_seconds,
            current_playtime_updated_at = review.current_playtime_updated_at
        where id = review.id returning * into review;
    end if;

    revision.review_id := review.id;
    insert into social_private.community_review_revisions select revision.*;
    perform social_private.adjust_account_storage(actor, social_private.review_revision_storage(revision));
    return jsonb_build_object('status', 200, 'review', social_private.review_card(review, actor));
end;
$$;

create function social_private.redact_review(review social_private.community_reviews, fields jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    reclaimed_bytes bigint;
    clear_specs boolean := fields ? 'specs';
    clear_source boolean := fields ? 'source';
    clear_review_time boolean := fields ? 'reviewPlaySeconds';
    clear_current_time boolean := fields ? 'currentPlaySeconds';
begin
    if jsonb_typeof(fields) is distinct from 'array' then return jsonb_build_object('status', 422); end if;
    if jsonb_array_length(fields) not between 1 and 4 or exists (
        select 1 from jsonb_array_elements_text(fields) f
        where f is null or f not in ('specs', 'source', 'reviewPlaySeconds', 'currentPlaySeconds')
    ) then
        return jsonb_build_object('status', 422);
    end if;

    select coalesce(sum(
        case when clear_specs then coalesce(octet_length(r.specs), 0) else 0 end
        + case when clear_source then coalesce(octet_length(r.source), 0) else 0 end
        + case when clear_review_time and r.review_play_seconds is not null then 8 else 0 end
        + case when clear_current_time and r.current_play_seconds is not null then 8 else 0 end
    ), 0) into reclaimed_bytes from social_private.community_review_revisions r where r.review_id = review.id;
    update social_private.community_review_revisions r
    set specs = case when clear_specs then null else r.specs end,
        source = case when clear_source then null else r.source end,
        review_play_seconds = case when clear_review_time then null else r.review_play_seconds end,
        current_play_seconds = case when clear_current_time then null else r.current_play_seconds end
    where r.review_id = review.id;
    if clear_current_time then
        update social_private.community_reviews
        set share_current_playtime = false, current_play_seconds = null, current_playtime_updated_at = null
        where id = review.id;
    end if;
    perform social_private.adjust_account_storage(review.owner_id, -reclaimed_bytes);
    return jsonb_build_object('status', 204);
end;
$$;

create function public.loosey_reviews_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    admission jsonb := social_private.admit_community(command, request_at);
    actor uuid := (admission ->> 'actor')::uuid;
    action text := command ->> 'action';
    game uuid;
    review_id uuid;
    review social_private.community_reviews;
    before_cursor text := command ->> 'before';
    cursor_at timestamptz;
    cursor_id uuid;
    seconds bigint;
    reclaimed_bytes bigint;
    result jsonb;
begin
    if actor is null then return admission; end if;

    begin
        if action in ('list', 'own', 'save', 'sync') then
            game := (command ->> 'gameId')::uuid;
            if not exists (select 1 from social_private.community_games where id = game) then
                return jsonb_build_object('status', 404, 'error', 'game_not_found');
            end if;
        elsif action in ('read', 'history', 'redact', 'delete') then
            review_id := (command ->> 'reviewId')::uuid;
        else
            return jsonb_build_object('status', 422);
        end if;
        if before_cursor is not null and action in ('list', 'history') then
            if octet_length(before_cursor) > 96 or split_part(before_cursor, '/', 3) <> '' then
                return jsonb_build_object('status', 422);
            end if;
            cursor_at := split_part(before_cursor, '/', 1)::timestamptz;
            cursor_id := split_part(before_cursor, '/', 2)::uuid;
        end if;

        -- All review mutations serialize with the owner's quota and with other sessions for the same account.
        if action in ('save', 'sync', 'redact', 'delete') then
            perform id from social_private.accounts where id = actor for update;
        end if;
        if action = 'list' then
            return social_private.review_page(game, actor, cursor_at, cursor_id);
        elsif action = 'save' then
            return social_private.save_community_review(command, actor, game, clock_timestamp());
        elsif action = 'sync' then
            seconds := (command ->> 'seconds')::bigint;
            if jsonb_typeof(command -> 'seconds') is distinct from 'number' or seconds not between 0 and 9007199254740991 then
                return jsonb_build_object('status', 422);
            end if;
            update social_private.community_reviews
            set current_play_seconds = seconds, current_playtime_updated_at = clock_timestamp()
            where game_id = game and owner_id = actor and share_current_playtime
                and (current_play_seconds is null or current_play_seconds < seconds);
            return jsonb_build_object('status', 204);
        end if;

        if action in ('own', 'read') then
            select social_private.review_card(r, actor) into result from social_private.community_reviews r
            where (action = 'own' and r.game_id = game and r.owner_id = actor)
                or (action = 'read' and r.id = review_id);
            if result is not null then return jsonb_build_object('status', 200, 'review', result); end if;
            return jsonb_build_object('status', 404, 'error', 'review_not_found');
        elsif action = 'history' then
            return social_private.review_history(review_id, actor, cursor_at, cursor_id);
        end if;

        select * into review from social_private.community_reviews where id = review_id and owner_id = actor;
        if review.id is null then
            return jsonb_build_object('status', 404, 'error', 'review_not_found');
        end if;
        if action = 'redact' then
            return social_private.redact_review(review, command -> 'fields');
        end if;

        select coalesce(sum(social_private.review_revision_storage(r)), 0) into reclaimed_bytes
        from social_private.community_review_revisions r where r.review_id = review.id;
        delete from social_private.community_reviews where id = review.id;
        perform social_private.adjust_account_storage(actor, -reclaimed_bytes);
        return jsonb_build_object('status', 204);
    exception when invalid_text_representation or numeric_value_out_of_range or invalid_datetime_format
        or datetime_field_overflow or check_violation then
        return jsonb_build_object('status', 422);
    when sqlstate 'LQ002' then
        return jsonb_build_object('status', 409, 'error', 'storage_quota_exceeded');
    end;
end;
$$;

revoke all on function social_private.can_view_review(social_private.community_reviews, uuid),
    social_private.review_revision_card(social_private.community_review_revisions),
    social_private.review_card(social_private.community_reviews, uuid),
    social_private.review_revision_storage(social_private.community_review_revisions),
    social_private.review_page(uuid, uuid, timestamptz, uuid), social_private.review_history(uuid, uuid, timestamptz, uuid),
    social_private.save_community_review(jsonb, uuid, uuid, timestamptz),
    social_private.redact_review(social_private.community_reviews, jsonb),
    public.loosey_reviews_v1(jsonb) from public, anon, authenticated;
grant execute on function social_private.can_view_review(social_private.community_reviews, uuid),
    social_private.review_revision_card(social_private.community_review_revisions),
    social_private.review_card(social_private.community_reviews, uuid),
    social_private.review_revision_storage(social_private.community_review_revisions),
    social_private.review_page(uuid, uuid, timestamptz, uuid), social_private.review_history(uuid, uuid, timestamptz, uuid),
    social_private.save_community_review(jsonb, uuid, uuid, timestamptz),
    social_private.redact_review(social_private.community_reviews, jsonb),
    public.loosey_reviews_v1(jsonb) to service_role;
