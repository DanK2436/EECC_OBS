-- ==============================================================================
-- EECC ECOSYSTEM — SCRIPT DE DÉPLOIEMENT GLOBAL (ALL-IN-ONE)
-- FICHIER GÉNÉRÉ par scripts/build_deploy_all.ps1 — ne pas modifier à la main.
-- Contenu : toutes les migrations de supabase/migrations (dans l'ordre), puis seed.sql.
--
-- À exécuter en UNE SEULE FOIS dans le SQL Editor de Supabase, sur une base VIDE.
-- Pour une base déjà installée, appliquer seulement les migrations manquantes
-- (supabase db push, ou copier les fichiers de supabase/migrations un par un).
-- ==============================================================================

-- ##############################################################################
-- SOURCE : supabase/migrations/20261111000000_initial_schema.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Migration 000000 : Schéma Initial
-- Conforme aux spécifications fonctionnelles et techniques v1.0
-- ==============================================================================

-- 1. EXTENSIONS REQUISES
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";
CREATE EXTENSION IF NOT EXISTS "pgcrypto";

-- 2. TYPES ET ÉNUMÉRATIONS
CREATE TYPE app_role AS ENUM (
    'visitor',      -- Visiteur public
    'fidele',       -- Membre fidèle connecté
    'editor',       -- Éditeur de contenu (actualités, résumés, podcasts)
    'producer',     -- Régisseur (gestion des directs, scènes, studio)
    'treasurer',    -- Trésorier (gestion des dons, rapports, retraits)
    'admin'         -- Administrateur général
);

CREATE TYPE event_status AS ENUM (
    'draft',
    'scheduled',
    'live',
    'ended',
    'archived'
);

CREATE TYPE media_type AS ENUM (
    'audio_raw',
    'podcast',
    'video_cut',
    'document_pdf',
    'document_docx',
    'document_txt'
);

CREATE TYPE media_status AS ENUM (
    'uploading',
    'processing',
    'ready',
    'failed',
    'archived'
);

CREATE TYPE replay_platform AS ENUM (
    'youtube',
    'facebook',
    'tiktok',
    'vimeo',
    'other'
);

CREATE TYPE replay_availability AS ENUM (
    'available',
    'unverified',
    'unavailable',
    'deleted'
);

CREATE TYPE donation_status AS ENUM (
    'pending',
    'confirmed',
    'failed',
    'refunded'
);

CREATE TYPE payment_method AS ENUM (
    'mobile_money',
    'card',
    'bank_transfer',
    'cash',
    'other'
);

CREATE TYPE withdrawal_status AS ENUM (
    'draft',
    'pending_otp',
    'otp_verified',
    'otp_expired',
    'cancelled',
    'locked',
    'processing',
    'completed',
    'failed',
    'pending'
);

-- 3. TABLES UTILISATEURS ET RÔLES
CREATE TABLE profiles (
    id UUID PRIMARY KEY REFERENCES auth.users(id) ON DELETE CASCADE,
    display_name TEXT,
    email TEXT UNIQUE NOT NULL,
    phone TEXT,
    avatar_url TEXT,
    locale TEXT DEFAULT 'fr',
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

CREATE TABLE user_roles (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
    role app_role NOT NULL DEFAULT 'fidele',
    assigned_at TIMESTAMPTZ DEFAULT NOW(),
    assigned_by UUID REFERENCES profiles(id) ON DELETE SET NULL,
    UNIQUE (user_id, role)
);

-- 4. ÉGLISES ET IMPLANTATIONS
CREATE TABLE churches (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    name TEXT NOT NULL,
    description TEXT,
    address TEXT NOT NULL,
    city TEXT NOT NULL,
    country TEXT DEFAULT 'RDC',
    phone TEXT,
    email TEXT,
    schedules JSONB DEFAULT '[]'::jsonb, -- Ex: [{"day": "Dimanche", "time": "09:00", "label": "Culte Principal"}]
    latitude DOUBLE PRECISION,
    longitude DOUBLE PRECISION,
    is_main_campus BOOLEAN DEFAULT FALSE,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

-- 5. CULTES ET ÉVÉNEMENTS
CREATE TABLE events (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    church_id UUID REFERENCES churches(id) ON DELETE SET NULL,
    title TEXT NOT NULL,
    description TEXT,
    start_time TIMESTAMPTZ NOT NULL,
    end_time TIMESTAMPTZ,
    event_type TEXT DEFAULT 'worship_service',
    status event_status DEFAULT 'scheduled',
    live_stream_url TEXT, -- Flux live HLS/RTMP pour visionnage direct dans EECC TV
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

-- 6. PRÉDICATIONS / SERMONS
CREATE TABLE sermons (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    event_id UUID REFERENCES events(id) ON DELETE SET NULL,
    title TEXT NOT NULL,
    speaker TEXT NOT NULL,
    date DATE NOT NULL,
    theme TEXT,
    scripture_refs TEXT, -- Ex: "Jean 3:16, Romains 8:28"
    summary TEXT,
    key_points JSONB DEFAULT '[]'::jsonb,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

-- 7. MÉDIAS ET FICHIERS (Synchronisés avec Google Drive)
CREATE TABLE media_assets (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sermon_id UUID REFERENCES sermons(id) ON DELETE CASCADE,
    title TEXT NOT NULL,
    type media_type NOT NULL,
    drive_file_id TEXT, -- ID du fichier sur Google Drive
    drive_web_url TEXT,
    drive_download_url TEXT,
    mime_type TEXT,
    size_bytes BIGINT,
    duration_seconds INTEGER,
    checksum_sha256 TEXT,
    status media_status DEFAULT 'uploading',
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

-- 8. REPLAYS SUR PLATEFORMES TIERCES (YouTube, Facebook, TikTok)
-- Règle fonctionnelle : EECC TV ne conserve que l'URL/ID externe, pas la vidéo elle-même
CREATE TABLE platform_replays (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    event_id UUID NOT NULL REFERENCES events(id) ON DELETE CASCADE,
    platform replay_platform NOT NULL,
    external_id TEXT, -- ID vidéo sur la plateforme
    url TEXT NOT NULL,
    availability_status replay_availability DEFAULT 'unverified',
    last_checked_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

-- 9. BIBLE (Version Louis Segond ou équivalent)
CREATE TABLE bible_books (
    id INTEGER PRIMARY KEY,
    code TEXT UNIQUE NOT NULL, -- Ex: 'GEN', 'JHN'
    name TEXT NOT NULL,
    testament TEXT CHECK (testament IN ('OT', 'NT')),
    chapter_count INTEGER NOT NULL
);

CREATE TABLE bible_verses (
    id BIGSERIAL PRIMARY KEY,
    book_code TEXT NOT NULL REFERENCES bible_books(code) ON DELETE CASCADE,
    chapter INTEGER NOT NULL,
    verse INTEGER NOT NULL,
    text TEXT NOT NULL,
    version TEXT DEFAULT 'LSG_1910',
    CONSTRAINT unique_verse_version UNIQUE (book_code, chapter, verse, version)
);

CREATE INDEX idx_bible_search ON bible_verses USING gin(to_tsvector('french', text));
CREATE INDEX idx_bible_coords ON bible_verses(book_code, chapter, verse);

-- 10. DONS ET TRANSACTIONS (Maishapay)
CREATE TABLE donations (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    reference TEXT UNIQUE NOT NULL, -- Référence interne unique générée par le backend
    donor_id UUID REFERENCES profiles(id) ON DELETE SET NULL,
    donor_name TEXT,
    donor_email TEXT,
    donor_phone TEXT,
    amount NUMERIC(12, 2) NOT NULL CHECK (amount > 0),
    currency TEXT DEFAULT 'USD',
    method payment_method DEFAULT 'mobile_money',
    provider TEXT DEFAULT 'maishapay',
    provider_transaction_id TEXT,
    provider_fee NUMERIC(12, 2) DEFAULT 0.00,
    status donation_status DEFAULT 'pending',
    receipt_url TEXT,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

CREATE INDEX idx_donations_ref ON donations(reference);
CREATE INDEX idx_donations_status ON donations(status);

-- 11. PARAMÈTRES DE SÉCURITÉ DE TRÉSORERIE (Section 20.2)
-- L'adresse de réception OTP est ajoutée manuellement par l'administrateur dans le logiciel
CREATE TABLE treasury_settings (
    id INTEGER PRIMARY KEY DEFAULT 1 CHECK (id = 1), -- Singleton
    verified_security_email TEXT, -- À renseigner manuellement dans EECC Studio
    email_verification_status TEXT DEFAULT 'pending', -- 'pending', 'verified'
    otp_validity_minutes INTEGER DEFAULT 5,
    max_otp_attempts INTEGER DEFAULT 5,
    updated_by UUID REFERENCES profiles(id),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

-- 12. DEMANDES DE RETRAIT ET AUTHENTIFICATION OTP (Section 20.3 & 20.5)
CREATE TABLE withdrawal_requests (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    reference TEXT UNIQUE NOT NULL, -- Ex: 'WDR-20261111-XXXX'
    requested_by UUID NOT NULL REFERENCES profiles(id),
    amount_gross NUMERIC(12, 2) NOT NULL CHECK (amount_gross > 0),
    fee NUMERIC(12, 2) DEFAULT 0.00,
    amount_net NUMERIC(12, 2) NOT NULL CHECK (amount_net > 0),
    currency TEXT DEFAULT 'USD',
    destination_account TEXT NOT NULL, -- Numéro mobile money ou compte masqué
    destination_provider TEXT NOT NULL, -- Ex: 'AirtelMoney', 'M-Pesa', 'OrangeMoney'
    status withdrawal_status DEFAULT 'draft',
    otp_hash TEXT, -- Empreinte cryptographique salée du code à 5 caractères (JAMAIS en clair)
    otp_salt TEXT,
    otp_attempts INTEGER DEFAULT 0,
    otp_expires_at TIMESTAMPTZ,
    otp_verified_at TIMESTAMPTZ,
    provider_reference TEXT,
    failure_reason TEXT,
    created_at TIMESTAMPTZ DEFAULT NOW(),
    updated_at TIMESTAMPTZ DEFAULT NOW()
);

CREATE INDEX idx_withdrawals_ref ON withdrawal_requests(reference);
CREATE INDEX idx_withdrawals_status ON withdrawal_requests(status);

-- 13. JOURNAL D'AUDIT SÉCURISÉ (Section 20.6)
CREATE TABLE audit_logs (
    id BIGSERIAL PRIMARY KEY,
    actor_id UUID REFERENCES profiles(id) ON DELETE SET NULL,
    action TEXT NOT NULL, -- Ex: 'WITHDRAWAL_INITIATED', 'OTP_VERIFIED', 'WITHDRAWAL_EXECUTED'
    entity_type TEXT NOT NULL, -- Ex: 'withdrawal_requests', 'donations', 'treasury_settings'
    entity_id TEXT NOT NULL,
    metadata JSONB DEFAULT '{}'::jsonb, -- Ne contient JAMAIS de secret ou de code OTP
    ip_address TEXT,
    user_agent TEXT,
    created_at TIMESTAMPTZ DEFAULT NOW()
);

CREATE INDEX idx_audit_logs_actor ON audit_logs(actor_id);
CREATE INDEX idx_audit_logs_action ON audit_logs(action);
CREATE INDEX idx_audit_logs_entity ON audit_logs(entity_type, entity_id);


-- ##############################################################################
-- SOURCE : supabase/migrations/20261111000001_security_and_rls.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Migration 000001 : Sécurité et Politiques RLS (Row Level Security)
-- ==============================================================================

-- 1. FONCTIONS D'AIDE POUR L'ÉVALUATION DES RÔLES
CREATE OR REPLACE FUNCTION public.has_role(required_role app_role)
RETURNS BOOLEAN AS $$
BEGIN
    RETURN EXISTS (
        SELECT 1 FROM public.user_roles
        WHERE user_id = auth.uid()
          AND (role = required_role OR role = 'admin')
    );
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE OR REPLACE FUNCTION public.is_admin()
RETURNS BOOLEAN AS $$
BEGIN
    RETURN public.has_role('admin');
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE OR REPLACE FUNCTION public.is_treasurer()
RETURNS BOOLEAN AS $$
BEGIN
    RETURN public.has_role('treasurer');
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE OR REPLACE FUNCTION public.is_producer()
RETURNS BOOLEAN AS $$
BEGIN
    RETURN public.has_role('producer');
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE OR REPLACE FUNCTION public.is_editor()
RETURNS BOOLEAN AS $$
BEGIN
    RETURN public.has_role('editor');
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

-- 2. ACTIVATION DE LA RLS SUR TOUTES LES TABLES
ALTER TABLE profiles ENABLE ROW LEVEL SECURITY;
ALTER TABLE user_roles ENABLE ROW LEVEL SECURITY;
ALTER TABLE churches ENABLE ROW LEVEL SECURITY;
ALTER TABLE events ENABLE ROW LEVEL SECURITY;
ALTER TABLE sermons ENABLE ROW LEVEL SECURITY;
ALTER TABLE media_assets ENABLE ROW LEVEL SECURITY;
ALTER TABLE platform_replays ENABLE ROW LEVEL SECURITY;
ALTER TABLE bible_books ENABLE ROW LEVEL SECURITY;
ALTER TABLE bible_verses ENABLE ROW LEVEL SECURITY;
ALTER TABLE donations ENABLE ROW LEVEL SECURITY;
ALTER TABLE treasury_settings ENABLE ROW LEVEL SECURITY;
ALTER TABLE withdrawal_requests ENABLE ROW LEVEL SECURITY;
ALTER TABLE audit_logs ENABLE ROW LEVEL SECURITY;

-- 3. POLITIQUES RLS : PROFILES & USER_ROLES
CREATE POLICY "Profiles visibles publiquement"
ON profiles FOR SELECT USING (true);

CREATE POLICY "Utilisateurs peuvent modifier leur propre profil"
ON profiles FOR UPDATE USING (auth.uid() = id);

CREATE POLICY "Admin peut gérer tous les profils"
ON profiles FOR ALL USING (public.is_admin());

CREATE POLICY "Rôles visibles par les utilisateurs authentifiés"
ON user_roles FOR SELECT TO authenticated USING (true);

CREATE POLICY "Seul l'admin peut modifier les rôles"
ON user_roles FOR ALL USING (public.is_admin());

-- 4. POLITIQUES RLS : CONTENUS PUBLICS (Églises, Événements, Sermons, Médias, Replays, Bible)
CREATE POLICY "Churches lecture publique"
ON churches FOR SELECT USING (true);

CREATE POLICY "Churches gestion admin et regisseur"
ON churches FOR ALL USING (public.is_producer());

CREATE POLICY "Events lecture publique"
ON events FOR SELECT USING (true);

CREATE POLICY "Events gestion admin et regisseur"
ON events FOR ALL USING (public.is_producer());

CREATE POLICY "Sermons lecture publique"
ON sermons FOR SELECT USING (true);

CREATE POLICY "Sermons gestion admin, regisseur et editeur"
ON sermons FOR ALL USING (public.is_editor() OR public.is_producer());

CREATE POLICY "MediaAssets lecture publique"
ON media_assets FOR SELECT USING (status = 'ready');

CREATE POLICY "MediaAssets gestion equipe media"
ON media_assets FOR ALL USING (public.is_editor() OR public.is_producer());

CREATE POLICY "PlatformReplays lecture publique"
ON platform_replays FOR SELECT USING (true);

CREATE POLICY "PlatformReplays gestion equipe media"
ON platform_replays FOR ALL USING (public.is_editor() OR public.is_producer());

CREATE POLICY "BibleBooks lecture publique"
ON bible_books FOR SELECT USING (true);

CREATE POLICY "BibleVerses lecture publique"
ON bible_verses FOR SELECT USING (true);

-- 5. POLITIQUES RLS : DONS (DONATIONS)
CREATE POLICY "Tout le monde peut créer une intention de don"
ON donations FOR INSERT WITH CHECK (true);

CREATE POLICY "Le donateur peut consulter ses propres dons"
ON donations FOR SELECT TO authenticated
USING (auth.uid() = donor_id);

CREATE POLICY "Le tresorier et l'admin consultent tous les dons"
ON donations FOR SELECT TO authenticated
USING (public.is_treasurer());

-- Seul le service-role ou le backend via trigger/Edge Function peut mettre à jour le statut des dons

-- 6. POLITIQUES RLS : TRÉSORERIE & RETRAITS SÉCURISÉS (Section 20)
CREATE POLICY "Parametres tresorerie visibles uniquement par tresorier et admin"
ON treasury_settings FOR SELECT TO authenticated
USING (public.is_treasurer());

CREATE POLICY "Parametres tresorerie modifiables uniquement par admin"
ON treasury_settings FOR ALL TO authenticated
USING (public.is_admin());

CREATE POLICY "Retraits consultables uniquement par tresorier et admin"
ON withdrawal_requests FOR SELECT TO authenticated
USING (public.is_treasurer());

CREATE POLICY "Retraits initiables par le tresorier ou admin"
ON withdrawal_requests FOR INSERT TO authenticated
WITH CHECK (public.is_treasurer() AND auth.uid() = requested_by);

-- 7. POLITIQUES RLS : AUDIT LOGS
CREATE POLICY "Audit logs consultables uniquement par tresorier et admin"
ON audit_logs FOR SELECT TO authenticated
USING (public.is_treasurer());

CREATE POLICY "Insertion de logs autorisee pour les utilisateurs authentifies"
ON audit_logs FOR INSERT TO authenticated
WITH CHECK (true);


-- ##############################################################################
-- SOURCE : supabase/migrations/20261111000002_triggers_and_audit.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Migration 000002 : Triggers, Fonctions d'Audit et Sécurité OTP
-- ==============================================================================

-- 1. FONCTION ET TRIGGER POUR MISE À JOUR AUTOMATIQUE DE updated_at
CREATE OR REPLACE FUNCTION update_updated_at_column()
RETURNS TRIGGER AS $$
BEGIN
    NEW.updated_at = NOW();
    RETURN NEW;
END;
$$ LANGUAGE plpgsql;

CREATE TRIGGER update_profiles_updated_at BEFORE UPDATE ON profiles
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_churches_updated_at BEFORE UPDATE ON churches
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_events_updated_at BEFORE UPDATE ON events
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_sermons_updated_at BEFORE UPDATE ON sermons
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_media_assets_updated_at BEFORE UPDATE ON media_assets
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_platform_replays_updated_at BEFORE UPDATE ON platform_replays
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_donations_updated_at BEFORE UPDATE ON donations
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_treasury_settings_updated_at BEFORE UPDATE ON treasury_settings
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

CREATE TRIGGER update_withdrawal_requests_updated_at BEFORE UPDATE ON withdrawal_requests
FOR EACH ROW EXECUTE FUNCTION update_updated_at_column();

-- 2. CRÉATION AUTOMATIQUE DU PROFIL À L'INSCRIPTION
CREATE OR REPLACE FUNCTION public.handle_new_user()
RETURNS TRIGGER AS $$
BEGIN
    INSERT INTO public.profiles (id, display_name, email)
    VALUES (
        NEW.id,
        COALESCE(NEW.raw_user_meta_data->>'display_name', split_part(NEW.email, '@', 1)),
        NEW.email
    );

    -- Attribuer le rôle par défaut 'fidele'
    INSERT INTO public.user_roles (user_id, role)
    VALUES (NEW.id, 'fidele');

    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE OR REPLACE TRIGGER on_auth_user_created
AFTER INSERT ON auth.users
FOR EACH ROW EXECUTE FUNCTION public.handle_new_user();

-- 3. FONCTION DE JOURNALISATION D'AUDIT SÉCURISÉE
CREATE OR REPLACE FUNCTION public.log_audit_event(
    p_actor_id UUID,
    p_action TEXT,
    p_entity_type TEXT,
    p_entity_id TEXT,
    p_metadata JSONB DEFAULT '{}'::jsonb
)
RETURNS VOID AS $$
BEGIN
    INSERT INTO public.audit_logs (
        actor_id,
        action,
        entity_type,
        entity_id,
        metadata
    ) VALUES (
        p_actor_id,
        p_action,
        p_entity_type,
        p_entity_id,
        p_metadata
    );
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

-- 4. TRIGGER D'AUDIT AUTOMATIQUE SUR LES CHANGEMENTS D'ÉTAT DES RETRAITS
CREATE OR REPLACE FUNCTION public.audit_withdrawal_status_change()
RETURNS TRIGGER AS $$
BEGIN
    IF (TG_OP = 'UPDATE' AND OLD.status IS DISTINCT FROM NEW.status) THEN
        PERFORM public.log_audit_event(
            COALESCE(auth.uid(), NEW.requested_by),
            'WITHDRAWAL_STATUS_CHANGED',
            'withdrawal_requests',
            NEW.id::TEXT,
            jsonb_build_object(
                'reference', NEW.reference,
                'old_status', OLD.status,
                'new_status', NEW.status,
                'amount_gross', NEW.amount_gross,
                'currency', NEW.currency,
                'destination_provider', NEW.destination_provider
            )
        );
    ELSIF (TG_OP = 'INSERT') THEN
        PERFORM public.log_audit_event(
            NEW.requested_by,
            'WITHDRAWAL_REQUEST_CREATED',
            'withdrawal_requests',
            NEW.id::TEXT,
            jsonb_build_object(
                'reference', NEW.reference,
                'status', NEW.status,
                'amount_gross', NEW.amount_gross,
                'currency', NEW.currency,
                'destination_provider', NEW.destination_provider
            )
        );
    END IF;
    RETURN NEW;
END;
$$ LANGUAGE plpgsql SECURITY DEFINER;

CREATE TRIGGER on_withdrawal_request_audit
AFTER INSERT OR UPDATE ON withdrawal_requests
FOR EACH ROW EXECUTE FUNCTION public.audit_withdrawal_status_change();


-- ##############################################################################
-- SOURCE : supabase/migrations/20261111000003_supabase_storage.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Migration 000003 : Configuration Supabase Storage
-- Remplace Google Drive par Supabase Storage pour les Podcasts, Documents & Audios
-- ==============================================================================

-- 1. CRÉATION DES BUCKETS DE STOCKAGE SUPABASE
INSERT INTO storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
VALUES 
    (
        'podcasts',
        'podcasts',
        true,
        209715200, -- 200 Mo max par épisode audio
        ARRAY['audio/mpeg', 'audio/mp3', 'audio/wav', 'audio/aac', 'audio/m4a']
    ),
    (
        'documents',
        'documents',
        true,
        52428800,  -- 50 Mo max par document
        ARRAY['application/pdf', 'application/vnd.openxmlformats-officedocument.wordprocessingml.document', 'text/plain']
    ),
    (
        'raw-media',
        'raw-media',
        false, -- Bucket privé pour les enregistrements bruts non traités
        1073741824, -- 1 Go max
        ARRAY['audio/x-wav', 'audio/wav', 'video/mp4']
    )
ON CONFLICT (id) DO UPDATE SET 
    public = EXCLUDED.public,
    file_size_limit = EXCLUDED.file_size_limit,
    allowed_mime_types = EXCLUDED.allowed_mime_types;

-- 2. AJOUT DES COLONNES SUPABASE STORAGE DANS media_assets
ALTER TABLE public.media_assets 
    ADD COLUMN IF NOT EXISTS storage_bucket TEXT DEFAULT 'podcasts',
    ADD COLUMN IF NOT EXISTS storage_path TEXT,
    ADD COLUMN IF NOT EXISTS public_url TEXT;

-- 3. POLITIQUES RLS SUR storage.objects (Sécurité d'accès aux fichiers)

-- Lecture publique pour les podcasts et documents
DROP POLICY IF EXISTS "Lecture publique des podcasts" ON storage.objects;
CREATE POLICY "Lecture publique des podcasts"
ON storage.objects FOR SELECT
USING (bucket_id = 'podcasts');

DROP POLICY IF EXISTS "Lecture publique des documents" ON storage.objects;
CREATE POLICY "Lecture publique des documents"
ON storage.objects FOR SELECT
USING (bucket_id = 'documents');

-- Lecture du raw-media réservée à l'équipe média (Régisseur, Éditeur, Admin)
DROP POLICY IF EXISTS "Lecture raw-media équipe média" ON storage.objects;
CREATE POLICY "Lecture raw-media équipe média"
ON storage.objects FOR SELECT TO authenticated
USING (
    bucket_id = 'raw-media' AND (
        public.is_producer() OR public.is_editor() OR public.is_admin()
    )
);

-- Upload réservé à l'équipe média (Studio, Éditeurs, Admin)
DROP POLICY IF EXISTS "Upload médias équipe média" ON storage.objects;
CREATE POLICY "Upload médias équipe média"
ON storage.objects FOR INSERT TO authenticated
WITH CHECK (
    bucket_id IN ('podcasts', 'documents', 'raw-media') AND (
        public.is_producer() OR public.is_editor() OR public.is_admin()
    )
);

-- Suppression réservée aux administrateurs et régisseurs
DROP POLICY IF EXISTS "Suppression médias admin" ON storage.objects;
CREATE POLICY "Suppression médias admin"
ON storage.objects FOR DELETE TO authenticated
USING (
    bucket_id IN ('podcasts', 'documents', 'raw-media') AND (
        public.is_producer() OR public.is_admin()
    )
);


-- ##############################################################################
-- SOURCE : supabase/migrations/20261111000004_playback_progress_and_chapters.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Migration 000004 : Médiathèque Adaptative, Chapitres & Synchronisation (Jellyfin-like)
-- ==============================================================================

-- 1. TABLE DE REPRISE DE LECTURE MULTI-ÉCRANS (playback_progress)
CREATE TABLE IF NOT EXISTS public.playback_progress (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id UUID NOT NULL REFERENCES auth.users(id) ON DELETE CASCADE,
    media_id UUID NOT NULL REFERENCES public.media_assets(id) ON DELETE CASCADE,
    position_seconds INTEGER NOT NULL DEFAULT 0,
    duration_seconds INTEGER NOT NULL DEFAULT 0,
    completed BOOLEAN NOT NULL DEFAULT false,
    device_name TEXT,
    updated_at TIMESTAMPTZ NOT NULL DEFAULT timezone('utc'::text, now()),
    UNIQUE (user_id, media_id)
);

-- Index pour requêtes ultra-rapides lors du chargement de l'app TV ou du site web
CREATE INDEX IF NOT EXISTS idx_playback_progress_user ON public.playback_progress(user_id);
CREATE INDEX IF NOT EXISTS idx_playback_progress_media ON public.playback_progress(media_id);

-- RLS sur playback_progress : chaque fidèle ne peut lire et modifier que sa propre progression
ALTER TABLE public.playback_progress ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Utilisateurs gèrent leur progression de lecture" ON public.playback_progress;
CREATE POLICY "Utilisateurs gèrent leur progression de lecture"
ON public.playback_progress FOR ALL TO authenticated
USING (auth.uid() = user_id)
WITH CHECK (auth.uid() = user_id);

-- 2. TABLE DU CHAPITRAGE DES CULTES ET ÉVÉNEMENTS (service_chapters)
CREATE TABLE IF NOT EXISTS public.service_chapters (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    media_id UUID REFERENCES public.media_assets(id) ON DELETE CASCADE,
    event_id UUID REFERENCES public.events(id) ON DELETE CASCADE,
    title TEXT NOT NULL,
    category TEXT NOT NULL CHECK (category IN ('louange', 'priere', 'lecture_biblique', 'predication', 'offrande', 'annonces', 'sainte_cene', 'benediction')),
    start_seconds INTEGER NOT NULL,
    end_seconds INTEGER,
    created_at TIMESTAMPTZ NOT NULL DEFAULT timezone('utc'::text, now())
);

CREATE INDEX IF NOT EXISTS idx_service_chapters_media ON public.service_chapters(media_id);
CREATE INDEX IF NOT EXISTS idx_service_chapters_event ON public.service_chapters(event_id);

ALTER TABLE public.service_chapters ENABLE ROW LEVEL SECURITY;

DROP POLICY IF EXISTS "Lecture publique des chapitres" ON public.service_chapters;
CREATE POLICY "Lecture publique des chapitres"
ON public.service_chapters FOR SELECT
USING (true);

DROP POLICY IF EXISTS "Édition des chapitres par l'équipe média" ON public.service_chapters;
CREATE POLICY "Édition des chapitres par l'équipe média"
ON public.service_chapters FOR ALL TO authenticated
USING (public.is_producer() OR public.is_editor() OR public.is_admin())
WITH CHECK (public.is_producer() OR public.is_editor() OR public.is_admin());

-- 3. AJOUT DES CHAMPS TRICKPLAY, HLS ET SOUS-TITRES DANS media_assets
ALTER TABLE public.media_assets
    ADD COLUMN IF NOT EXISTS hls_master_url TEXT,
    ADD COLUMN IF NOT EXISTS trickplay_vtt_url TEXT,
    ADD COLUMN IF NOT EXISTS subtitles_vtt_url TEXT,
    ADD COLUMN IF NOT EXISTS available_resolutions TEXT[] DEFAULT ARRAY['1080p', '720p', '480p', '360p'];


-- ##############################################################################
-- SOURCE : supabase/migrations/20261111000005_eecc_tv_cms.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Migration 000005 : CMS Multimédia Intégré pour EECC TV
-- Gestion des Podcasts, Résumés Audios, Petites Vidéos (Shorts), Résumés Textes,
-- Affiches Événements & Galeries Photos Cultes (jusqu'à 200 images par album).
-- Permet à EECC Studio d'ajouter, modifier, supprimer et masquer (toggle visibilité).
-- ==============================================================================

-- 1. BUCKETS DE STOCKAGE SUPABASE STORAGE
INSERT INTO storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
VALUES 
    (
        'podcasts',
        'podcasts',
        true,
        262144000, -- 250 Mo max par podcast
        ARRAY['audio/mpeg', 'audio/mp3', 'audio/wav', 'audio/aac', 'audio/m4a', 'audio/ogg']
    ),
    (
        'audio-summaries',
        'audio-summaries',
        true,
        52428800,  -- 50 Mo max par capsule audio courte
        ARRAY['audio/mpeg', 'audio/mp3', 'audio/wav', 'audio/aac', 'audio/m4a']
    ),
    (
        'short-videos',
        'short-videos',
        true,
        314572800, -- 300 Mo max par vidéo courte/short
        ARRAY['video/mp4', 'video/webm', 'video/quicktime', 'video/x-m4v']
    ),
    (
        'banners',
        'banners',
        true,
        15728640,  -- 15 Mo max par affiche/flyer
        ARRAY['image/jpeg', 'image/png', 'image/webp', 'image/gif']
    ),
    (
        'photo-galleries',
        'photo-galleries',
        true,
        15728640,  -- 15 Mo max par photo de culte
        ARRAY['image/jpeg', 'image/png', 'image/webp']
    )
ON CONFLICT (id) DO UPDATE SET 
    public = EXCLUDED.public,
    file_size_limit = EXCLUDED.file_size_limit,
    allowed_mime_types = EXCLUDED.allowed_mime_types;

-- 2. ENRICHISSEMENT DE LA TABLE SERMONS (PRÉDICATIONS & RÉSUMÉS TEXTES)
ALTER TABLE public.sermons
    ADD COLUMN IF NOT EXISTS is_published BOOLEAN NOT NULL DEFAULT true,
    ADD COLUMN IF NOT EXISTS full_transcript TEXT,
    ADD COLUMN IF NOT EXISTS reading_time_minutes INTEGER DEFAULT 5,
    ADD COLUMN IF NOT EXISTS cover_image_url TEXT,
    ADD COLUMN IF NOT EXISTS podcast_url TEXT,
    ADD COLUMN IF NOT EXISTS podcast_duration_seconds INTEGER DEFAULT 0;

-- 3. TABLE DES RÉSUMÉS AUDIOS (CAPSULES SPIRITUELLES & EXTRAITS COURTS)
CREATE TABLE IF NOT EXISTS public.audio_summaries (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sermon_id UUID REFERENCES public.sermons(id) ON DELETE CASCADE,
    title TEXT NOT NULL,
    speaker TEXT NOT NULL,
    date DATE NOT NULL DEFAULT CURRENT_DATE,
    description TEXT,
    audio_url TEXT NOT NULL,
    storage_path TEXT,
    duration_seconds INTEGER NOT NULL DEFAULT 0,
    cover_image_url TEXT,
    is_published BOOLEAN NOT NULL DEFAULT true,
    listen_count INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 4. TABLE DES PETITES VIDÉOS (SHORTS, REELS, CLIPS DE CULTE & TEASERS)
CREATE TABLE IF NOT EXISTS public.short_videos (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    sermon_id UUID REFERENCES public.sermons(id) ON DELETE SET NULL,
    title TEXT NOT NULL,
    description TEXT,
    speaker TEXT,
    date DATE NOT NULL DEFAULT CURRENT_DATE,
    video_url TEXT NOT NULL,
    storage_path TEXT,
    thumbnail_url TEXT,
    duration_seconds INTEGER NOT NULL DEFAULT 0,
    aspect_ratio TEXT NOT NULL DEFAULT '9:16', -- '9:16' pour vertical, '16:9' pour horizontal
    is_published BOOLEAN NOT NULL DEFAULT true,
    view_count INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 5. TABLE DES AFFICHES PUBLICITAIRES & ÉVÉNEMENTS (IMAGE UNIQUE / FLYER)
CREATE TABLE IF NOT EXISTS public.event_banners (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    event_id UUID REFERENCES public.events(id) ON DELETE SET NULL,
    title TEXT NOT NULL,
    subtitle TEXT,
    image_url TEXT NOT NULL,
    storage_path TEXT,
    link_url TEXT,
    start_date DATE NOT NULL DEFAULT CURRENT_DATE,
    end_date DATE,
    display_order INTEGER NOT NULL DEFAULT 0,
    is_published BOOLEAN NOT NULL DEFAULT true,
    click_count INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- 6. TABLES DES GALERIES PHOTOS DE CULTE (JUSQU'À 200 PHOTOS PAR ALBUM)
CREATE TABLE IF NOT EXISTS public.photo_albums (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    event_id UUID REFERENCES public.events(id) ON DELETE SET NULL,
    title TEXT NOT NULL,
    description TEXT,
    date DATE NOT NULL DEFAULT CURRENT_DATE,
    cover_image_url TEXT,
    photo_count INTEGER NOT NULL DEFAULT 0,
    is_published BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS public.album_photos (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    album_id UUID NOT NULL REFERENCES public.photo_albums(id) ON DELETE CASCADE,
    photo_url TEXT NOT NULL,
    thumbnail_url TEXT,
    storage_path TEXT,
    caption TEXT,
    display_order INTEGER NOT NULL DEFAULT 0,
    width INTEGER DEFAULT 1920,
    height INTEGER DEFAULT 1080,
    file_size_bytes BIGINT DEFAULT 0,
    is_published BOOLEAN NOT NULL DEFAULT true,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Index pour performance optimale sur mobile
CREATE INDEX IF NOT EXISTS idx_audio_summaries_published ON public.audio_summaries(is_published, date DESC);
CREATE INDEX IF NOT EXISTS idx_short_videos_published ON public.short_videos(is_published, date DESC);
CREATE INDEX IF NOT EXISTS idx_event_banners_published ON public.event_banners(is_published, display_order ASC);
CREATE INDEX IF NOT EXISTS idx_photo_albums_published ON public.photo_albums(is_published, date DESC);
CREATE INDEX IF NOT EXISTS idx_album_photos_album ON public.album_photos(album_id, display_order ASC) WHERE is_published = true;
CREATE INDEX IF NOT EXISTS idx_sermons_published ON public.sermons(is_published, date DESC);

-- Trigger pour mettre à jour automatiquement photo_count dans photo_albums
CREATE OR REPLACE FUNCTION public.update_album_photo_count()
RETURNS TRIGGER AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        UPDATE public.photo_albums
        SET photo_count = photo_count + 1, updated_at = NOW()
        WHERE id = NEW.album_id;
    ELSIF TG_OP = 'DELETE' THEN
        UPDATE public.photo_albums
        SET photo_count = GREATEST(0, photo_count - 1), updated_at = NOW()
        WHERE id = OLD.album_id;
    END IF;
    RETURN NULL;
END;
$$ LANGUAGE plpgsql;

DROP TRIGGER IF EXISTS trg_update_photo_count ON public.album_photos;
CREATE TRIGGER trg_update_photo_count
AFTER INSERT OR DELETE ON public.album_photos
FOR EACH ROW EXECUTE FUNCTION public.update_album_photo_count();

-- 7. POLITIQUES DE SÉCURITÉ ROW LEVEL SECURITY (RLS)

ALTER TABLE public.audio_summaries ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.short_videos ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.event_banners ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.photo_albums ENABLE ROW LEVEL SECURITY;
ALTER TABLE public.album_photos ENABLE ROW LEVEL SECURITY;

-- Lecture publique : Uniquement les éléments non masqués (is_published = true)
DROP POLICY IF EXISTS "Lecture publique audio_summaries" ON public.audio_summaries;
CREATE POLICY "Lecture publique audio_summaries" ON public.audio_summaries FOR SELECT
USING (is_published = true);

DROP POLICY IF EXISTS "Lecture publique short_videos" ON public.short_videos;
CREATE POLICY "Lecture publique short_videos" ON public.short_videos FOR SELECT
USING (is_published = true);

DROP POLICY IF EXISTS "Lecture publique event_banners" ON public.event_banners;
CREATE POLICY "Lecture publique event_banners" ON public.event_banners FOR SELECT
USING (is_published = true);

DROP POLICY IF EXISTS "Lecture publique photo_albums" ON public.photo_albums;
CREATE POLICY "Lecture publique photo_albums" ON public.photo_albums FOR SELECT
USING (is_published = true);

DROP POLICY IF EXISTS "Lecture publique album_photos" ON public.album_photos;
CREATE POLICY "Lecture publique album_photos" ON public.album_photos FOR SELECT
USING (is_published = true);

-- Écriture, Modification & Suppression (Studio Native / Équipe Média / Admin)
DROP POLICY IF EXISTS "Gestion audio_summaries studio" ON public.audio_summaries;
CREATE POLICY "Gestion audio_summaries studio" ON public.audio_summaries FOR ALL TO authenticated
USING (public.is_producer() OR public.is_editor() OR public.is_admin())
WITH CHECK (public.is_producer() OR public.is_editor() OR public.is_admin());

DROP POLICY IF EXISTS "Gestion short_videos studio" ON public.short_videos;
CREATE POLICY "Gestion short_videos studio" ON public.short_videos FOR ALL TO authenticated
USING (public.is_producer() OR public.is_editor() OR public.is_admin())
WITH CHECK (public.is_producer() OR public.is_editor() OR public.is_admin());

DROP POLICY IF EXISTS "Gestion event_banners studio" ON public.event_banners;
CREATE POLICY "Gestion event_banners studio" ON public.event_banners FOR ALL TO authenticated
USING (public.is_producer() OR public.is_editor() OR public.is_admin())
WITH CHECK (public.is_producer() OR public.is_editor() OR public.is_admin());

DROP POLICY IF EXISTS "Gestion photo_albums studio" ON public.photo_albums;
CREATE POLICY "Gestion photo_albums studio" ON public.photo_albums FOR ALL TO authenticated
USING (public.is_producer() OR public.is_editor() OR public.is_admin())
WITH CHECK (public.is_producer() OR public.is_editor() OR public.is_admin());

DROP POLICY IF EXISTS "Gestion album_photos studio" ON public.album_photos;
CREATE POLICY "Gestion album_photos studio" ON public.album_photos FOR ALL TO authenticated
USING (public.is_producer() OR public.is_editor() OR public.is_admin())
WITH CHECK (public.is_producer() OR public.is_editor() OR public.is_admin());

-- 8. POLITIQUES RLS SUR LES NOUVEAUX BUCKETS STORAGE
DROP POLICY IF EXISTS "Lecture publique storage audio_summaries" ON storage.objects;
CREATE POLICY "Lecture publique storage audio_summaries" ON storage.objects FOR SELECT
USING (bucket_id = 'audio-summaries');

DROP POLICY IF EXISTS "Lecture publique storage short_videos" ON storage.objects;
CREATE POLICY "Lecture publique storage short_videos" ON storage.objects FOR SELECT
USING (bucket_id = 'short-videos');

DROP POLICY IF EXISTS "Lecture publique storage banners" ON storage.objects;
CREATE POLICY "Lecture publique storage banners" ON storage.objects FOR SELECT
USING (bucket_id = 'banners');

DROP POLICY IF EXISTS "Lecture publique storage photo_galleries" ON storage.objects;
CREATE POLICY "Lecture publique storage photo_galleries" ON storage.objects FOR SELECT
USING (bucket_id = 'photo-galleries');

-- Upload & Purge réservés aux producteurs/régisseurs/admin
DROP POLICY IF EXISTS "Upload storage media CMS studio" ON storage.objects;
CREATE POLICY "Upload storage media CMS studio" ON storage.objects FOR INSERT TO authenticated
WITH CHECK (
    bucket_id IN ('podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries') AND
    (public.is_producer() OR public.is_editor() OR public.is_admin())
);

DROP POLICY IF EXISTS "Delete storage media CMS studio" ON storage.objects;
CREATE POLICY "Delete storage media CMS studio" ON storage.objects FOR DELETE TO authenticated
USING (
    bucket_id IN ('podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries') AND
    (public.is_producer() OR public.is_admin())
);


-- ##############################################################################
-- SOURCE : supabase/migrations/20261126000000_studio_live.sql
-- ##############################################################################

-- Annonce de direct lue par EECC TV. Une seule ligne, mise à jour par la régie.

create table if not exists public.studio_live (
    id integer primary key default 1 check (id = 1),
    is_live boolean not null default false,
    title text not null default '',
    speaker text not null default '',
    playback_url text,
    updated_at timestamptz not null default now()
);

insert into public.studio_live (id, is_live, title, speaker, playback_url)
values (1, false, '', '', null)
on conflict (id) do nothing;

alter table public.studio_live enable row level security;

drop policy if exists "Lecture du direct EECC TV" on public.studio_live;
create policy "Lecture du direct EECC TV"
on public.studio_live
for select
to anon, authenticated
using (true);

create or replace function public.publish_studio_live(
    p_title text,
    p_speaker text,
    p_url text,
    p_live boolean
)
returns public.studio_live
language plpgsql
security definer
set search_path = public
as $$
declare
    row public.studio_live;
begin
    insert into public.studio_live (id, is_live, title, speaker, playback_url, updated_at)
    values (
        1,
        coalesce(p_live, false),
        left(coalesce(p_title, ''), 180),
        left(coalesce(p_speaker, ''), 120),
        nullif(left(coalesce(p_url, ''), 500), ''),
        now()
    )
    on conflict (id) do update set
        is_live = excluded.is_live,
        title = excluded.title,
        speaker = excluded.speaker,
        playback_url = excluded.playback_url,
        updated_at = now()
    returning * into row;

    if row.is_live and row.playback_url is not null then
        update public.events
        set status = 'ended', updated_at = now()
        where status = 'live';

        insert into public.events (title, description, start_time, status, live_stream_url, event_type)
        values (
            coalesce(nullif(row.title, ''), 'Culte en direct'),
            row.speaker,
            now(),
            'live',
            row.playback_url,
            'worship_service'
        );
    elsif not row.is_live then
        update public.events
        set status = 'ended', updated_at = now()
        where status = 'live';
    end if;

    return row;
end;
$$;

revoke all on function public.publish_studio_live(text, text, text, boolean) from public;
grant execute on function public.publish_studio_live(text, text, text, boolean) to anon, authenticated;
grant select on public.studio_live to anon, authenticated;


-- ##############################################################################
-- SOURCE : supabase/migrations/20261126120000_studio_gate.sql
-- ##############################################################################

-- Réserve la publication à la régie et ouvre le flux public hors Wi-Fi.

create table if not exists public.studio_gate (
    id integer primary key check (id = 1),
    secret_hash text
);

alter table public.studio_gate enable row level security;

insert into public.studio_gate (id, secret_hash)
values (1, 'bac1cdd6273ef3b202ff25d7b308a2b4ee8700ead0b2fabd05ed565ff9f2594b')
on conflict (id) do update set secret_hash = excluded.secret_hash
where public.studio_gate.secret_hash is null;

create or replace function public.studio_secret_ok(p_secret text)
returns boolean
language plpgsql
security definer
set search_path = public, extensions
as $$
declare
    stored text;
    given text;
begin
    if p_secret is null or length(p_secret) < 16 then
        return false;
    end if;
    given := encode(digest(p_secret, 'sha256'), 'hex');
    select secret_hash into stored from public.studio_gate where id = 1;
    return stored is not null and stored = given;
end;
$$;

revoke all on function public.studio_secret_ok(text) from public;

drop function if exists public.publish_studio_live(text, text, text, boolean);

create or replace function public.publish_studio_live(
    p_title text,
    p_speaker text,
    p_url text,
    p_live boolean,
    p_secret text
)
returns public.studio_live
language plpgsql
security definer
set search_path = public
as $$
declare
    row public.studio_live;
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    insert into public.studio_live (id, is_live, title, speaker, playback_url, updated_at)
    values (
        1,
        coalesce(p_live, false),
        left(coalesce(p_title, ''), 180),
        left(coalesce(p_speaker, ''), 120),
        nullif(left(coalesce(p_url, ''), 500), ''),
        now()
    )
    on conflict (id) do update set
        is_live = excluded.is_live,
        title = excluded.title,
        speaker = excluded.speaker,
        playback_url = excluded.playback_url,
        updated_at = now()
    returning * into row;

    if row.is_live and row.playback_url is not null then
        update public.events
        set status = 'ended', updated_at = now()
        where status = 'live';

        insert into public.events (title, description, start_time, status, live_stream_url, event_type)
        values (
            coalesce(nullif(row.title, ''), 'Culte en direct'),
            row.speaker,
            now(),
            'live',
            row.playback_url,
            'worship_service'
        );
    elsif not row.is_live then
        update public.events
        set status = 'ended', updated_at = now()
        where status = 'live';
    end if;

    return row;
end;
$$;

create or replace function public.studio_save_content(
    p_secret text,
    p_kind text,
    p_row jsonb
)
returns uuid
language plpgsql
security definer
set search_path = public
as $$
declare
    item_id uuid := coalesce(nullif(p_row->>'id', '')::uuid, gen_random_uuid());
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    if p_kind = 'sermons' then
        insert into public.sermons (id, title, speaker, date, theme, scripture_refs, summary, full_transcript, podcast_url, cover_image_url, is_published, reading_time_minutes, podcast_duration_seconds)
        values (
            item_id,
            coalesce(nullif(p_row->>'title', ''), 'Sans titre'),
            coalesce(nullif(p_row->>'speaker', ''), 'EECC'),
            coalesce((nullif(p_row->>'date', ''))::date, current_date),
            p_row->>'theme',
            p_row->>'scripture_refs',
            p_row->>'summary',
            p_row->>'full_transcript',
            coalesce(p_row->>'podcast_url', p_row->>'audio_url'),
            p_row->>'cover_image_url',
            coalesce((p_row->>'is_published')::boolean, true),
            coalesce((p_row->>'reading_time_minutes')::int, 5),
            coalesce((p_row->>'podcast_duration_seconds')::int, (p_row->>'duration_seconds')::int, 0)
        )
        on conflict (id) do update set
            title = coalesce(nullif(excluded.title, 'Sans titre'), sermons.title),
            speaker = coalesce(nullif(excluded.speaker, ''), sermons.speaker),
            theme = coalesce(excluded.theme, sermons.theme),
            scripture_refs = coalesce(excluded.scripture_refs, sermons.scripture_refs),
            summary = coalesce(excluded.summary, sermons.summary),
            full_transcript = coalesce(excluded.full_transcript, sermons.full_transcript),
            podcast_url = coalesce(excluded.podcast_url, sermons.podcast_url),
            cover_image_url = coalesce(excluded.cover_image_url, sermons.cover_image_url),
            is_published = coalesce((p_row->>'is_published')::boolean, sermons.is_published),
            updated_at = now();
    elsif p_kind = 'audio_summaries' then
        insert into public.audio_summaries (id, title, speaker, date, description, audio_url, duration_seconds, cover_image_url, is_published)
        values (
            item_id,
            coalesce(nullif(p_row->>'title', ''), 'Capsule'),
            coalesce(nullif(p_row->>'speaker', ''), 'EECC'),
            coalesce((nullif(p_row->>'date', ''))::date, current_date),
            p_row->>'description',
            coalesce(nullif(p_row->>'audio_url', ''), 'https://rwojdiomftillhsamjal.supabase.co'),
            coalesce((p_row->>'duration_seconds')::int, 0),
            p_row->>'cover_image_url',
            coalesce((p_row->>'is_published')::boolean, true)
        )
        on conflict (id) do update set
            title = coalesce(nullif(p_row->>'title', ''), audio_summaries.title),
            speaker = coalesce(nullif(p_row->>'speaker', ''), audio_summaries.speaker),
            description = coalesce(p_row->>'description', audio_summaries.description),
            audio_url = coalesce(nullif(p_row->>'audio_url', ''), audio_summaries.audio_url),
            is_published = coalesce((p_row->>'is_published')::boolean, audio_summaries.is_published),
            updated_at = now();
    elsif p_kind = 'short_videos' then
        insert into public.short_videos (id, title, description, speaker, date, video_url, thumbnail_url, duration_seconds, aspect_ratio, is_published)
        values (
            item_id,
            coalesce(nullif(p_row->>'title', ''), 'Clip'),
            p_row->>'description',
            p_row->>'speaker',
            coalesce((nullif(p_row->>'date', ''))::date, current_date),
            coalesce(nullif(p_row->>'video_url', ''), 'https://rwojdiomftillhsamjal.supabase.co'),
            p_row->>'thumbnail_url',
            coalesce((p_row->>'duration_seconds')::int, 0),
            coalesce(nullif(p_row->>'aspect_ratio', ''), '9:16'),
            coalesce((p_row->>'is_published')::boolean, true)
        )
        on conflict (id) do update set
            title = coalesce(nullif(p_row->>'title', ''), short_videos.title),
            description = coalesce(p_row->>'description', short_videos.description),
            video_url = coalesce(nullif(p_row->>'video_url', ''), short_videos.video_url),
            is_published = coalesce((p_row->>'is_published')::boolean, short_videos.is_published),
            updated_at = now();
    elsif p_kind = 'event_banners' then
        insert into public.event_banners (id, title, subtitle, image_url, link_url, display_order, is_published)
        values (
            item_id,
            coalesce(nullif(p_row->>'title', ''), 'Affiche'),
            p_row->>'subtitle',
            coalesce(nullif(p_row->>'image_url', ''), 'https://rwojdiomftillhsamjal.supabase.co'),
            p_row->>'link_url',
            coalesce((p_row->>'display_order')::int, 0),
            coalesce((p_row->>'is_published')::boolean, true)
        )
        on conflict (id) do update set
            title = coalesce(nullif(p_row->>'title', ''), event_banners.title),
            subtitle = coalesce(p_row->>'subtitle', event_banners.subtitle),
            image_url = coalesce(nullif(p_row->>'image_url', ''), event_banners.image_url),
            is_published = coalesce((p_row->>'is_published')::boolean, event_banners.is_published),
            updated_at = now();
    elsif p_kind = 'photo_albums' then
        insert into public.photo_albums (id, title, description, date, cover_image_url, photo_count, is_published)
        values (
            item_id,
            coalesce(nullif(p_row->>'title', ''), 'Album'),
            p_row->>'description',
            coalesce((nullif(p_row->>'date', ''))::date, current_date),
            p_row->>'cover_image_url',
            coalesce((p_row->>'photo_count')::int, 0),
            coalesce((p_row->>'is_published')::boolean, true)
        )
        on conflict (id) do update set
            title = coalesce(nullif(p_row->>'title', ''), photo_albums.title),
            description = coalesce(p_row->>'description', photo_albums.description),
            photo_count = coalesce((p_row->>'photo_count')::int, photo_albums.photo_count),
            is_published = coalesce((p_row->>'is_published')::boolean, photo_albums.is_published),
            updated_at = now();
    elsif p_kind = 'album_photos' then
        insert into public.album_photos (id, album_id, photo_url, thumbnail_url, caption, display_order, is_published)
        values (
            item_id,
            (p_row->>'album_id')::uuid,
            coalesce(nullif(p_row->>'photo_url', ''), 'https://rwojdiomftillhsamjal.supabase.co'),
            p_row->>'thumbnail_url',
            p_row->>'caption',
            coalesce((p_row->>'display_order')::int, 0),
            coalesce((p_row->>'is_published')::boolean, true)
        )
        on conflict (id) do update set
            caption = coalesce(p_row->>'caption', album_photos.caption),
            photo_url = coalesce(nullif(p_row->>'photo_url', ''), album_photos.photo_url),
            is_published = coalesce((p_row->>'is_published')::boolean, album_photos.is_published);
    else
        raise exception 'Type de contenu inconnu';
    end if;

    return item_id;
end;
$$;

create or replace function public.studio_remove_content(
    p_secret text,
    p_kind text,
    p_id uuid
)
returns void
language plpgsql
security definer
set search_path = public
as $$
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    if p_kind = 'sermons' then delete from public.sermons where id = p_id;
    elsif p_kind = 'audio_summaries' then delete from public.audio_summaries where id = p_id;
    elsif p_kind = 'short_videos' then delete from public.short_videos where id = p_id;
    elsif p_kind = 'event_banners' then delete from public.event_banners where id = p_id;
    elsif p_kind = 'photo_albums' then delete from public.photo_albums where id = p_id;
    elsif p_kind = 'album_photos' then delete from public.album_photos where id = p_id;
    else raise exception 'Type de contenu inconnu';
    end if;
end;
$$;

revoke all on function public.publish_studio_live(text, text, text, boolean, text) from public;
revoke all on function public.studio_save_content(text, text, jsonb) from public;
revoke all on function public.studio_remove_content(text, text, uuid) from public;
grant execute on function public.publish_studio_live(text, text, text, boolean, text) to anon, authenticated;
grant execute on function public.studio_save_content(text, text, jsonb) to anon, authenticated;
grant execute on function public.studio_remove_content(text, text, uuid) to anon, authenticated;

insert into storage.buckets (id, name, public)
values ('live', 'live', true)
on conflict (id) do update set public = true;

drop policy if exists "Lecture du direct public" on storage.objects;
create policy "Lecture du direct public"
on storage.objects for select
to public
using (bucket_id = 'live');

drop policy if exists "Ecriture du direct public" on storage.objects;
create policy "Ecriture du direct public"
on storage.objects for insert
to anon, authenticated
with check (bucket_id in ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries'));

drop policy if exists "Mise a jour du direct public" on storage.objects;
create policy "Mise a jour du direct public"
on storage.objects for update
to anon, authenticated
using (bucket_id in ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries'));

drop policy if exists "Suppression media studio" on storage.objects;
create policy "Suppression media studio"
on storage.objects for delete
to anon, authenticated
using (bucket_id in ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries'));


-- ##############################################################################
-- SOURCE : supabase/migrations/20261126140000_studio_caption.sql
-- ##############################################################################

alter table public.studio_live add column if not exists theme text not null default '';

create or replace function public.studio_set_live_caption(
    p_title text,
    p_speaker text,
    p_theme text,
    p_secret text
)
returns public.studio_live
language plpgsql
security definer
set search_path = public
as $$
declare
    row public.studio_live;
begin
    if not public.studio_secret_ok(p_secret) then
        raise exception 'Secret de régie refusé';
    end if;

    update public.studio_live
    set title = left(coalesce(p_title, ''), 180),
        speaker = left(coalesce(p_speaker, ''), 120),
        theme = left(coalesce(p_theme, ''), 180),
        updated_at = now()
    where id = 1
    returning * into row;

    update public.events
    set title = coalesce(nullif(row.title, ''), title),
        description = coalesce(nullif(row.speaker, ''), description),
        updated_at = now()
    where status = 'live';

    return row;
end;
$$;

revoke all on function public.studio_set_live_caption(text, text, text, text) from public;
grant execute on function public.studio_set_live_caption(text, text, text, text) to anon, authenticated;

do $$
begin
    alter publication supabase_realtime add table public.studio_live;
exception
    when duplicate_object then null;
    when undefined_object then null;
end $$;


-- ##############################################################################
-- SOURCE : supabase/migrations/20261211000000_ecosystem_improvements.sql
-- ##############################################################################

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


-- ##############################################################################
-- SOURCE : supabase/migrations/20261218000000_treasury_integrity.sql
-- ##############################################################################

-- ==============================================================================
-- EECC — Intégrité de la trésorerie
--   * withdrawal_requests.processed_at : la fonction withdrawal-verify-otp écrit
--     cette colonne ; sans elle, la mise à jour finale échouait et le retrait
--     restait bloqué au statut 'processing'.
--   * Cohérence brut / frais / net imposée par la base.
--   * Solde disponible par devise, calculé côté serveur avant tout retrait.
-- ==============================================================================

ALTER TABLE public.withdrawal_requests
    ADD COLUMN IF NOT EXISTS processed_at TIMESTAMPTZ;

-- NOT VALID : s'applique aux nouvelles lignes sans rejeter d'éventuelles
-- anciennes lignes incohérentes (à corriger puis valider à la main).
DO $$ BEGIN
    ALTER TABLE public.withdrawal_requests
        ADD CONSTRAINT withdrawal_amounts_consistent
        CHECK (fee >= 0 AND amount_net = amount_gross - fee) NOT VALID;
EXCEPTION WHEN duplicate_object THEN NULL;
END $$;

-- Solde disponible = dons confirmés (moins les frais du prestataire)
--                  - retraits engagés (en attente de code, en cours ou terminés).
-- p_exclude_withdrawal permet de recontrôler une demande sans la compter deux fois.
CREATE OR REPLACE FUNCTION public.treasury_available_balance(
    p_currency TEXT,
    p_exclude_withdrawal UUID DEFAULT NULL
)
RETURNS NUMERIC
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
    SELECT
        coalesce((
            SELECT sum(d.amount - coalesce(d.provider_fee, 0))
            FROM public.donations d
            WHERE d.status = 'confirmed' AND d.currency = p_currency
        ), 0)
        -
        coalesce((
            SELECT sum(w.amount_gross)
            FROM public.withdrawal_requests w
            WHERE w.currency = p_currency
              AND w.status IN ('pending_otp', 'otp_verified', 'processing', 'completed', 'pending')
              AND (p_exclude_withdrawal IS NULL OR w.id <> p_exclude_withdrawal)
        ), 0);
$$;

-- Réservée aux Edge Functions (clé service_role).
REVOKE ALL ON FUNCTION public.treasury_available_balance(TEXT, UUID) FROM PUBLIC, anon, authenticated;
GRANT EXECUTE ON FUNCTION public.treasury_available_balance(TEXT, UUID) TO service_role;


-- ##############################################################################
-- SOURCE : supabase/migrations/20261218000100_bible_audio_bucket.sql
-- ##############################################################################

-- ==============================================================================
-- EECC — Bucket des chapitres audio de la Bible (voix EECC clonées)
-- Chemin des fichiers : <voice_id>/<book_key>/<chapitre>.wav
--   ex. flora/Genesis/1.wav — produits et envoyés par scripts/clone_bible_voices.py
-- Format WAV PCM 16 bits mono 24 kHz : environ 13 Go pour la Bible entière.
-- Le plan gratuit de Supabase ne compte que 1 Go de stockage : il faut un plan
-- payant (Pro : 100 Go inclus) pour héberger toute la Bible en WAV.
-- Bucket public en lecture : EECC TV télécharge chaque chapitre puis le garde
-- sur le téléphone pour l'écoute hors-ligne. L'envoi se fait avec la clé
-- service_role (script), qui n'a pas besoin de politique RLS.
-- ==============================================================================

INSERT INTO storage.buckets (id, name, public, file_size_limit, allowed_mime_types)
VALUES (
    'bible-audio',
    'bible-audio',
    true,
    52428800, -- 50 Mo max par chapitre (le plus long, Psaume 119, fait environ 42 Mo en WAV)
    ARRAY['audio/wav', 'audio/x-wav', 'audio/wave']
)
ON CONFLICT (id) DO UPDATE SET
    public = EXCLUDED.public,
    file_size_limit = EXCLUDED.file_size_limit,
    allowed_mime_types = EXCLUDED.allowed_mime_types;


-- ##############################################################################
-- SOURCE : supabase/migrations/20261221000000_live_heartbeat_and_replays.sql
-- ##############################################################################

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


-- ##############################################################################
-- SOURCE : supabase/migrations/20261222000000_live_feed.sql
-- ##############################################################################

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


-- ##############################################################################
-- SOURCE : supabase/migrations/20261228000000_close_public_data.sql
-- ##############################################################################

-- ==============================================================================
-- Données accessibles à n'importe qui avec la clé publique des applications
--
-- Peut être appliquée tout de suite : les applications ne lisent que leur propre
-- profil, les dons sont créés par la fonction create-donation-intent (clé serveur).
--
-- Avant cette migration, sans être connecté, on pouvait :
--   * lire les e-mails, téléphones et empreintes de code OTP de tous les inscrits ;
--   * insérer un don « confirmé » inventé, qui gonflait le solde de la trésorerie ;
--   * écrire de fausses lignes dans le journal d'audit.
-- ==============================================================================

-- Profils : chacun lit le sien ; l'admin et le trésorier lisent tout.
DROP POLICY IF EXISTS "Profiles visibles publiquement" ON public.profiles;
DROP POLICY IF EXISTS "Chacun lit son propre profil" ON public.profiles;
CREATE POLICY "Chacun lit son propre profil"
ON public.profiles FOR SELECT TO authenticated
USING (auth.uid() = id OR public.is_admin() OR public.is_treasurer());

-- Rôles : on ne voit plus qui est administrateur.
DROP POLICY IF EXISTS "Rôles visibles par les utilisateurs authentifiés" ON public.user_roles;
DROP POLICY IF EXISTS "Chacun lit ses propres rôles" ON public.user_roles;
CREATE POLICY "Chacun lit ses propres rôles"
ON public.user_roles FOR SELECT TO authenticated
USING (user_id = auth.uid() OR public.is_admin());

-- Dons : seules les fonctions serveur en créent.
DROP POLICY IF EXISTS "Tout le monde peut créer une intention de don" ON public.donations;

-- Journal d'audit : écrit uniquement par le serveur et les déclencheurs.
DROP POLICY IF EXISTS "Insertion de logs autorisee pour les utilisateurs authentifies" ON public.audit_logs;
DO $$
DECLARE
    f regprocedure;
BEGIN
    FOR f IN SELECT p.oid::regprocedure FROM pg_proc p
             WHERE p.pronamespace = 'public'::regnamespace AND p.proname = 'log_audit_event'
    LOOP
        EXECUTE format('REVOKE ALL ON FUNCTION %s FROM PUBLIC, anon, authenticated', f);
        EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO service_role', f);
    END LOOP;
END $$;


-- ##############################################################################
-- SOURCE : supabase/migrations/20261228000001_storage_studio_only.sql
-- ##############################################################################

-- ==============================================================================
-- Fichiers du direct et des médias : écriture réservée à la régie
--
-- ⚠️ ORDRE OBLIGATOIRE : installer d'abord le nouveau EECC Studio (il envoie
-- l'en-tête « x-studio-secret »). Appliquée avec un ancien Studio, cette
-- migration bloque l'envoi du direct et des médias.
--
-- Avant : la clé publique présente dans les applications suffisait pour remplacer
-- la vidéo du direct chez tous les fidèles, ou supprimer podcasts et photos.
-- La lecture reste publique.
--
-- Vérifier après application : lancer un direct et publier une photo depuis Studio.
-- En cas de refus, revenir en arrière avec le bloc « RETOUR » en bas de fichier.
-- ==============================================================================

CREATE OR REPLACE FUNCTION public.studio_request_ok()
RETURNS boolean
LANGUAGE sql
STABLE
SECURITY DEFINER
SET search_path = public
AS $$
    SELECT public.studio_secret_ok(
        nullif(current_setting('request.headers', true), '')::json ->> 'x-studio-secret'
    );
$$;

REVOKE ALL ON FUNCTION public.studio_request_ok() FROM PUBLIC;
GRANT EXECUTE ON FUNCTION public.studio_request_ok() TO anon, authenticated;

DROP POLICY IF EXISTS "Ecriture du direct public" ON storage.objects;
CREATE POLICY "Ecriture du direct public"
ON storage.objects FOR INSERT TO anon, authenticated
WITH CHECK (
    bucket_id IN ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries')
    AND (SELECT public.studio_request_ok())
);

DROP POLICY IF EXISTS "Mise a jour du direct public" ON storage.objects;
CREATE POLICY "Mise a jour du direct public"
ON storage.objects FOR UPDATE TO anon, authenticated
USING (
    bucket_id IN ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries')
    AND (SELECT public.studio_request_ok())
);

DROP POLICY IF EXISTS "Suppression media studio" ON storage.objects;
CREATE POLICY "Suppression media studio"
ON storage.objects FOR DELETE TO anon, authenticated
USING (
    bucket_id IN ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries')
    AND (SELECT public.studio_request_ok())
);

-- La suppression et le remplacement ont besoin de « voir » le fichier : lecture des
-- métadonnées réservée à la régie (la lecture publique des fichiers ne change pas).
DROP POLICY IF EXISTS "Liste des medias par la regie" ON storage.objects;
CREATE POLICY "Liste des medias par la regie"
ON storage.objects FOR SELECT TO anon, authenticated
USING (
    bucket_id IN ('live', 'podcasts', 'audio-summaries', 'short-videos', 'banners', 'photo-galleries')
    AND (SELECT public.studio_request_ok())
);

-- ------------------------------------------------------------------------------
-- RETOUR (à exécuter seulement si la régie est refusée) :
--
--   ALTER POLICY "Ecriture du direct public" ON storage.objects
--     WITH CHECK (bucket_id IN ('live','podcasts','audio-summaries','short-videos','banners','photo-galleries'));
--   ALTER POLICY "Mise a jour du direct public" ON storage.objects
--     USING (bucket_id IN ('live','podcasts','audio-summaries','short-videos','banners','photo-galleries'));
--   ALTER POLICY "Suppression media studio" ON storage.objects
--     USING (bucket_id IN ('live','podcasts','audio-summaries','short-videos','banners','photo-galleries'));
-- ------------------------------------------------------------------------------


-- ##############################################################################
-- SOURCE : supabase/migrations/20261229000000_bible_audio_m4a.sql
-- ##############################################################################

-- ==============================================================================
-- EECC — Chapitres audio de la Bible en M4A
-- Les chapitres passent du WAV au M4A (AAC 64 kbit/s) : environ six fois plus
-- légers, soit 2 à 2,5 Go pour la Bible entière.
-- Chemin des fichiers : <voice_id>/<book_key>/<chapitre>.m4a
-- Le WAV reste accepté pour les fichiers déjà envoyés.
-- ==============================================================================

UPDATE storage.buckets
SET allowed_mime_types = ARRAY['audio/mp4', 'audio/x-m4a', 'audio/wav', 'audio/x-wav', 'audio/wave']
WHERE id = 'bible-audio';


-- ##############################################################################
-- SOURCE : supabase/seed.sql
-- ##############################################################################

-- ==============================================================================
-- EECC Ecosystem - Données Initiales (Seed Data)
-- ==============================================================================

-- 1. PARAMÈTRE INITIAL DE TRÉSORERIE
-- L'adresse e-mail de réception du code de retrait sera configurée manuellement dans EECC Studio
INSERT INTO public.treasury_settings (
    id,
    verified_security_email,
    email_verification_status,
    otp_validity_minutes,
    max_otp_attempts
) VALUES (
    1,
    NULL,
    'pending',
    5,
    5
) ON CONFLICT (id) DO NOTHING;

-- 2. IMPLANTATION PRINCIPALE DE L'ÉGLISE
INSERT INTO public.churches (
    id,
    name,
    description,
    address,
    city,
    country,
    phone,
    email,
    is_main_campus,
    schedules
) VALUES (
    'a0000000-0000-0000-0000-000000000001',
    'Église Évangélique les Cohéritiers du Christ (EECC) — Siège Principal',
    'Communauté vivante d''adoration, d''enseignement et d''impact.',
    'Avenue de la Paix, Quartier Résidentiel',
    'Matadi',
    'RDC',
    '+243 81 000 0000',
    'contact@eecc-eglise.org',
    true,
    '[
        {"day": "Dimanche", "time": "08:30", "label": "Premier Culte"},
        {"day": "Dimanche", "time": "11:00", "label": "Deuxième Culte"},
        {"day": "Mercredi", "time": "17:30", "label": "Étude Biblique & Prière"}
    ]'::jsonb
) ON CONFLICT DO NOTHING;

-- 3. LIVRES DE LA BIBLE (Exemples clés de l'Ancien et Nouveau Testament)
INSERT INTO public.bible_books (id, code, name, testament, chapter_count) VALUES
    (1, 'GEN', 'Genèse', 'OT', 50),
    (2, 'EXO', 'Exode', 'OT', 40),
    (19, 'PSA', 'Psaumes', 'OT', 150),
    (20, 'PRO', 'Proverbes', 'OT', 31),
    (40, 'MAT', 'Matthieu', 'NT', 28),
    (41, 'MRK', 'Marc', 'NT', 16),
    (42, 'LUK', 'Luc', 'NT', 24),
    (43, 'JHN', 'Jean', 'NT', 21),
    (44, 'ACT', 'Actes des Apôtres', 'NT', 28),
    (45, 'ROM', 'Romains', 'NT', 16),
    (66, 'REV', 'Apocalypse', 'NT', 22)
ON CONFLICT (id) DO NOTHING;

-- 4. ÉVÉNEMENT / CULTE DE DÉMONSTRATION
INSERT INTO public.events (
    id,
    church_id,
    title,
    description,
    start_time,
    end_time,
    event_type,
    status
) VALUES (
    'b0000000-0000-0000-0000-000000000001',
    'a0000000-0000-0000-0000-000000000001',
    'Culte de Célébration & Louange',
    'Venez célébrer la grandeur de Dieu dans la louange et la parole.',
    NOW() + INTERVAL '2 days',
    NOW() + INTERVAL '2 days 2 hours',
    'worship_service',
    'scheduled'
) ON CONFLICT DO NOTHING;
