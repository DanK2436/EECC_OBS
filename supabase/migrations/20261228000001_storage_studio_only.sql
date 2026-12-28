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
