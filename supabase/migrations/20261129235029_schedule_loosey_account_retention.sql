create extension if not exists pg_cron with schema pg_catalog;

select cron.schedule(
    'loosey-social-expire-accounts',
    '* * * * *',
    $$select social_private.prune_expired()$$
);
