create function social_private.community_profile_active_communities(profile_id uuid, actor uuid, request_at timestamptz)
returns jsonb
language sql stable security invoker set search_path = '' as $$
    with visible_activity as (
        select post.game_id, post.created_at
        from social_private.community_posts post
        where post.owner_id = profile_id
            and post.created_at between request_at - interval '2160 hours' and request_at
            and social_private.can_view_community_audience(post.visibility, post.owner_id, actor)
        union all
        select review.game_id, revision.created_at
        from social_private.community_reviews review
        join social_private.community_review_revisions revision on revision.id = review.current_revision_id
        where review.owner_id = profile_id
            and revision.created_at between request_at - interval '2160 hours' and request_at
            and social_private.can_view_review(review, actor)
        union all
        select coalesce(post.game_id, review.game_id), comment.created_at
        from social_private.community_comments comment
        left join social_private.community_posts post on post.id = comment.post_id
        left join social_private.community_reviews review on review.id = comment.review_id
        where comment.owner_id = profile_id
            and comment.created_at between request_at - interval '2160 hours' and request_at
            and (
                (post.id is not null and social_private.can_view_community_audience(post.visibility, post.owner_id, actor))
                or (review.id is not null and social_private.can_view_review(review, actor))
            )
    ), ranked as (
        select game_id, count(*) as event_count, max(created_at) as latest_event
        from visible_activity
        group by game_id
        order by event_count desc, latest_event desc, game_id
        limit 6
    )
    select coalesce(jsonb_agg(jsonb_strip_nulls(jsonb_build_object(
        'gameId', game.id, 'title', game.title, 'steamAppId', game.steam_app_id
    )) order by ranked.event_count desc, ranked.latest_event desc, game.id), '[]'::jsonb)
    from ranked
    join social_private.community_games game on game.id = ranked.game_id;
$$;

revoke all on function social_private.community_profile_active_communities(uuid, uuid, timestamptz)
    from public, anon, authenticated, service_role;
grant execute on function social_private.community_profile_active_communities(uuid, uuid, timestamptz) to service_role;

create or replace function social_private.community_profile(command jsonb, actor uuid, request_at timestamptz) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    action text := command ->> 'action';
    profile_id uuid;
    requested_game_id uuid;
    owner social_private.accounts;
    recent jsonb := '[]'::jsonb;
    activity jsonb := '[]'::jsonb;
    active_communities jsonb := '[]'::jsonb;
    friends jsonb := '[]'::jsonb;
    can_view_recently_played boolean;
    can_view_activity boolean;
    can_view_friends boolean;
    banner uuid;
    banner_media social_private.community_media;
    banner_batch uuid;
    relationship_id uuid;
    submitted_history tstzmultirange;
    rolling_window tstzmultirange := tstzmultirange(tstzrange(request_at - interval '336 hours', request_at, '[)'));
    new_played_audience text := command ->> 'playedAudience';
    new_activity_audience text := command ->> 'activityAudience';
    new_friends_audience text := command ->> 'friendsAudience';
