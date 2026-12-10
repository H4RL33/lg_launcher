select cron.schedule(
    'loosey-social-expire-community-shares',
    '* * * * *',
    $$select social_private.prune_community_share_events()$$
);
