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
