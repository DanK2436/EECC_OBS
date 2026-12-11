-- ==============================================================================
-- EECC Ecosystem - Migration 20261211000000 : Améliorations Écosystème EECC
-- Couvre :
--   1. Appairage Caméra via Routeur & Supabase (camera_router_sessions / devices)
--   2. Analytiques Vues & Commentaires (content_views / content_comments)
--   3. Surlignage & Favoris Bibliques (user_bible_bookmarks / user_bible_highlights)
--   4. Comptes utilisateurs & OTP d'inscription (profiles + app_ecosystem_config)
--   5. Trésorerie Admin & Devises Maishapay (donations / treasury_settings / OTP admin)
-- ==============================================================================

-- ------------------------------------------------------------------------------
-- 1. APPAIRAGE CAMÉRA VIA ROUTEUR & SUPABASE (EECC Studio <-> EECC CAM)
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.camera_router_sessions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_code TEXT UNIQUE NOT NULL,
    session_token_hash TEXT NOT NULL,
    studio_name TEXT NOT NULL DEFAULT 'EECC Studio',
    studio_host TEXT NOT NULL,
    router_gateway TEXT,
    router_port INTEGER NOT NULL DEFAULT 8089,
    max_cameras INTEGER NOT NULL DEFAULT 32,
    is_active BOOLEAN NOT NULL DEFAULT true,
    expires_at TIMESTAMPTZ NOT NULL DEFAULT (NOW() + INTERVAL '24 hours'),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.camera_router_devices (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    session_id UUID NOT NULL REFERENCES public.camera_router_sessions(id) ON DELETE CASCADE,
    device_id TEXT NOT NULL,
    device_name TEXT NOT NULL,
    platform TEXT DEFAULT 'mobile',
    local_ip TEXT,
    stream_url TEXT,
    is_connected BOOLEAN NOT NULL DEFAULT true,
    is_muted BOOLEAN NOT NULL DEFAULT false,
    video_settings JSONB NOT NULL DEFAULT '{}'::jsonb,
    last_heartbeat_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (session_id, device_id)
);

CREATE INDEX IF NOT EXISTS idx_camera_router_sessions_active
    ON public.camera_router_sessions(is_active, expires_at DESC);
CREATE INDEX IF NOT EXISTS idx_camera_router_devices_session
    ON public.camera_router_devices(session_id, is_connected);

ALTER TABLE public.camera_router_sessions ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.camera_router_devices ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Lecture sessions routeur actives" ON public.camera_router_sessions;
CREATE POLICY "Lecture sessions routeur actives"
ON public.camera_router_sessions FOR SELECT
USING (is_active = true);

DROP POLICY IF EXISTS "Lecture appareils routeur" ON public.camera_router_devices;
CREATE POLICY "Lecture appareils routeur"
ON public.camera_router_devices FOR SELECT
USING (true);

-- RPC Studio : créer ou mettre à jour la session routeur active
CREATE OR REPLACE FUNCTION public.studio_upsert_router_session(
    p_secret TEXT,
    p_session_code TEXT,
    p_session_token TEXT,
    p_studio_name TEXT,
    p_studio_host TEXT,
    p_router_gateway TEXT,
    p_router_port INTEGER DEFAULT 8089,
    p_max_cameras INTEGER DEFAULT 32
)
RETURNS public.camera_router_sessions
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, extensions
AS $$
DECLARE
    v_row public.camera_router_sessions;
BEGIN
    IF NOT public.studio_secret_ok(p_secret) THEN
        RAISE EXCEPTION 'Secret de régie refusé';
    END IF;

    UPDATE public.camera_router_sessions
    SET is_active = false, updated_at = NOW()
    WHERE is_active = true AND session_code <> p_session_code;

    INSERT INTO public.camera_router_sessions (
        session_code,
        session_token_hash,
        studio_name,
        studio_host,
        router_gateway,
        router_port,
        max_cameras,
        is_active,
        expires_at,
        updated_at
    ) VALUES (
        p_session_code,
        encode(digest(coalesce(p_session_token, ''), 'sha256'), 'hex'),
        coalesce(nullif(p_studio_name, ''), 'EECC Studio'),
        coalesce(nullif(p_studio_host, ''), '0.0.0.0'),
        nullif(p_router_gateway, ''),
        coalesce(p_router_port, 8089),
        greatest(1, coalesce(p_max_cameras, 32)),
        true,
        NOW() + INTERVAL '24 hours',
        NOW()
    )
    ON CONFLICT (session_code) DO UPDATE SET
        session_token_hash = EXCLUDED.session_token_hash,
        studio_name = EXCLUDED.studio_name,
        studio_host = EXCLUDED.studio_host,
        router_gateway = EXCLUDED.router_gateway,
        router_port = EXCLUDED.router_port,
        max_cameras = EXCLUDED.max_cameras,
        is_active = true,
        expires_at = NOW() + INTERVAL '24 hours',
        updated_at = NOW()
    RETURNING * INTO v_row;

    RETURN v_row;
