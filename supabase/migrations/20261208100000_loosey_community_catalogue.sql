create table social_private.community_games (
    id uuid primary key default gen_random_uuid(),
    steam_app_id bigint unique check (steam_app_id between 1 and 4294967295),
    title text not null check (octet_length(title) between 1 and 320),
    description text check (octet_length(description) <= 8192),
    release_date date,
    release_year integer check (release_year between 1900 and 2200),
    platform text check (octet_length(platform) <= 120),
    needs_title boolean not null default false,
    banner_media_id uuid unique,
    logo_media_id uuid unique
);

create table social_private.community_game_aliases (
    game_id uuid not null references social_private.community_games (id) on delete cascade,
    alias text not null check (octet_length(alias) between 1 and 320),
    alias_key text generated always as (lower(alias)) stored,
    primary key (game_id, alias_key)
);

create table social_private.community_game_submissions (
    id uuid primary key default gen_random_uuid(),
    requester uuid not null references social_private.accounts (id) on delete cascade,
    title text not null,
    platform text,
    release_year integer,
    notes text,
    banner_media_id uuid unique,
    logo_media_id uuid unique,
    status text not null default 'pending' check (status in ('pending', 'approved', 'matched', 'rejected')),
    game_id uuid references social_private.community_games (id),
    created_at timestamptz not null default statement_timestamp(),
    decided_at timestamptz,
    check ((status in ('approved', 'matched')) = (game_id is not null)),
    check ((status = 'pending') = (decided_at is null))
);

create index community_submissions_by_requester on social_private.community_game_submissions (requester, created_at desc);
create index community_pending_submissions on social_private.community_game_submissions (created_at, id)
    where status = 'pending';
create index community_submissions_by_game on social_private.community_game_submissions (game_id)
    where game_id is not null;

alter table social_private.community_games enable row level security;
alter table social_private.community_game_aliases enable row level security;
alter table social_private.community_game_submissions enable row level security;
revoke all on social_private.community_games, social_private.community_game_aliases,
    social_private.community_game_submissions from public, anon, authenticated, service_role;
grant select, insert, update on social_private.community_games, social_private.community_game_submissions to service_role;
grant select, insert on social_private.community_game_aliases to service_role;

-- The current screenshot routes keep resolving their original Steam App IDs.
insert into social_private.community_games (steam_app_id, title, platform, needs_title)
select distinct steam_app_id, 'Steam App ' || steam_app_id, 'Steam', true
from social_private.screenshots
on conflict (steam_app_id) do nothing;

