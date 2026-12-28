// ==============================================================================
// EECC Ecosystem - Edge Function : maishapay-webhook
// Réception et validation sécurisée des notifications de paiement Maishapay
// ==============================================================================

import { serve } from "https://deno.land/std@0.177.0/http/server.ts";
import { createClient } from "https://esm.sh/@supabase/supabase-js@2.39.0";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type, x-maishapay-signature",
};

async function verifyHmacSignature(secret: string, payload: string, signature: string): Promise<boolean> {
  try {
    const key = await crypto.subtle.importKey(
      "raw",
      new TextEncoder().encode(secret),
      { name: "HMAC", hash: "SHA-256" },
      false,
      ["verify"]
    );
    const sigBuffer = Uint8Array.from(atob(signature), (c) => c.charCodeAt(0));
    return await crypto.subtle.verify("HMAC", key, sigBuffer, new TextEncoder().encode(payload));
  } catch {
    return false;
  }
}

function constantTimeEq(a: string, b: string): boolean {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) {
    diff |= a.charCodeAt(i) ^ b.charCodeAt(i);
  }
  return diff === 0;
}

serve(async (req) => {
  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  try {
    const supabaseUrl = Deno.env.get("SUPABASE_URL")!;
    const supabaseServiceKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!;
    const webhookSecret = Deno.env.get("MAISHAPAY_WEBHOOK_SECRET");

    if (!webhookSecret) {
      return new Response(JSON.stringify({ error: "Webhook non configuré côté serveur" }), {
        status: 500,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const rawBody = await req.text();
    const incomingSignature = req.headers.get("x-maishapay-signature");

    if (!incomingSignature) {
      return new Response(JSON.stringify({ error: "Signature webhook manquante" }), {
        status: 401,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    let signatureValid = false;
    if (incomingSignature.startsWith("sha256=")) {
      signatureValid = await verifyHmacSignature(webhookSecret, rawBody, incomingSignature.slice(7));
    } else {
      signatureValid = constantTimeEq(webhookSecret, incomingSignature);
    }

    if (!signatureValid) {
      return new Response(JSON.stringify({ error: "Signature webhook invalide" }), {
        status: 401,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    let payload: {
      reference?: string;
      transactionReference?: string;
      transaction_id?: string;
      transactionId?: string;
      status?: string | number;
      fee?: number;
    };
    try {
      payload = JSON.parse(rawBody);
    } catch {
      return new Response(JSON.stringify({ error: "Corps de requête invalide" }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const reference = payload.reference || payload.transactionReference;
    const transactionId = payload.transaction_id || payload.transactionId;
    const rawStatus = String(payload.status || "").toUpperCase();

    if (!reference) {
      return new Response(JSON.stringify({ error: "Référence de transaction manquante" }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const supabaseClient = createClient(supabaseUrl, supabaseServiceKey);

    const { data: donation, error: dError } = await supabaseClient
      .from("donations")
      .select("*")
      .eq("reference", reference)
      .single();

    if (dError || !donation) {
      return new Response(JSON.stringify({ error: "Don introuvable" }), {
        status: 404,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    let targetStatus = "pending";
    if (["SUCCESS", "COMPLETED", "CONFIRMED", "PAID", "200"].includes(rawStatus)) {
      targetStatus = "confirmed";
    } else if (["FAILED", "CANCELLED", "DECLINED", "ERROR"].includes(rawStatus)) {
      targetStatus = "failed";
    }

    // Rien à faire : même statut, statut inconnu (« pending »), ou don déjà confirmé.
    // Un don confirmé n'est jamais rétrogradé par une notification tardive ou rejouée.
    if (donation.status === targetStatus || targetStatus === "pending" || donation.status === "confirmed") {
      return new Response(
        JSON.stringify({ received: true, status: donation.status, idempotent: true }),
        { status: 200, headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    // Les frais doivent rester entre 0 et le montant du don (ils entrent dans le solde).
    const fee = Number(payload.fee);
    const feeIsValid = payload.fee !== undefined && Number.isFinite(fee) && fee >= 0 && fee <= Number(donation.amount);

    const { data: updated, error: updateError } = await supabaseClient
      .from("donations")
      .update({
        status: targetStatus,
        ussd_status: targetStatus === "confirmed" ? "confirmed" : "failed",
        provider_transaction_id: transactionId || donation.provider_transaction_id,
        provider_fee: feeIsValid ? fee : donation.provider_fee,
      })
      .eq("id", donation.id)
      .neq("status", "confirmed")
      .select("id");
    // En cas d'erreur, répondre 500 pour que Maishapay renvoie la notification.
    if (updateError) throw updateError;
    if (!updated || updated.length === 0) {
      return new Response(
        JSON.stringify({ received: true, status: "confirmed", idempotent: true }),
        { status: 200, headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    await supabaseClient.rpc("log_audit_event", {
      p_actor_id: donation.donor_id || null,
      p_action: targetStatus === "confirmed" ? "DONATION_CONFIRMED" : "DONATION_FAILED",
      p_entity_type: "donations",
      p_entity_id: donation.id,
      p_metadata: {
        reference: donation.reference,
        amount: donation.amount,
        currency: donation.currency,
        provider_transaction_id: transactionId,
        status: targetStatus,
      },
    });

    return new Response(JSON.stringify({ received: true, status: targetStatus }), {
      headers: { ...corsHeaders, "Content-Type": "application/json" },
    });
  } catch (error) {
    return new Response(JSON.stringify({ error: (error as Error).message }), {
      status: 500,
      headers: { ...corsHeaders, "Content-Type": "application/json" },
    });
  }
});