END;
$$;

-- RPC Caméra Mobile : rejoindre ou rafraîchir une session routeur via QR Code
CREATE OR REPLACE FUNCTION public.camera_join_router_session(
    p_session_code TEXT,
    p_session_token TEXT,
    p_device_id TEXT,
    p_device_name TEXT,
    p_platform TEXT DEFAULT 'mobile',
    p_local_ip TEXT DEFAULT NULL,
    p_stream_url TEXT DEFAULT NULL,
    p_video_settings JSONB DEFAULT '{}'::jsonb,
    p_is_muted BOOLEAN DEFAULT false
)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, extensions
AS $$
DECLARE
    v_session public.camera_router_sessions;
    v_device public.camera_router_devices;
    v_token_hash TEXT;
BEGIN
    SELECT * INTO v_session
    FROM public.camera_router_sessions
    WHERE session_code = p_session_code
      AND is_active = true
      AND expires_at > NOW()
    LIMIT 1;

    IF v_session.id IS NULL THEN
        RAISE EXCEPTION 'Session routeur introuvable ou expirée';
    END IF;

    v_token_hash := encode(digest(coalesce(p_session_token, ''), 'sha256'), 'hex');
    IF v_session.session_token_hash <> v_token_hash THEN
        RAISE EXCEPTION 'Jeton de session caméra invalide';
    END IF;

    INSERT INTO public.camera_router_devices (
        session_id,
        device_id,
        device_name,
        platform,
        local_ip,
        stream_url,
        is_connected,
        is_muted,
        video_settings,
        last_heartbeat_at,
        updated_at
    ) VALUES (
        v_session.id,
        p_device_id,
        coalesce(nullif(p_device_name, ''), 'EECC Cam'),
        coalesce(nullif(p_platform, ''), 'mobile'),
        p_local_ip,
        p_stream_url,
        true,
        coalesce(p_is_muted, false),
        coalesce(p_video_settings, '{}'::jsonb),
        NOW(),
        NOW()
    )
    ON CONFLICT (session_id, device_id) DO UPDATE SET
        device_name = EXCLUDED.device_name,
        platform = EXCLUDED.platform,
        local_ip = coalesce(EXCLUDED.local_ip, camera_router_devices.local_ip),
        stream_url = coalesce(EXCLUDED.stream_url, camera_router_devices.stream_url),
        is_connected = true,
        is_muted = EXCLUDED.is_muted,
        video_settings = EXCLUDED.video_settings,
        last_heartbeat_at = NOW(),
        updated_at = NOW()
    RETURNING * INTO v_device;

    RETURN jsonb_build_object(
        'session_id', v_session.id,
        'session_code', v_session.session_code,
        'studio_name', v_session.studio_name,
        'studio_host', v_session.studio_host,
        'router_gateway', v_session.router_gateway,
        'router_port', v_session.router_port,
        'device_row_id', v_device.id,
        'connected', true
    );
END;
$$;

REVOKE ALL ON FUNCTION public.studio_upsert_router_session(TEXT, TEXT, TEXT, TEXT, TEXT, TEXT, INTEGER, INTEGER) FROM PUBLIC;
REVOKE ALL ON FUNCTION public.camera_join_router_session(TEXT, TEXT, TEXT, TEXT, TEXT, TEXT, TEXT, JSONB, BOOLEAN) FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.studio_upsert_router_session(TEXT, TEXT, TEXT, TEXT, TEXT, TEXT, INTEGER, INTEGER) TO anon, authenticated;
GRANT EXECUTE ON FUNCTION public.camera_join_router_session(TEXT, TEXT, TEXT, TEXT, TEXT, TEXT, TEXT, JSONB, BOOLEAN) TO anon, authenticated;

