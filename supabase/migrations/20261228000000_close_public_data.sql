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
