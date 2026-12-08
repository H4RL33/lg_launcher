alter table social_private.community_media
    drop constraint community_media_purpose_check,
    add constraint community_media_purpose_check check (purpose in ('create', 'profile_settings', 'catalogue_artwork'));

alter table social_private.community_games
    add foreign key (banner_media_id) references social_private.community_media (id) on delete set null,
    add foreign key (logo_media_id) references social_private.community_media (id) on delete set null;

alter table social_private.community_game_submissions
    add foreign key (banner_media_id) references social_private.community_media (id) on delete set null,
    add foreign key (logo_media_id) references social_private.community_media (id) on delete set null;

create function social_private.read_catalogue_artwork(target uuid, kind text, pending boolean) returns jsonb
language plpgsql stable security invoker set search_path = '' as $$
declare
    object jsonb;
begin
    if not coalesce(kind in ('banner', 'logo'), false) then
        return jsonb_build_object('status', 422, 'error', 'invalid_catalogue_artwork');
    end if;
    if pending then
        select social_private.community_media_descriptor(m) into object
        from social_private.community_game_submissions s
        join social_private.community_media m on m.id = case kind when 'banner' then s.banner_media_id else s.logo_media_id end
        where s.id = target and s.status = 'pending' and m.state = 'live';
    else
        select social_private.community_media_descriptor(m) into object
        from social_private.community_games g
        join social_private.community_media m on m.id = case kind when 'banner' then g.banner_media_id else g.logo_media_id end
        where g.id = target and m.state = 'live';
    end if;
    if object is null then return jsonb_build_object('status', 404, 'error', 'catalogue_artwork_not_found'); end if;
    return jsonb_build_object('status', 200, 'object', object);
end;
$$;

create function social_private.moderate_catalogue_artwork(
    submission social_private.community_game_submissions, target_game uuid, selection jsonb
) returns void
language plpgsql security invoker set search_path = '' as $$
declare
    retain_banner boolean := coalesce(selection ? 'banner', false);
    retain_logo boolean := coalesce(selection ? 'logo', false);
begin
    if selection is not null and jsonb_typeof(selection) <> 'array' then raise sqlstate 'LQ007'; end if;
    if exists (select 1 from jsonb_array_elements_text(selection) kind where kind is null or kind not in ('banner', 'logo'))
        or (retain_banner and submission.banner_media_id is null)
        or (retain_logo and submission.logo_media_id is null)
        or (target_game is null and (retain_banner or retain_logo)) then
        raise sqlstate 'LQ007';
    end if;

    if retain_banner or retain_logo then
        update social_private.community_games g
        set banner_media_id = case when retain_banner then submission.banner_media_id else g.banner_media_id end,
            logo_media_id = case when retain_logo then submission.logo_media_id else g.logo_media_id end
        where g.id = target_game
            and (not retain_banner or g.banner_media_id is null)
            and (not retain_logo or g.logo_media_id is null);
        if not found then raise sqlstate 'LQ008'; end if;
    end if;

    update social_private.community_media m set state = 'deleting', purge_after = statement_timestamp()
    where m.state = 'live'
        and ((not retain_banner and m.id = submission.banner_media_id) or (not retain_logo and m.id = submission.logo_media_id));
end;
$$;

revoke all on function social_private.read_catalogue_artwork(uuid, text, boolean),
    social_private.moderate_catalogue_artwork(social_private.community_game_submissions, uuid, jsonb)
    from public, anon, authenticated;
grant execute on function social_private.read_catalogue_artwork(uuid, text, boolean),
    social_private.moderate_catalogue_artwork(social_private.community_game_submissions, uuid, jsonb)
    to service_role;