-- ------------------------------------------------------------------------------
-- 2. VUES, COMMENTAIRES & ANALYTIQUES DES CONTENUS (Live, Podcast, Audio, Texte)
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.content_views (
    id BIGSERIAL PRIMARY KEY,
    content_type TEXT NOT NULL CHECK (content_type IN ('live', 'podcast', 'audio_summary', 'sermon_text', 'short_video')),
    content_id TEXT NOT NULL,
    content_title TEXT NOT NULL DEFAULT '',
    user_id UUID REFERENCES public.profiles(id) ON DELETE SET NULL,
    viewer_key TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_content_views_target ON public.content_views(content_type, content_id, created_at DESC);
CREATE INDEX IF NOT EXISTS idx_content_views_created ON public.content_views(created_at DESC);

CREATE TABLE IF NOT EXISTS public.content_comments (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    content_type TEXT NOT NULL CHECK (content_type IN ('live', 'podcast', 'audio_summary', 'sermon_text', 'short_video')),
    content_id TEXT NOT NULL,
    content_title TEXT NOT NULL DEFAULT '',
    user_id UUID NOT NULL REFERENCES public.profiles(id) ON DELETE CASCADE,
    author_name TEXT NOT NULL,
    comment_text TEXT NOT NULL CHECK (length(trim(comment_text)) > 0),
    is_hidden BOOLEAN NOT NULL DEFAULT false,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_content_comments_target ON public.content_comments(content_type, content_id, created_at DESC);

ALTER TABLE public.content_views ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.content_comments ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Lecture publique vues" ON public.content_views;
CREATE POLICY "Lecture publique vues"
ON public.content_views FOR SELECT USING (true);

DROP POLICY IF EXISTS "Insertion vues" ON public.content_views;
CREATE POLICY "Insertion vues"
ON public.content_views FOR INSERT
WITH CHECK (user_id IS NULL OR auth.uid() = user_id);

DROP POLICY IF EXISTS "Lecture publique commentaires" ON public.content_comments;
CREATE POLICY "Lecture publique commentaires"
ON public.content_comments FOR SELECT
USING (is_hidden = false OR public.is_admin() OR auth.uid() = user_id);

DROP POLICY IF EXISTS "Ajout commentaire utilisateur connecté" ON public.content_comments;
CREATE POLICY "Ajout commentaire utilisateur connecté"
ON public.content_comments FOR INSERT TO authenticated
WITH CHECK (auth.uid() = user_id);

DROP POLICY IF EXISTS "Suppression propre commentaire" ON public.content_comments;
CREATE POLICY "Suppression propre commentaire"
ON public.content_comments FOR DELETE TO authenticated
USING (auth.uid() = user_id OR public.is_admin());

DROP POLICY IF EXISTS "Admin modération commentaires" ON public.content_comments;
CREATE POLICY "Admin modération commentaires"
ON public.content_comments FOR UPDATE TO authenticated
USING (public.is_admin() OR auth.uid() = user_id);

-- RPC pour enregistrer une vue de manière simple et sûre
CREATE OR REPLACE FUNCTION public.record_content_view(
    p_content_type TEXT,
    p_content_id TEXT,
    p_content_title TEXT DEFAULT '',
    p_viewer_key TEXT DEFAULT NULL
)
RETURNS VOID
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
BEGIN
    INSERT INTO public.content_views (content_type, content_id, content_title, user_id, viewer_key)
    VALUES (
        p_content_type,
        p_content_id,
        left(coalesce(p_content_title, ''), 200),
        auth.uid(),
        nullif(left(coalesce(p_viewer_key, ''), 120), '')
    );
END;
$$;

GRANT EXECUTE ON FUNCTION public.record_content_view(TEXT, TEXT, TEXT, TEXT) TO anon, authenticated;

-- RPC Statistiques globales pour EECC Studio (Trésorerie & Admin)
CREATE OR REPLACE FUNCTION public.get_studio_analytics(p_days INTEGER DEFAULT 30)
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_days INTEGER := greatest(1, least(365, coalesce(p_days, 30)));
    v_total_users BIGINT;
    v_verified_users BIGINT;
    v_live_viewers_24h BIGINT;
    v_total_views BIGINT;
    v_total_comments BIGINT;
    v_signups_daily JSONB;
    v_content_stats JSONB;
    v_donations_by_currency JSONB;
    v_donations_daily JSONB;
BEGIN
    IF NOT (public.is_treasurer() OR public.is_admin()) THEN
        RAISE EXCEPTION 'Accès refusé (Rôle Admin ou Trésorier requis)';
    END IF;

    SELECT count(*), count(*) FILTER (WHERE coalesce(otp_verified, false) = true)
    INTO v_total_users, v_verified_users
    FROM public.profiles;

    SELECT count(DISTINCT coalesce(user_id::text, viewer_key, id::text))
    INTO v_live_viewers_24h
    FROM public.content_views
    WHERE content_type = 'live' AND created_at >= NOW() - INTERVAL '24 hours';

    SELECT count(*) INTO v_total_views FROM public.content_views;
    SELECT count(*) INTO v_total_comments FROM public.content_comments WHERE is_hidden = false;

    SELECT coalesce(jsonb_agg(row_to_json(t) ORDER BY t.day), '[]'::jsonb)
    INTO v_signups_daily
    FROM (
        SELECT to_char(created_at::date, 'YYYY-MM-DD') AS day, count(*)::bigint AS count
        FROM public.profiles
        WHERE created_at >= NOW() - (v_days || ' days')::interval
        GROUP BY created_at::date
    ) t;

    SELECT coalesce(jsonb_agg(row_to_json(t)), '[]'::jsonb)
    INTO v_content_stats
    FROM (
        WITH v AS (
            SELECT content_type, content_id, max(nullif(content_title, '')) AS title, count(*)::bigint AS views
            FROM public.content_views
            GROUP BY content_type, content_id
        ),
        c AS (
            SELECT content_type, content_id, max(nullif(content_title, '')) AS title, count(*)::bigint AS comments
            FROM public.content_comments
            WHERE is_hidden = false
            GROUP BY content_type, content_id
        )
        SELECT
            coalesce(v.content_type, c.content_type) AS content_type,
            coalesce(v.content_id, c.content_id) AS content_id,
            coalesce(v.title, c.title, coalesce(v.content_id, c.content_id)) AS content_title,
            coalesce(v.views, 0)::bigint AS views,
            coalesce(c.comments, 0)::bigint AS comments
        FROM v
        FULL OUTER JOIN c ON v.content_type = c.content_type AND v.content_id = c.content_id
        ORDER BY (coalesce(v.views, 0) + coalesce(c.comments, 0)) DESC
        LIMIT 100
    ) t;

    SELECT coalesce(jsonb_agg(row_to_json(t)), '[]'::jsonb)
    INTO v_donations_by_currency
    FROM (
        SELECT
            currency,
            coalesce(sum(amount) FILTER (WHERE status = 'confirmed'), 0)::numeric(14,2) AS confirmed_total,
            coalesce(sum(amount) FILTER (WHERE status = 'pending'), 0)::numeric(14,2) AS pending_total,
            count(*) FILTER (WHERE status = 'confirmed')::bigint AS confirmed_count
        FROM public.donations
        GROUP BY currency
        ORDER BY currency
    ) t;

    SELECT coalesce(jsonb_agg(row_to_json(t) ORDER BY t.day), '[]'::jsonb)
    INTO v_donations_daily
    FROM (
        SELECT
            to_char(created_at::date, 'YYYY-MM-DD') AS day,
            currency,
            coalesce(sum(amount), 0)::numeric(14,2) AS total,
            count(*)::bigint AS count
        FROM public.donations
        WHERE status = 'confirmed' AND created_at >= NOW() - (v_days || ' days')::interval
        GROUP BY created_at::date, currency
    ) t;

    RETURN jsonb_build_object(
        'total_users', coalesce(v_total_users, 0),
        'verified_users', coalesce(v_verified_users, 0),
        'live_viewers_24h', coalesce(v_live_viewers_24h, 0),
        'total_views', coalesce(v_total_views, 0),
        'total_comments', coalesce(v_total_comments, 0),
        'signups_daily', v_signups_daily,
        'content_stats', v_content_stats,
        'donations_by_currency', v_donations_by_currency,
        'donations_daily', v_donations_daily
    );
END;
$$;

GRANT EXECUTE ON FUNCTION public.get_studio_analytics(INTEGER) TO authenticated;

-- ------------------------------------------------------------------------------
-- 3. FAVORIS & SURLIGNAGES BIBLIQUES
-- ------------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS public.user_bible_bookmarks (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID NOT NULL REFERENCES auth.users(id) ON DELETE CASCADE,
    book TEXT NOT NULL,
    chapter INTEGER NOT NULL,
    verse INTEGER NOT NULL,
    note TEXT,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (user_id, book, chapter, verse)
);

CREATE TABLE IF NOT EXISTS public.user_bible_highlights (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID NOT NULL REFERENCES auth.users(id) ON DELETE CASCADE,
    book TEXT NOT NULL,
    chapter INTEGER NOT NULL,
    verse INTEGER NOT NULL,
    color_hex TEXT NOT NULL DEFAULT '#FEF08A',
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    UNIQUE (user_id, book, chapter, verse)
);

ALTER TABLE public.user_bible_bookmarks ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.user_bible_highlights ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Gestion propres favoris bibliques" ON public.user_bible_bookmarks;
CREATE POLICY "Gestion propres favoris bibliques"
ON public.user_bible_bookmarks FOR ALL TO authenticated
USING (auth.uid() = user_id)
WITH CHECK (auth.uid() = user_id);

DROP POLICY IF EXISTS "Gestion propres surlignages bibliques" ON public.user_bible_highlights;
CREATE POLICY "Gestion propres surlignages bibliques"
ON public.user_bible_highlights FOR ALL TO authenticated
USING (auth.uid() = user_id)
WITH CHECK (auth.uid() = user_id);

-- ------------------------------------------------------------------------------
-- 4. COMPTES UTILISATEURS, OTP D'INSCRIPTION & CONFIGURATION ÉCOSYSTÈME
-- ------------------------------------------------------------------------------
ALTER TABLE public.profiles
    ADD COLUMN IF NOT EXISTS otp_verified BOOLEAN NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS otp_verified_at TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS registration_otp_hash TEXT,
    ADD COLUMN IF NOT EXISTS registration_otp_salt TEXT,
    ADD COLUMN IF NOT EXISTS registration_otp_expires_at TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS registration_otp_attempts INTEGER NOT NULL DEFAULT 0;

CREATE OR REPLACE FUNCTION public.handle_new_user()
RETURNS TRIGGER AS $$
BEGIN
    INSERT INTO public.profiles (id, display_name, email, phone, otp_verified)
    VALUES (
        NEW.id,
        COALESCE(NEW.raw_user_meta_data->>'display_name', split_part(NEW.email, '@', 1)),
        NEW.email,
        NEW.raw_user_meta_data->>'phone',
        false
    )
    ON CONFLICT (id) DO NOTHING;

    INSERT INTO public.user_roles (user_id, role)
    VALUES (NEW.id, 'fidele')
    ON CONFLICT (user_id, role) DO NOTHING;

    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TABLE IF NOT EXISTS public.app_ecosystem_config (
    id INTEGER PRIMARY KEY DEFAULT 1 CHECK (id = 1),
    android_store_url TEXT NOT NULL DEFAULT 'https://play.google.com/store/apps/details?id=org.eecc.tv',
    ios_store_url TEXT NOT NULL DEFAULT 'https://apps.apple.com/app/eecc-tv/id000000000',
    share_web_base_url TEXT NOT NULL DEFAULT 'https://eecc.tv/share/',
    support_email TEXT,
    updated_by UUID REFERENCES public.profiles(id),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

INSERT INTO public.app_ecosystem_config (id)
VALUES (1)
ON CONFLICT (id) DO NOTHING;

ALTER TABLE public.app_ecosystem_config ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Lecture publique config ecosysteme" ON public.app_ecosystem_config;
CREATE POLICY "Lecture publique config ecosysteme"
ON public.app_ecosystem_config FOR SELECT
USING (true);

DROP POLICY IF EXISTS "Modification admin config ecosysteme" ON public.app_ecosystem_config;
CREATE POLICY "Modification admin config ecosysteme"
ON public.app_ecosystem_config FOR ALL TO authenticated
USING (public.is_admin())
WITH CHECK (public.is_admin());

-- ------------------------------------------------------------------------------
-- 5. TRÉSORERIE ADMIN (OTP CONDITIONNEL & MAISHAPAY MULTI-DEVISES)
-- ------------------------------------------------------------------------------
ALTER TABLE public.treasury_settings
    ADD COLUMN IF NOT EXISTS sender_email TEXT,
    ADD COLUMN IF NOT EXISTS admin_otp_hash TEXT,
    ADD COLUMN IF NOT EXISTS admin_otp_salt TEXT,
    ADD COLUMN IF NOT EXISTS admin_otp_expires_at TIMESTAMPTZ,
    ADD COLUMN IF NOT EXISTS admin_otp_attempts INTEGER NOT NULL DEFAULT 0;

ALTER TABLE public.donations
    ADD COLUMN IF NOT EXISTS payment_channel TEXT,
    ADD COLUMN IF NOT EXISTS checkout_url TEXT,
    ADD COLUMN IF NOT EXISTS ussd_status TEXT;

-- Lecture publique de l'état de confirmation d'un don spécifique par référence (pour polling mobile)
DROP POLICY IF EXISTS "Lecture don par donateur ou tresorier" ON public.donations;
CREATE POLICY "Lecture don par donateur ou tresorier"
ON public.donations FOR SELECT
USING (
    auth.uid() = donor_id
    OR public.is_treasurer()
    OR public.is_admin()
);

-- RPC Admin : vérifie si l'utilisateur connecté est admin/trésorier et si l'OTP admin est configuré
CREATE OR REPLACE FUNCTION public.get_admin_security_status()
RETURNS JSONB
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public
AS $$
DECLARE
    v_role TEXT;
    v_settings public.treasury_settings;
    v_has_otp_email BOOLEAN := false;
    v_masked TEXT := NULL;
    v_parts TEXT[];
BEGIN
    SELECT role::text INTO v_role
    FROM public.user_roles
    WHERE user_id = auth.uid() AND role IN ('admin', 'treasurer')
    ORDER BY CASE WHEN role = 'admin' THEN 0 ELSE 1 END
    LIMIT 1;

    IF v_role IS NULL THEN
        RAISE EXCEPTION 'Accès refusé : rôle administrateur ou trésorier requis';
    END IF;

    SELECT * INTO v_settings FROM public.treasury_settings WHERE id = 1;

    IF v_settings.verified_security_email IS NOT NULL AND length(trim(v_settings.verified_security_email)) > 3 THEN
        v_has_otp_email := true;
        v_parts := string_to_array(trim(v_settings.verified_security_email), '@');
        IF array_length(v_parts, 1) = 2 THEN
            v_masked := left(v_parts[1], 2) || '***@' || v_parts[2];
        END IF;
    END IF;

    RETURN jsonb_build_object(
        'role', v_role,
        'otp_configured', v_has_otp_email,
        'requires_otp', v_has_otp_email,
        'masked_email', v_masked,
        'otp_validity_minutes', coalesce(v_settings.otp_validity_minutes, 5)
    );
END;
$$;

GRANT EXECUTE ON FUNCTION public.get_admin_security_status() TO authenticated;

-- ------------------------------------------------------------------------------
-- 6. REALTIME PUBLICATION POUR L'ÉCOSYSTÈME
-- ------------------------------------------------------------------------------
DO $$
DECLARE
    t TEXT;
    tables TEXT[] := ARRAY[
        'sermons', 'audio_summaries', 'short_videos', 'event_banners',
        'photo_albums', 'album_photos', 'content_comments', 'donations',
        'camera_router_sessions', 'camera_router_devices', 'app_ecosystem_config'
    ];
BEGIN
    FOREACH t IN ARRAY tables LOOP
        BEGIN
            EXECUTE format('ALTER PUBLICATION supabase_realtime ADD TABLE public.%I', t);
        EXCEPTION
            WHEN duplicate_object THEN NULL;
            WHEN undefined_object THEN NULL;
        END;
    END LOOP;
END $$;