begin
    if action = 'profile_settings' then
        if not coalesce(new_played_audience in ('private', 'friends', 'public'), false)
            or not coalesce(new_activity_audience in ('private', 'friends', 'public'), false)
            or not coalesce(new_friends_audience in ('private', 'friends', 'public'), false) then
            return jsonb_build_object('status', 422, 'error', 'invalid_profile_audience');
        end if;

        select a.* into owner from social_private.accounts a where a.id = actor for no key update;
        banner := owner.banner_media_id;
        if command ? 'banner' then
            if command -> 'banner' = 'null'::jsonb then
                banner := null;
            else
                if command -> 'banner' ->> 'mediaType' is distinct from 'image/avif' then
                    return jsonb_build_object('status', 422, 'error', 'invalid_community_image');
                end if;
                banner_batch := (command ->> 'storageBatch')::uuid;
                if command -> 'storagePrepare' = 'true'::jsonb then
                    return social_private.stage_community_media(actor, banner_batch, 'profile_settings',
                        jsonb_build_array(command -> 'banner'));
                end if;
                banner := (social_private.claim_community_media(actor, banner_batch, 'profile_settings',
                    jsonb_build_array(command -> 'banner')))[1];
            end if;
        end if;

        update social_private.accounts a
        set played_audience = new_played_audience, activity_audience = new_activity_audience,
            friends_audience = new_friends_audience, banner_media_id = banner
        where a.id = actor;

        if new_played_audience = 'private' then
            delete from social_private.community_recent_games g where g.owner_id = actor;
        end if;
        return jsonb_build_object('status', 204);
    end if;

    if action = 'played' then
        requested_game_id := (command ->> 'gameId')::uuid;
        if not exists (select 1 from social_private.community_games g where g.id = requested_game_id) then
            return jsonb_build_object('status', 404, 'error', 'community_game_not_found');
        end if;

        -- Serialize play writes with audience changes across sessions.
        select a.* into owner from social_private.accounts a where a.id = actor for no key update;
        if owner.played_audience <> 'private' then
            if command ? 'playSegments' then
                if jsonb_typeof(command -> 'playSegments') is distinct from 'array'
                    or jsonb_array_length(command -> 'playSegments') > 4096 then
                    return jsonb_build_object('status', 422, 'error', 'invalid_profile_playtime');
                end if;
                with segments as materialized (
                    select (value ->> 'startUtc')::timestamptz as start_at,
                        (value ->> 'endUtc')::timestamptz as end_at
                    from jsonb_array_elements(command -> 'playSegments')
                )
                select coalesce(range_agg(tstzrange(start_at, end_at, '[)')), '{}'::tstzmultirange) * rolling_window
                into submitted_history
                from segments
                where isfinite(start_at) and isfinite(end_at) and start_at < end_at;
                if isempty(submitted_history) then return jsonb_build_object('status', 204); end if;
            end if;
            insert into social_private.community_recent_games as recent_game (owner_id, game_id, played_at, play_segments)
            values (actor, requested_game_id, coalesce(upper(submitted_history), request_at), submitted_history)
            on conflict on constraint community_recent_games_pkey do update
            set played_at = greatest(recent_game.played_at, excluded.played_at),
                play_segments = case
                    when recent_game.play_segments is null then excluded.play_segments
                    when excluded.play_segments is null then recent_game.play_segments * rolling_window
                    else (recent_game.play_segments + excluded.play_segments) * rolling_window
                end;
            delete from social_private.community_recent_games r
            using (
                select latest.game_id from social_private.community_recent_games latest
                where latest.owner_id = actor
                order by latest.played_at desc, latest.game_id offset 12
            ) stale
            where r.owner_id = actor and r.game_id = stale.game_id;
        end if;
        return jsonb_build_object('status', 204);
    end if;

    relationship_id := (command ->> 'relationshipId')::uuid;
    if relationship_id is not null then
        if (command ->> 'profileId') is not null then
            return jsonb_build_object('status', 422, 'error', 'invalid_community_profile');
        end if;
        select case when f.lower_account = actor then f.higher_account else f.lower_account end into profile_id
        from social_private.friendships f where f.id = relationship_id
            and actor in (f.lower_account, f.higher_account) and f.accepted_at is not null;
        if not found then return jsonb_build_object('status', 404, 'error', 'community_profile_not_found'); end if;
    else
        profile_id := coalesce((command ->> 'profileId')::uuid, actor);
    end if;
    select a.* into owner from social_private.accounts a where a.id = profile_id;
    if not found then return jsonb_build_object('status', 404, 'error', 'community_profile_not_found'); end if;

    can_view_recently_played := social_private.can_view_community_audience(owner.played_audience, profile_id, actor);
    can_view_activity := social_private.can_view_community_audience(owner.activity_audience, profile_id, actor);
    can_view_friends := social_private.can_view_community_audience(owner.friends_audience, profile_id, actor);

    if can_view_recently_played then
        select coalesce(jsonb_agg(jsonb_build_object('gameId', g.game_id, 'title', g.title, 'playedAt', g.played_at,
            'steamAppId', g.steam_app_id, 'reviewId', g.review_id,
            'twoWeekPlaySeconds', case when g.play_segments is not null then coalesce((
                select floor(sum(extract(epoch from (upper(segment) - lower(segment)))))::bigint
                from unnest(g.play_segments * rolling_window) as segment
            ), 0) end)
            order by g.played_at desc, g.game_id), '[]'::jsonb)
        into recent
        from (
            select recent_game.game_id, game.title, game.steam_app_id, recent_game.played_at,
                recent_game.play_segments, review.id as review_id
            from social_private.community_recent_games recent_game
            join social_private.community_games game on game.id = recent_game.game_id
            left join social_private.community_reviews review on review.owner_id = profile_id and review.game_id = game.id
                and social_private.can_view_review(review, actor)
            where recent_game.owner_id = profile_id
            order by recent_game.played_at desc, recent_game.game_id limit 3
        ) g;
    end if;

    if can_view_activity then
        activity := social_private.community_profile_activity(profile_id, actor);
        active_communities := social_private.community_profile_active_communities(profile_id, actor, request_at);
    end if;

    if can_view_friends then
        select coalesce(jsonb_agg(jsonb_build_object('id', a.id, 'username', a.username) order by a.username, a.id), '[]'::jsonb)
        into friends
        from social_private.friendships f
        join social_private.accounts a on a.id = case when f.lower_account = profile_id then f.higher_account else f.lower_account end
        where profile_id in (f.lower_account, f.higher_account) and f.accepted_at is not null;
    end if;

    select m.* into banner_media from social_private.community_media m
    where m.id = owner.banner_media_id and m.state = 'live';
    return jsonb_build_object('status', 200, 'profile', jsonb_strip_nulls(jsonb_build_object(
        'id', owner.id, 'username', owner.username, 'bio', owner.bio,
        'avatar', case when social_private.can_view_community_audience('friends', profile_id, actor)
            then social_private.community_image_payload('application/octet-stream', owner.avatar_pixels) end,
        'banner', case when banner_media.id is not null then social_private.community_media_descriptor(banner_media) end,
        'own', profile_id = actor, 'playedAudience', owner.played_audience,
        'activityAudience', owner.activity_audience, 'friendsAudience', owner.friends_audience,
        'canViewRecentlyPlayed', can_view_recently_played, 'canViewActivity', can_view_activity,
        'canViewFriends', can_view_friends, 'recentlyPlayed', recent, 'activity', activity, 'friends', friends,
        'activeCommunities', active_communities
    )));
end;
$$;
