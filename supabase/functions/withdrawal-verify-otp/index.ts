// ==============================================================================
// EECC Ecosystem - Edge Function : withdrawal-verify-otp
// Vérification sécurisée du code OTP et déclenchement du décaissement Maishapay
// Conforme à la Section 20.3 & 20.5 du cahier des charges
// ==============================================================================

import { serve } from "https://deno.land/std@0.177.0/http/server.ts";
import { createClient } from "https://esm.sh/@supabase/supabase-js@2.39.0";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type",
};

async function hashOtpWithSalt(otp: string, salt: string): Promise<string> {
  const encoder = new TextEncoder();
  const data = encoder.encode(otp.toUpperCase().trim() + salt);
  const hashBuffer = await crypto.subtle.digest("SHA-256", data);
  const hashArray = Array.from(new Uint8Array(hashBuffer));
  return hashArray.map((b) => b.toString(16).padStart(2, "0")).join("");
}

serve(async (req) => {
  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  try {
    const supabaseUrl = Deno.env.get("SUPABASE_URL")!;
    const supabaseServiceKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!;
    const maishapaySecretKey = Deno.env.get("MAISHAPAY_SECRET_KEY");
    const maishapayApiUrl = Deno.env.get("MAISHAPAY_API_URL") || "https://api.maishapay.net/v1";

    // Sans clé Maishapay, aucun argent ne peut partir : on refuse avant de
    // consommer le code, au lieu de marquer le retrait « completed » à tort.
    if (!maishapaySecretKey) {
      return new Response(
        JSON.stringify({ error: "Décaissement non configuré : MAISHAPAY_SECRET_KEY manque côté serveur. Aucun retrait n'a été effectué." }),
        { status: 503, headers: { ...corsHeaders, "Content-Type": "application/json" } },
      );
    }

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

    const { withdrawal_id, otp_code } = await req.json();

    if (!withdrawal_id || !otp_code || typeof otp_code !== "string" || otp_code.trim().length !== 5) {
      return new Response(JSON.stringify({ error: "Le code de vérification doit comporter exactement 5 caractères." }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Récupérer la demande
    const { data: withdrawal, error: wError } = await supabaseClient
      .from("withdrawal_requests")
      .select("*")
      .eq("id", withdrawal_id)
      .single();

    if (wError || !withdrawal) {
      return new Response(JSON.stringify({ error: "Demande de retrait introuvable" }), {
        status: 404,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Vérifications d'état
    if (withdrawal.status !== "pending_otp") {
      return new Response(JSON.stringify({ error: `La demande n'est pas en attente de code (statut actuel: ${withdrawal.status})` }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Vérification de l'expiration
    if (new Date(withdrawal.otp_expires_at) < new Date()) {
      await supabaseClient
        .from("withdrawal_requests")
        .update({ status: "otp_expired" })
        .eq("id", withdrawal_id);

      return new Response(JSON.stringify({ error: "Le code de vérification a expiré. Veuillez demander un nouveau code." }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Vérification du nombre maximal d'essais (max 5)
    if (withdrawal.otp_attempts >= 5) {
      await supabaseClient
        .from("withdrawal_requests")
        .update({ status: "locked" })
        .eq("id", withdrawal_id);

      return new Response(JSON.stringify({ error: "Nombre maximal d'essais atteint. Cette demande a été verrouillée pour des raisons de sécurité." }), {
        status: 403,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // L'essai est compté AVANT de comparer le code, et seulement si le compteur n'a pas
    // changé entre-temps : des essais envoyés en parallèle ne contournent pas la limite de 5.
    const nextAttempts = withdrawal.otp_attempts + 1;
    const { data: counted, error: countError } = await supabaseClient
      .from("withdrawal_requests")
      .update({ otp_attempts: nextAttempts })
      .eq("id", withdrawal_id)
      .eq("status", "pending_otp")
      .eq("otp_attempts", withdrawal.otp_attempts)
      .select("id");
    if (countError) throw countError;

    if (!counted || counted.length === 0) {
      return new Response(JSON.stringify({ error: "Un autre essai est en cours. Réessayez dans un instant." }), {
        status: 409,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Comparaison du hachage
    const computedHash = await hashOtpWithSalt(otp_code, withdrawal.otp_salt);
    if (computedHash !== withdrawal.otp_hash) {
      const willLock = nextAttempts >= 5;

      if (willLock) {
        await supabaseClient
          .from("withdrawal_requests")
          .update({ status: "locked" })
          .eq("id", withdrawal_id)
          .eq("status", "pending_otp");
      }

      await supabaseClient.rpc("log_audit_event", {
        p_actor_id: user.id,
        p_action: "OTP_FAILED_ATTEMPT",
        p_entity_type: "withdrawal_requests",
        p_entity_id: withdrawal_id,
        p_metadata: { attempts: nextAttempts, locked: willLock },
      });

      return new Response(
        JSON.stringify({
          error: "Code de vérification incorrect.",
          remaining_attempts: Math.max(0, 5 - nextAttempts),
        }),
        {
          status: 400,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        }
      );
    }

    // Succès de la vérification OTP. La demande est « réservée » en une seule opération :
    // si deux validations arrivent en même temps, une seule peut déclencher le décaissement.
    const { data: claimed, error: claimError } = await supabaseClient
      .from("withdrawal_requests")
      .update({
        status: "otp_verified",
        otp_verified_at: new Date().toISOString(),
      })
      .eq("id", withdrawal_id)
      .eq("status", "pending_otp")
      .select("id");
    if (claimError) throw claimError;

    if (!claimed || claimed.length === 0) {
      return new Response(JSON.stringify({ error: "Cette demande de retrait est déjà en cours de traitement." }), {
        status: 409,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    await supabaseClient.rpc("log_audit_event", {
      p_actor_id: user.id,
      p_action: "OTP_VERIFIED_SUCCESS",
      p_entity_type: "withdrawal_requests",
      p_entity_id: withdrawal_id,
      p_metadata: { reference: withdrawal.reference },
    });

    // Nouveau contrôle du solde au moment du décaissement : d'autres retraits
    // ont pu être engagés depuis la création de cette demande.
    const { data: available, error: balanceError } = await supabaseClient.rpc(
      "treasury_available_balance",
      { p_currency: withdrawal.currency, p_exclude_withdrawal: withdrawal_id },
    );
    if (balanceError) throw balanceError;

    if (Math.round(Number(withdrawal.amount_gross) * 100) > Math.round(Number(available ?? 0) * 100)) {
      const reason = "Solde insuffisant au moment du décaissement";
      await supabaseClient
        .from("withdrawal_requests")
        .update({ status: "failed", failure_reason: reason, processed_at: new Date().toISOString() })
        .eq("id", withdrawal_id);

      await supabaseClient.rpc("log_audit_event", {
        p_actor_id: user.id,
        p_action: "WITHDRAWAL_FAILED",
        p_entity_type: "withdrawal_requests",
        p_entity_id: withdrawal_id,
        p_metadata: { reference: withdrawal.reference, reason, available, currency: withdrawal.currency },
      });

      return new Response(
        JSON.stringify({ success: false, status: "failed", error: reason, available }),
        { status: 400, headers: { ...corsHeaders, "Content-Type": "application/json" } },
      );
    }

    // Passer à l'état de traitement auprès de Maishapay
    await supabaseClient
      .from("withdrawal_requests")
      .update({ status: "processing" })
      .eq("id", withdrawal_id);

    // Déclenchement de l'ordre de décaissement (Disbursement) auprès de Maishapay si configuré
    let providerSuccess = false;
    // Seule une référence renvoyée par Maishapay est enregistrée (jamais inventée).
    let providerRef: string | null = null;
    let failureMsg: string | null = null;

    if (maishapaySecretKey) {
      try {
        const maishaRes = await fetch(`${maishapayApiUrl}/disbursements`, {
          method: "POST",
          headers: {
            "Authorization": `Bearer ${maishapaySecretKey}`,
            "Content-Type": "application/json",
          },
          body: JSON.stringify({
            reference: withdrawal.reference,
            amount: withdrawal.amount_net,
            // Libellés stockés -> codes ISO 4217 attendus par le prestataire
            currency: ({ FCFA: "XAF", FC: "CDF" } as Record<string, string>)[withdrawal.currency] ?? withdrawal.currency,
            destination_account: withdrawal.destination_account,
            provider: withdrawal.destination_provider,
          }),
        });

        if (maishaRes.ok) {
          const maishaData = await maishaRes.json();
          providerSuccess = true;
          providerRef = maishaData.transaction_id || maishaData.transactionId || null;
        } else {
          const errBody = await maishaRes.text();
          failureMsg = `Erreur prestataire: ${errBody}`;
        }
      } catch (pErr) {
        failureMsg = (pErr as Error).message;
      }
    }

    const finalStatus = providerSuccess ? "completed" : "failed";

    await supabaseClient
      .from("withdrawal_requests")
      .update({
        status: finalStatus,
        provider_reference: providerRef,
        failure_reason: failureMsg,
        processed_at: new Date().toISOString(),
      })
      .eq("id", withdrawal_id);

    await supabaseClient.rpc("log_audit_event", {
      p_actor_id: user.id,
      p_action: providerSuccess ? "WITHDRAWAL_COMPLETED" : "WITHDRAWAL_FAILED",
      p_entity_type: "withdrawal_requests",
      p_entity_id: withdrawal_id,
      p_metadata: {
        reference: withdrawal.reference,
        amount_net: withdrawal.amount_net,
        currency: withdrawal.currency,
        provider_reference: providerRef,
        status: finalStatus,
      },
    });

    return new Response(
      JSON.stringify({
        success: providerSuccess,
        status: finalStatus,
        provider_reference: providerRef,
        error: failureMsg,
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
