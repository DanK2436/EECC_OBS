-- ==============================================================================
-- Fil du direct : ce qui doit faire sonner les téléphones EECC TV
--
-- EECC TV garde un service Android toujours actif (sans Firebase) qui écoute
-- cette table en temps réel (Supabase Realtime) et, si la connexion tombe,
-- l'interroge régulièrement avec get_live_feed().
--
-- La table est remplie par la base elle-même, seulement quand il se passe
-- quelque chose :
--   - live_started : le direct commence (studio_live passe à « en direct ») ;
--   - live_ended   : le direct est terminé par la régie ;
--   - message      : nouveau message publié sur le direct (content_comments, type 'live') ;
--   - image        : nouvelle image publiée pendant le direct (album_photos).
--
-- Les téléphones n'écoutent pas studio_live directement : la régie y écrit un
-- battement de cœur toutes les 10 s, ce qui réveillerait chaque téléphone
-- toutes les 10 s pendant tout le culte.
-- ==============================================================================

create table if not exists public.live_feed (
    id bigint generated always as identity primary key,
    created_at timestamptz not null default now(),
    kind text not null check (kind in ('live_started', 'live_ended', 'message', 'image')),
    title text not null default '',
    body text not null default ''
);

create index if not exists live_feed_created_at_idx on public.live_feed (created_at desc);

alter table public.live_feed enable row level security;

drop policy if exists "Lecture du fil du direct" on public.live_feed;
create policy "Lecture du fil du direct"
on public.live_feed
for select
to anon, authenticated
using (true);

-- Seule la base écrit dans le fil (déclencheurs ci-dessous).
revoke insert, update, delete, truncate on table public.live_feed from anon, authenticated;
grant select on table public.live_feed to anon, authenticated;

-- ------------------------------------------------------------------------------
-- Le direct est-il à l'antenne ? Même règle que get_studio_live() : annoncé,
-- avec un flux, et un battement de cœur reçu il y a moins de 45 s.
-- ------------------------------------------------------------------------------
create or replace function public.studio_live_is_on()
returns boolean
language sql
stable
security definer
set search_path = public
as $$
    select coalesce((
        select s.is_live and s.playback_url is not null and s.updated_at > now() - interval '45 seconds'
        from public.studio_live s
        where s.id = 1
    ), false);
$$;

revoke all on function public.studio_live_is_on() from public;
grant execute on function public.studio_live_is_on() to anon, authenticated;

-- ------------------------------------------------------------------------------
-- Début et fin du direct
-- ------------------------------------------------------------------------------
create or replace function public.live_feed_on_studio_live()
returns trigger
language plpgsql
security definer
set search_path = public
as $$
declare
    was_on boolean := false;
    last_kind text;
    last_at timestamptz;
begin
    begin
        if tg_op = 'UPDATE' then
            was_on := old.is_live
                and old.playback_url is not null
                and old.updated_at > now() - interval '45 seconds';
        end if;

        if new.is_live and new.playback_url is not null and not was_on then
            -- Une seule annonce par culte : pas de nouvelle annonce si la régie
            -- relance la diffusion ou après une coupure réseau, tant que le
            -- direct précédent n'a pas été terminé (ou date de plus de 4 h),
            -- et jamais deux annonces à moins de 15 minutes d'écart.
            select f.kind, f.created_at into last_kind, last_at
            from public.live_feed f
            where f.kind in ('live_started', 'live_ended')
            order by f.id desc
            limit 1;

            if last_kind is null
               or (last_kind = 'live_ended' and last_at < now() - interval '15 minutes')
               or last_at < now() - interval '4 hours' then
                insert into public.live_feed (kind, title, body)
                values (
                    'live_started',
                    left(coalesce(nullif(new.title, ''), 'Culte en direct'), 180),
                    left(coalesce(new.speaker, ''), 120)
                );
            end if;

            -- Le fil ne garde qu'une semaine d'historique.
            delete from public.live_feed where created_at < now() - interval '7 days';
        elsif tg_op = 'UPDATE' and old.is_live and not new.is_live then
            insert into public.live_feed (kind) values ('live_ended');
        end if;
    exception when others then
        -- Le fil du direct ne doit jamais empêcher la publication du direct.
        raise warning 'live_feed (studio_live) : %', sqlerrm;
    end;
    return null;
end;
$$;

drop trigger if exists live_feed_studio_live on public.studio_live;
create trigger live_feed_studio_live
after insert or update on public.studio_live
for each row execute function public.live_feed_on_studio_live();

-- ------------------------------------------------------------------------------
-- Messages publiés sur le direct
-- ------------------------------------------------------------------------------
create or replace function public.live_feed_on_comment()
returns trigger
language plpgsql
security definer
set search_path = public
as $$
begin
    begin
        if new.content_type = 'live' and not new.is_hidden and public.studio_live_is_on() then
            insert into public.live_feed (kind, title, body)
            values ('message', left(coalesce(new.author_name, ''), 80), left(coalesce(new.comment_text, ''), 200));
        end if;
    exception when others then
        raise warning 'live_feed (message) : %', sqlerrm;
    end;
    return null;
end;
$$;

drop trigger if exists live_feed_comment on public.content_comments;
create trigger live_feed_comment
after insert on public.content_comments
for each row execute function public.live_feed_on_comment();

-- ------------------------------------------------------------------------------
-- Images publiées pendant le direct
-- ------------------------------------------------------------------------------
create or replace function public.live_feed_on_photo()
returns trigger
language plpgsql
security definer
set search_path = public
as $$
declare
    album_title text;
begin
    begin
        if new.is_published and public.studio_live_is_on() then
            select a.title into album_title from public.photo_albums a where a.id = new.album_id;
            insert into public.live_feed (kind, title, body)
            values ('image', left(coalesce(album_title, ''), 120), left(coalesce(new.caption, ''), 200));
        end if;
    exception when others then
        raise warning 'live_feed (image) : %', sqlerrm;
    end;
    return null;
end;
$$;

drop trigger if exists live_feed_photo on public.album_photos;
create trigger live_feed_photo
after insert on public.album_photos
for each row execute function public.live_feed_on_photo();

-- ------------------------------------------------------------------------------
-- Rattrapage par interrogation (quand la connexion temps réel est coupée).
-- Renvoie les entrées après p_after_id, des 3 dernières heures seulement,
-- avec leur âge en secondes calculé par le serveur.
-- ------------------------------------------------------------------------------
create or replace function public.get_live_feed(p_after_id bigint default 0)
returns table (id bigint, kind text, title text, body text, age_seconds integer)
language sql
stable
security definer
set search_path = public
as $$
    select f.id, f.kind, f.title, f.body,
           greatest(0, extract(epoch from now() - f.created_at))::integer
    from public.live_feed f
    where f.id > coalesce(p_after_id, 0)
      and f.created_at > now() - interval '3 hours'
    order by f.id
    limit 100;
$$;

revoke all on function public.get_live_feed(bigint) from public;
grant execute on function public.get_live_feed(bigint) to anon, authenticated;

-- ------------------------------------------------------------------------------
-- Temps réel
-- ------------------------------------------------------------------------------
do $$
begin
    alter publication supabase_realtime add table public.live_feed;
exception
    when duplicate_object then null;
    when undefined_object then null;
end $$;