create function social_private.admit_community(command jsonb, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    source_digest social_private.digest_hex := command ->> 'source';
    network_digest social_private.digest_hex := command ->> 'network';
    device social_private.digest_hex := command ->> 'sessionDigest';
    actor uuid;
    retry_after integer;
begin
    if source_digest is null or network_digest is null then
        return jsonb_build_object('status', 503);
    end if;
    begin
        retry_after := social_private.spend_bucket('community:global', '', 6000, request_at);
        if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;
        retry_after := social_private.spend_bucket('community:network', network_digest, 1200, request_at);
        if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        retry_after := social_private.spend_bucket('community:source', source_digest, 480, request_at);
        if retry_after > 0 then raise sqlstate 'LQ001'; end if;
        update social_private.sessions
        set valid_until = greatest(valid_until, least(expires_at, request_at + interval '1 hour'))
        where digest = device and valid_until > request_at
        returning account_id into actor;
        if not found then return jsonb_build_object('status', 401); end if;
        retry_after := social_private.spend_bucket('community:account', actor::text, 180, request_at);
        if retry_after > 0 then raise sqlstate 'LQ001'; end if;
    exception when sqlstate 'LQ001' then
        return jsonb_build_object('status', 429, 'retryAfter', retry_after);
    end;
    return jsonb_build_object('status', 200, 'actor', actor);
end;
$$;

create function social_private.community_game_card(game social_private.community_games) returns jsonb
language sql stable security invoker set search_path = '' as $$
    select jsonb_build_object(
        'id', game.id, 'steamAppId', game.steam_app_id, 'title', game.title,
        'description', game.description, 'platform', game.platform, 'releaseDate', game.release_date,
        'hasBanner', game.banner_media_id is not null, 'hasLogo', game.logo_media_id is not null,
        'releaseYear', coalesce(game.release_year, extract(year from game.release_date)::integer),
        'aliases', coalesce((select jsonb_agg(a.alias order by a.alias_key)
            from social_private.community_game_aliases a where a.game_id = game.id), '[]'::jsonb)
    );
$$;

create function public.loosey_catalogue_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    admission jsonb := social_private.admit_community(command, request_at);
    actor uuid := (admission ->> 'actor')::uuid;
    action text := command ->> 'action';
    game social_private.community_games;
    submission social_private.community_game_submissions;
    app_id bigint;
    submitted_title text := nullif(btrim(command ->> 'title'), '');
    submitted_platform text := nullif(btrim(command ->> 'platform'), '');
    submitted_notes text := nullif(btrim(command ->> 'notes'), '');
    submitted_year integer;
    query_text text;
    matches jsonb;
    retry_after integer;
    artwork_images jsonb;
    artwork_ids uuid[];
    upload_batch uuid;
begin
    if actor is null then return admission; end if;

    begin
        if action in ('resolve', 'cache_steam') then
            if command ->> 'gameId' is not null then
                if action <> 'resolve' or command ->> 'steamAppId' is not null then
                    return jsonb_build_object('status', 422);
                end if;
                select * into game from social_private.community_games where id = (command ->> 'gameId')::uuid;
            else
                app_id := (command ->> 'steamAppId')::bigint;
                if jsonb_typeof(command -> 'steamAppId') is distinct from 'number' or app_id not between 1 and 4294967295 then
                    return jsonb_build_object('status', 422);
                end if;
                -- The Edge handler sends this internal action only after validating Valve's response.
                if action = 'cache_steam' then
                    if jsonb_typeof(command -> 'title') is distinct from 'string' or submitted_title is null then
                        return jsonb_build_object('status', 422);
                    end if;
                    insert into social_private.community_games as stored (
                        steam_app_id, title, platform, description, release_date
                    ) values (
                        app_id, submitted_title, 'Steam', command ->> 'description', (command ->> 'releaseDate')::date
                    )
                    on conflict (steam_app_id) do update
                    set title = excluded.title, description = excluded.description,
                        release_date = excluded.release_date, needs_title = false
                    where stored.needs_title;
                end if;
                select * into game from social_private.community_games where steam_app_id = app_id;
                if not found then return jsonb_build_object('status', 404, 'error', 'steam_metadata_required'); end if;
            end if;
            if game.id is null then return jsonb_build_object('status', 404, 'error', 'game_not_found'); end if;
            return jsonb_build_object('status', 200, 'game', social_private.community_game_card(game),
                'needsSteamMetadata', game.needs_title);
        elsif action = 'search' then
            query_text := lower(btrim(command ->> 'query'));
            if jsonb_typeof(command -> 'query') is distinct from 'string' or octet_length(query_text) not between 1 and 320 then
                return jsonb_build_object('status', 422);
            end if;
            select coalesce(jsonb_agg(social_private.community_game_card(found.game) order by found.rank, found.title_key, found.id),
                '[]'::jsonb) into matches
            from (
                select g as game, lower(g.title) as title_key, g.id,
                    case when lower(g.title) = query_text then 0 when starts_with(lower(g.title), query_text) then 1 else 2 end as rank
                from social_private.community_games g
                where strpos(lower(g.title), query_text) > 0
                    or exists (select 1 from social_private.community_game_aliases a
                        where a.game_id = g.id and strpos(a.alias_key, query_text) > 0)
                order by rank, title_key, g.id
                limit 30
            ) found;
            return jsonb_build_object('status', 200, 'games', matches);
        elsif action = 'artwork' then
            return social_private.read_catalogue_artwork((command ->> 'gameId')::uuid, command ->> 'kind', false);
        elsif action = 'submit' then
            submitted_year := (command ->> 'releaseYear')::integer;
            if jsonb_typeof(command -> 'title') is distinct from 'string' or submitted_title is null
                or octet_length(submitted_title) > 320
                or (submitted_platform is not null and (jsonb_typeof(command -> 'platform') <> 'string'
                    or octet_length(submitted_platform) > 120))
                or (submitted_notes is not null and (jsonb_typeof(command -> 'notes') <> 'string'
                    or octet_length(submitted_notes) > 2000))
                or (submitted_year is not null and (jsonb_typeof(command -> 'releaseYear') <> 'number'
                    or submitted_year not between 1900 and 2200)) then
                return jsonb_build_object('status', 422);
            end if;
            perform id from social_private.accounts where id = actor for update;
            select * into submission from social_private.community_game_submissions s
            where s.requester = actor and s.status = 'pending' and lower(s.title) = lower(submitted_title)
                and lower(s.platform) is not distinct from lower(submitted_platform)
                and s.release_year is not distinct from submitted_year
            limit 1;
            if found then return jsonb_build_object('status', 200, 'submissionId', submission.id); end if;
            if (select count(*) from social_private.community_game_submissions s where s.requester = actor and s.status = 'pending') >= 20 then
                return jsonb_build_object('status', 409, 'error', 'submissions_limit');
            end if;
            select coalesce(jsonb_agg(item order by position), '[]'::jsonb) into artwork_images
            from jsonb_array_elements(jsonb_build_array(command -> 'banner', command -> 'logo')) with ordinality a(item, position)
            where item <> 'null'::jsonb;
            if jsonb_array_length(artwork_images) > 0 then
                upload_batch := (command ->> 'requestId')::uuid;
                if upload_batch is null or exists (
                    select 1 from jsonb_array_elements(artwork_images) item
                    where item ->> 'mediaType' is distinct from 'image/avif'
                ) then return jsonb_build_object('status', 422); end if;
                if command -> 'storagePrepare' = 'true'::jsonb then
                    return social_private.stage_community_media(actor, upload_batch, 'catalogue_artwork', artwork_images);
                end if;
                artwork_ids := social_private.claim_community_media(actor, upload_batch, 'catalogue_artwork', artwork_images);
            end if;
            retry_after := social_private.spend_bucket('community:submissions', actor::text, 8, request_at);
            if retry_after > 0 then raise sqlstate 'LQ006'; end if;
            insert into social_private.community_game_submissions (
                requester, title, platform, release_year, notes, banner_media_id, logo_media_id
            ) values (
                actor, submitted_title, submitted_platform, submitted_year, submitted_notes,
                case when jsonb_typeof(command -> 'banner') = 'object' then artwork_ids[1] end,
                case when jsonb_typeof(command -> 'logo') = 'object' then artwork_ids[jsonb_array_length(artwork_images)] end
            ) returning * into submission;
            return jsonb_build_object('status', 201, 'submissionId', submission.id);
        elsif action = 'status' then
            select * into submission from social_private.community_game_submissions where requester = actor
                and id = (command ->> 'submissionId')::uuid;
            if not found then return jsonb_build_object('status', 404, 'error', 'submission_not_found'); end if;
            return jsonb_build_object('status', 200, 'submissionId', submission.id,
                'submissionStatus', submission.status, 'gameId', submission.game_id);
        end if;
        return jsonb_build_object('status', 422);
    exception when invalid_text_representation or numeric_value_out_of_range or invalid_datetime_format
        or datetime_field_overflow or check_violation then
        return jsonb_build_object('status', 422);
    when sqlstate 'LQ002' then return jsonb_build_object('status', 409, 'error', 'storage_quota_exceeded');
    when sqlstate 'LQ003' then return jsonb_build_object('status', 409, 'error', 'catalogue_artwork_pending');
    when sqlstate 'LQ004' then return jsonb_build_object('status', 422, 'error', 'invalid_community_image');
    when sqlstate 'LQ005' then return jsonb_build_object('status', 409, 'error', 'catalogue_artwork_conflict');
    when sqlstate 'LQ006' then return jsonb_build_object('status', 429, 'retryAfter', retry_after);
    end;
end;
$$;

-- Operators call this directly with the service role. The launcher route cannot reach it.
create function public.loosey_catalogue_moderation_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    target_game uuid;
    submission social_private.community_game_submissions;
    rows_json jsonb;
begin
    if action = 'pending' then
        select coalesce(jsonb_agg(
            (to_jsonb(s) - 'banner_media_id' - 'logo_media_id')
                || jsonb_build_object('hasBanner', s.banner_media_id is not null, 'hasLogo', s.logo_media_id is not null)
            order by s.created_at, s.id), '[]'::jsonb) into rows_json
        from (select * from social_private.community_game_submissions
            where status = 'pending' order by created_at, id limit 50) s;
        return jsonb_build_object('status', 200, 'submissions', rows_json);
    elsif action = 'artwork' then
        return social_private.read_catalogue_artwork((command ->> 'submissionId')::uuid, command ->> 'kind', true);
    end if;
    select * into submission from social_private.community_game_submissions
    where id = (command ->> 'submissionId')::uuid for update;
    if not found then return jsonb_build_object('status', 404, 'error', 'submission_not_found'); end if;
    if submission.status <> 'pending' then
        return jsonb_build_object('status', 409, 'error', 'submission_decided');
    end if;

    if action = 'approve' then
        -- Serialize new entries for an identical title, then let the operator confirm ambiguous matches.
        perform pg_advisory_xact_lock(hashtextextended(lower(submission.title), 0));
        if exists (select 1 from social_private.community_games g
                where lower(g.title) = lower(submission.title)
                    and lower(g.platform) is not distinct from lower(submission.platform)
                    and g.release_year is not distinct from submission.release_year) then
            return jsonb_build_object('status', 409, 'error', 'game_already_exists');
        end if;
        insert into social_private.community_games (title, platform, release_year)
        values (submission.title, submission.platform, submission.release_year) returning id into target_game;
    elsif action = 'match' then
        select id into target_game from social_private.community_games where id = (command ->> 'gameId')::uuid;
        if not found then return jsonb_build_object('status', 404, 'error', 'game_not_found'); end if;
        insert into social_private.community_game_aliases (game_id, alias)
        values (target_game, submission.title) on conflict do nothing;
    elsif action is distinct from 'reject' then
        return jsonb_build_object('status', 422);
    end if;

    if submission.banner_media_id is not null or submission.logo_media_id is not null or command ? 'artwork' then
        perform social_private.moderate_catalogue_artwork(submission, target_game, command -> 'artwork');
    end if;
    update social_private.community_game_submissions
    set status = case action when 'approve' then 'approved' when 'match' then 'matched' else 'rejected' end,
        game_id = target_game, decided_at = statement_timestamp(), banner_media_id = null, logo_media_id = null
    where id = submission.id returning * into submission;
    return jsonb_build_object('status', 200, 'submissionId', submission.id,
        'submissionStatus', submission.status, 'gameId', submission.game_id);
exception when invalid_text_representation or numeric_value_out_of_range then
    return jsonb_build_object('status', 422);
when sqlstate 'LQ007' then return jsonb_build_object('status', 422, 'error', 'invalid_catalogue_artwork');
when sqlstate 'LQ008' then return jsonb_build_object('status', 409, 'error', 'catalogue_artwork_slot_occupied');
end;
$$;

revoke all on function social_private.admit_community(jsonb, timestamptz),
    social_private.community_game_card(social_private.community_games),
    public.loosey_catalogue_v1(jsonb), public.loosey_catalogue_moderation_v1(jsonb)
    from public, anon, authenticated;
grant execute on function social_private.admit_community(jsonb, timestamptz),
    social_private.community_game_card(social_private.community_games),
    public.loosey_catalogue_v1(jsonb), public.loosey_catalogue_moderation_v1(jsonb)
    to service_role;
