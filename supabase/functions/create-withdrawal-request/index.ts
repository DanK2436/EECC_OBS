// ==============================================================================
// EECC Ecosystem - Edge Function : create-withdrawal-request
// Création d'une demande de retrait de trésorerie (brouillon)
// Conforme à la Section 20.3 du cahier des charges
// ==============================================================================

import { serve } from "https://deno.land/std@0.177.0/http/server.ts";
import { createClient } from "https://esm.sh/@supabase/supabase-js@2.39.0";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type",
};

function generateReference(): string {
  const now = new Date();
  const date = now.toISOString().slice(0, 10).replace(/-/g, "");
  const random = Math.floor(Math.random() * 10000)
    .toString()
    .padStart(4, "0");
  return `WDR-${date}-${random}`;
}

serve(async (req) => {
  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  try {
    const supabaseUrl = Deno.env.get("SUPABASE_URL")!;
    const supabaseServiceKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!;

    const authHeader = req.headers.get("Authorization");
    if (!authHeader) {
      return new Response(JSON.stringify({ error: "Non autorisé" }), {
        status: 401,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const supabaseClient = createClient(supabaseUrl, supabaseServiceKey);
    const token = authHeader.replace("Bearer ", "");
    const { data: { user }, error: userError } = await supabaseClient.auth.getUser(token);

    if (userError || !user) {
      return new Response(JSON.stringify({ error: "Session invalide" }), {
        status: 401,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Vérifier les permissions du rôle (Trésorier ou Admin)
    // .limit(1) : un compte peut être admin ET trésorier (deux lignes).
    const { data: userRoles } = await supabaseClient
      .from("user_roles")
      .select("role")
      .eq("user_id", user.id)
      .in("role", ["treasurer", "admin"])
      .limit(1);

    if (!userRoles || userRoles.length === 0) {
      return new Response(JSON.stringify({ error: "Permissions insuffisantes (Rôle Trésorier requis)" }), {
        status: 403,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const {
      amount_gross,
      fee,
      amount_net,
      currency,
      destination_account,
      destination_provider,
    } = await req.json();

    const badRequest = (message: string, extra: Record<string, unknown> = {}) =>
      new Response(JSON.stringify({ error: message, ...extra }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });

    // Montants recalculés côté serveur, en centimes, pour ne pas dépendre du client.
    const grossCents = Math.round(Number(amount_gross) * 100);
    const feeCents = Math.round(Number(fee ?? 0) * 100);

    if (!Number.isFinite(grossCents) || grossCents <= 0) {
      return badRequest("Montant brut invalide");
    }
    if (!Number.isFinite(feeCents) || feeCents < 0 || feeCents >= grossCents) {
      return badRequest("Frais invalides (ils doivent être positifs et inférieurs au montant brut)");
    }

    const netCents = grossCents - feeCents;
    if (amount_net !== undefined && amount_net !== null &&
        Math.round(Number(amount_net) * 100) !== netCents) {
      return badRequest("Montant net incohérent : il doit être égal au brut moins les frais");
    }

    const grossAmount = grossCents / 100;
    const feeAmount = feeCents / 100;
    const netAmount = netCents / 100;

    const withdrawalCurrency = String(currency || "USD").trim().toUpperCase();
    if (!["USD", "GBP", "FCFA", "FC"].includes(withdrawalCurrency)) {
      return badRequest("Devise non prise en charge (USD, GBP, FCFA, FC)");
    }

    if (!destination_account || !destination_provider) {
      return badRequest("Destination et fournisseur requis");
    }

    // Le retrait ne peut pas dépasser les dons confirmés encore disponibles dans cette devise.
    const { data: available, error: balanceError } = await supabaseClient.rpc(
      "treasury_available_balance",
      { p_currency: withdrawalCurrency },
    );
    if (balanceError) throw balanceError;

    const availableCents = Math.round(Number(available ?? 0) * 100);
    if (grossCents > availableCents) {
      return badRequest("Solde insuffisant pour ce retrait", {
        available: availableCents / 100,
        currency: withdrawalCurrency,
      });
    }

    const reference = generateReference();

    const { data: withdrawal, error: wError } = await supabaseClient
      .from("withdrawal_requests")
      .insert({
        reference,
        requested_by: user.id,
        amount_gross: grossAmount,
        fee: feeAmount,
        amount_net: netAmount,
        currency: withdrawalCurrency,
        destination_account,
        destination_provider,
        status: "draft",
      })
      .select()
      .single();

    if (wError) throw wError;

    // Journaliser la création de la demande
    await supabaseClient.rpc("log_audit_event", {
      p_actor_id: user.id,
      p_action: "WITHDRAWAL_INITIATED",
      p_entity_type: "withdrawal_requests",
      p_entity_id: withdrawal.id,
      p_metadata: {
        reference: withdrawal.reference,
        amount_gross: grossAmount,
        fee: feeAmount,
        amount_net: netAmount,
        currency: withdrawalCurrency,
        destination_provider,
      },
    });

    return new Response(
      JSON.stringify({
        success: true,
        withdrawal: {
          id: withdrawal.id,
          reference: withdrawal.reference,
          status: withdrawal.status,
          amount_gross: grossAmount,
          fee: feeAmount,
          amount_net: netAmount,
          currency: withdrawalCurrency,
        },
      }),
      {
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      }
    );
  } catch (error) {
    return new Response(JSON.stringify({ error: (error as Error).message }), {
      status: 500,
      headers: { ...corsHeaders, "Content-Type": "application/json" },
    });
  }
});
