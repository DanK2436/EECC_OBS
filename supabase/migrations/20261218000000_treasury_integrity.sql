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
