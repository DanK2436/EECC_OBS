-- ==============================================================================
-- Direct fiable et replays des plateformes tierces
--
-- 1. Battement de cœur du direct : tant qu'EECC Studio diffuse, il appelle
--    studio_live_heartbeat() toutes les 10 s. Si la régie se ferme, plante ou
--    perd Internet, le direct n'est plus annoncé dans EECC TV au bout de 45 s
--    (avant, il restait « En direct » avec un écran noir).
-- 2. get_studio_live() : l'état du direct tel que les téléphones doivent le voir,
--    calculé avec l'horloge du serveur (pas celle du téléphone).
-- 3. studio_publish_replay() / studio_delete_replay() : la régie publie les liens
--    YouTube, Facebook, TikTok ou Vimeo des cultes terminés ; EECC TV les affiche
--    dans « Replays » et les ouvre dans l'application de la plateforme.
-- ==============================================================================

create or replace function public.studio_live_heartbeat(p_secret text)
returns boolean
language plpgsql
security definer
set search_path = public
as $$
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    update public.studio_live
    set updated_at = now()
    where id = 1 and is_live;

    return found;
end;
$$;

revoke all on function public.studio_live_heartbeat(text) from public;
grant execute on function public.studio_live_heartbeat(text) to anon, authenticated;

-- Délai sans battement de cœur au-delà duquel le direct est considéré comme coupé.
create or replace function public.get_studio_live()
returns table (
    id integer,
    is_live boolean,
    title text,
    speaker text,
    theme text,
    playback_url text,
    updated_at timestamptz,
    stale boolean
)
language sql
stable
security definer
set search_path = public
as $$
    select
        s.id,
        s.is_live and s.playback_url is not null and s.updated_at > now() - interval '45 seconds',
        s.title,
        s.speaker,
        s.theme,
        s.playback_url,
        s.updated_at,
        s.is_live and s.updated_at <= now() - interval '45 seconds'
    from public.studio_live s
    where s.id = 1;
$$;

revoke all on function public.get_studio_live() from public;
grant execute on function public.get_studio_live() to anon, authenticated;

-- ------------------------------------------------------------------------------
-- Replays des plateformes tierces
-- ------------------------------------------------------------------------------

create or replace function public.replay_platform_from_url(p_url text)
returns replay_platform
language sql
immutable
as $$
    select case
        when p_url ~* '(^|[/.])(youtube\.com|youtu\.be)(/|$|:)' then 'youtube'::replay_platform
        when p_url ~* '(^|[/.])(facebook\.com|fb\.watch|fb\.com)(/|$|:)' then 'facebook'::replay_platform
        when p_url ~* '(^|[/.])tiktok\.com(/|$|:)' then 'tiktok'::replay_platform
        when p_url ~* '(^|[/.])vimeo\.com(/|$|:)' then 'vimeo'::replay_platform
        else 'other'::replay_platform
    end;
$$;

create or replace function public.studio_publish_replay(
    p_secret text,
    p_url text,
    p_title text default '',
    p_speaker text default ''
)
returns uuid
language plpgsql
security definer
set search_path = public
as $$
declare
    clean_url text := btrim(coalesce(p_url, ''));
    clean_title text := left(btrim(coalesce(p_title, '')), 180);
    target_event uuid;
    replay_id uuid;
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    if clean_url !~* '^https://[^ ]+$' then
        raise exception 'Lien de replay invalide : il doit commencer par https://';
    end if;

    -- Un même lien n'est enregistré qu'une fois.
    select r.id into replay_id from public.platform_replays r where r.url = clean_url limit 1;
    if replay_id is not null then
        update public.platform_replays
        set availability_status = 'available', last_checked_at = now(), updated_at = now()
        where id = replay_id;
        return replay_id;
    end if;

    -- Les liens d'un même culte (YouTube + Facebook…) se rangent sous le même événement.
    if clean_title = '' then
        select e.id into target_event
        from public.events e
        where e.status in ('live', 'ended')
        order by e.start_time desc
        limit 1;
    else
        select e.id into target_event
        from public.events e
        where lower(e.title) = lower(clean_title)
          and e.start_time > now() - interval '7 days'
        order by e.start_time desc
        limit 1;
    end if;

    if target_event is null then
        insert into public.events (title, description, start_time, status, event_type)
        values (
            coalesce(nullif(clean_title, ''), 'Culte EECC'),
            nullif(left(btrim(coalesce(p_speaker, '')), 120), ''),
            now(),
            'ended',
            'worship_service'
        )
        returning id into target_event;
    end if;

    insert into public.platform_replays (event_id, platform, url, availability_status, last_checked_at)
    values (target_event, public.replay_platform_from_url(clean_url), clean_url, 'available', now())
    returning id into replay_id;

    return replay_id;
end;
$$;

revoke all on function public.studio_publish_replay(text, text, text, text) from public;
grant execute on function public.studio_publish_replay(text, text, text, text) to anon, authenticated;

create or replace function public.studio_delete_replay(p_secret text, p_id uuid)
returns boolean
language plpgsql
security definer
set search_path = public
as $$
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    delete from public.platform_replays where id = p_id;
    return found;
end;
$$;

revoke all on function public.studio_delete_replay(text, uuid) from public;
grant execute on function public.studio_delete_replay(text, uuid) to anon, authenticated;

-- Les ouvertures de replays comptent dans les statistiques de l'admin, comme les autres contenus.
alter table public.content_views drop constraint if exists content_views_content_type_check;
alter table public.content_views add constraint content_views_content_type_check
    check (content_type in ('live', 'podcast', 'audio_summary', 'sermon_text', 'short_video', 'replay'));

-- EECC TV rafraîchit la liste des replays dès qu'un lien est ajouté ou retiré.
do $$
begin
    alter publication supabase_realtime add table public.platform_replays;
exception
    when duplicate_object then null;
    when undefined_object then null;
end $$;
