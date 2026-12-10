create table social_private.community_share_events (
    id uuid primary key default gen_random_uuid(),
    relationship_id uuid not null references social_private.friendships (id) on delete cascade,
    sender_id uuid not null,
    recipient_id uuid not null,
    post_id uuid references social_private.community_posts (id) on delete cascade,
    review_id uuid references social_private.community_reviews (id) on delete cascade,
    shared_at timestamptz not null,
    check (sender_id <> recipient_id),
    check (num_nonnulls(post_id, review_id) = 1),
    unique nulls not distinct (relationship_id, sender_id, post_id, review_id)
);

create index community_share_events_recipient on social_private.community_share_events (recipient_id, shared_at desc, id desc);
create index community_share_events_expiry on social_private.community_share_events (shared_at, id);
create index community_share_events_post on social_private.community_share_events (post_id) where post_id is not null;
create index community_share_events_review on social_private.community_share_events (review_id) where review_id is not null;

alter table social_private.community_share_events enable row level security;
revoke all on social_private.community_share_events from public, anon, authenticated, service_role;
grant select, insert, update (id, shared_at) on social_private.community_share_events to service_role;

create function social_private.prune_community_share_events() returns void
language sql security invoker set search_path = '' as $$
    with expired as (
        select id from social_private.community_share_events
        where shared_at <= statement_timestamp() - interval '7 days'
        order by shared_at, id
        limit 1000
        for update skip locked
    )
    delete from social_private.community_share_events event using expired
    where event.id = expired.id;
$$;

create function public.loosey_shares_v1(command jsonb) returns jsonb
language plpgsql security invoker set search_path = '' as $$
declare
    request_at timestamptz := statement_timestamp();
    cutoff timestamptz := request_at - interval '7 days';
    admission jsonb := social_private.admit_community(command, request_at);
    actor uuid := (admission ->> 'actor')::uuid;
    action text := command ->> 'action';
    kind text := command ->> 'kind';
    relationship uuid;
    recipient uuid;
    item uuid;
    retry_after integer;
    events jsonb;
begin
    if actor is null then return admission; end if;

    if action = 'list' then
        select coalesce(jsonb_agg(recent.notice order by recent.shared_at desc, recent.id desc), '[]'::jsonb)
        into events from (
            select event.id, event.shared_at, jsonb_build_object(
                'id', event.id, 'gameId', coalesce(post.game_id, review.game_id),
                'postId', coalesce(event.post_id, event.review_id),
                'kind', case when event.post_id is null then 'review' else 'post' end,
                'username', sender.username
            ) as notice
            from social_private.community_share_events event
            join social_private.friendships friendship on friendship.id = event.relationship_id
                and friendship.lower_account = least(event.sender_id, event.recipient_id)
                and friendship.higher_account = greatest(event.sender_id, event.recipient_id)
                and friendship.accepted_at is not null
            join social_private.accounts sender on sender.id = event.sender_id
            left join social_private.community_posts post on post.id = event.post_id
            left join social_private.community_reviews review on review.id = event.review_id
            where event.recipient_id = actor and event.shared_at > cutoff
                and ((post.id is not null
                        and social_private.can_view_community_audience(post.visibility, post.owner_id, actor)
                        and social_private.can_view_community_audience(post.visibility, post.owner_id, event.sender_id))
                    or (review.id is not null
                        and social_private.can_view_review(review, actor)
                        and social_private.can_view_review(review, event.sender_id)))
            order by event.shared_at desc, event.id desc
            limit 100
        ) recent;
        return jsonb_build_object('status', 200, 'events', events);
    end if;

    if action is distinct from 'send' then
        return jsonb_build_object('status', 422, 'error', 'invalid_community_action');
    end if;
    retry_after := social_private.spend_bucket('community:share', actor::text, 30, request_at);
    if retry_after > 0 then return jsonb_build_object('status', 429, 'retryAfter', retry_after); end if;

    begin
        relationship := (command ->> 'relationshipId')::uuid;
        item := (command ->> 'postId')::uuid;
    exception when invalid_text_representation then
        return jsonb_build_object('status', 422, 'error', 'invalid_community_share');
    end;
    if relationship is null or item is null or not coalesce(kind in ('post', 'review'), false) then
        return jsonb_build_object('status', 422, 'error', 'invalid_community_share');
    end if;

    select case when friendship.lower_account = actor then friendship.higher_account else friendship.lower_account end
    into recipient from social_private.friendships friendship
    where friendship.id = relationship and actor in (friendship.lower_account, friendship.higher_account)
        and friendship.accepted_at is not null
    for share;
    if recipient is null then return jsonb_build_object('status', 404, 'error', 'community_share_not_found'); end if;

    if kind = 'post' then
        perform 1 from social_private.community_posts post where post.id = item
            and social_private.can_view_community_audience(post.visibility, post.owner_id, actor)
            and social_private.can_view_community_audience(post.visibility, post.owner_id, recipient)
        for share;
    else
        perform 1 from social_private.community_reviews review where review.id = item
            and social_private.can_view_review(review, actor)
            and social_private.can_view_review(review, recipient)
        for share;
    end if;
    if not found then return jsonb_build_object('status', 404, 'error', 'community_share_not_found'); end if;

    insert into social_private.community_share_events as event (relationship_id, sender_id, recipient_id, post_id, review_id, shared_at)
    values (relationship, actor, recipient, case when kind = 'post' then item end, case when kind = 'review' then item end, request_at)
    on conflict (relationship_id, sender_id, post_id, review_id) do update
    set id = excluded.id, shared_at = excluded.shared_at
    where event.shared_at <= cutoff;

    return jsonb_build_object('status', 204);
end;
$$;

revoke all on function social_private.prune_community_share_events() from public, anon, authenticated, service_role;
revoke all on function public.loosey_shares_v1(jsonb) from public, anon, authenticated, service_role;
grant execute on function public.loosey_shares_v1(jsonb) to service_role;
