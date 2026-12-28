// ==============================================================================
// EECC Ecosystem - Edge Function : create-donation-intent
// Création sécurisée d'intention de don Maishapay :
//   - Devises : USD ($), GBP (£), FCFA (XAF), FC (CDF)
//   - Canaux : Mobile Money Push USSD (M-Pesa, Airtel Money, Orange Money, Afrimoney)
//              et Carte Bancaire (Checkout officiel Maishapay)
// ==============================================================================

import { serve } from "https://deno.land/std@0.177.0/http/server.ts";
import { createClient } from "https://esm.sh/@supabase/supabase-js@2.39.0";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type",
};

// dbCurrency : libellé stocké (lu par EECC TV et EECC Studio).
// apiCurrency : code ISO 4217 envoyé à Maishapay.
// "FCFA" désigne ici le franc CFA d'Afrique centrale (XAF). Le franc CFA
// d'Afrique de l'Ouest (XOF) est une autre monnaie : il est refusé plutôt que
// confondu. Une devise inconnue est refusée au lieu de devenir des dollars.
function normalizeCurrency(input?: string): { dbCurrency: string; apiCurrency: string } | null {
  const c = (input || "USD").trim().toUpperCase();
  switch (c) {
    case "£":
    case "GBP":
      return { dbCurrency: "GBP", apiCurrency: "GBP" };
    case "FCFA":
    case "XAF":
      return { dbCurrency: "FCFA", apiCurrency: "XAF" };
    case "FC":
    case "CDF":
      return { dbCurrency: "FC", apiCurrency: "CDF" };
    case "$":
    case "USD":
      return { dbCurrency: "USD", apiCurrency: "USD" };
    default:
      return null;
  }
}

function normalizeMethodAndProvider(methodInput?: string, channelInput?: string): {
  dbMethod: "mobile_money" | "card";
  channelLabel: string;
  maishapayProvider: string;
} {
  const rawMethod = (methodInput || "").toLowerCase();
  const rawChannel = (channelInput || "").trim();
  const isCard = rawMethod.includes("card") || rawMethod.includes("carte") || rawChannel.toLowerCase().includes("carte") || rawChannel.toLowerCase().includes("visa");

  if (isCard) {
    return {
      dbMethod: "card",
      channelLabel: rawChannel || "Visa / Mastercard",
      maishapayProvider: "CARD",
    };
  }

  const chLower = rawChannel.toLowerCase();
  let maishapayProvider = "MPESA";
  let label = rawChannel || "M-Pesa";

  if (chLower.includes("airtel")) {
    maishapayProvider = "AIRTEL";
    label = "Airtel Money";
  } else if (chLower.includes("orange")) {
    maishapayProvider = "ORANGE";
    label = "Orange Money";
  } else if (chLower.includes("afri")) {
    maishapayProvider = "AFRIMONEY";
    label = "Afrimoney";
  } else {
    maishapayProvider = "MPESA";
    label = "M-Pesa";
  }

  return {
    dbMethod: "mobile_money",
    channelLabel: label,
    maishapayProvider,
  };
}

serve(async (req) => {
  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  try {
    const supabaseUrl = Deno.env.get("SUPABASE_URL")!;
    const supabaseServiceKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!;
    const maishapayPublicKey = Deno.env.get("MAISHAPAY_PUBLIC_KEY") || "";
    const maishapaySecretKey = Deno.env.get("MAISHAPAY_SECRET_KEY") || "";
    const maishapayRestUrl =
      Deno.env.get("MAISHAPAY_REST_URL") ||
      "https://marchand.maishapay.online/api/payment/rest/vers1.0/merchant";
    const maishapayCheckoutUrl =
      Deno.env.get("MAISHAPAY_CHECKOUT_URL") ||
      "https://marchand.maishapay.online/payment/vers1.0/merchant/checkout";

    const supabaseClient = createClient(supabaseUrl, supabaseServiceKey);

    // Authentification optionnelle pour lier le don au profil si connecté
    let donorId: string | null = null;
    const authHeader = req.headers.get("Authorization");
    if (authHeader?.startsWith("Bearer ")) {
      const token = authHeader.replace("Bearer ", "").trim();
      if (token && !token.startsWith("sb_publishable_")) {
        const { data: { user } } = await supabaseClient.auth.getUser(token);
        if (user) donorId = user.id;
      }
    }

    const {
      amount,
      currency,
      donor_name,
      donor_email,
      donor_phone,
      method,
      payment_channel,
    } = await req.json();
    // L'adresse de notification n'est jamais fournie par le client : un tiers pourrait
    // recevoir la notification signée de Maishapay, puis fabriquer de fausses confirmations.

    if (!Number.isFinite(Number(amount)) || Number(amount) <= 0) {
      return new Response(JSON.stringify({ error: "Montant invalide" }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const normalized = normalizeCurrency(currency);
    if (!normalized) {
      return new Response(
        JSON.stringify({ error: "Devise non prise en charge (USD, GBP, FCFA, FC)." }),
        { status: 400, headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }
    const { dbCurrency, apiCurrency } = normalized;
    const { dbMethod, channelLabel, maishapayProvider } = normalizeMethodAndProvider(
      method,
      payment_channel
    );

    if (dbMethod === "mobile_money" && (!donor_phone || String(donor_phone).trim().length < 6)) {
      return new Response(
        JSON.stringify({ error: "Le numéro de téléphone Mobile Money est requis pour le Push USSD." }),
        { status: 400, headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    const reference = `DON-${Date.now().toString(36).toUpperCase()}-${Math.random().toString(36).slice(2, 7).toUpperCase()}`;

    const { data: donation, error: dError } = await supabaseClient
      .from("donations")
      .insert({
        reference,
        donor_id: donorId,
        donor_name: donor_name || null,
        donor_email: donor_email || null,
        donor_phone: donor_phone || null,
        amount: Number(amount),
        currency: dbCurrency,
        method: dbMethod,
        provider: "maishapay",
        payment_channel: channelLabel,
        status: "pending",
      })
      .select()
      .single();

    if (dError) throw dError;

    let checkoutUrl: string | null = null;
    let ussdPushSent = false;
    let ussdStatus = dbMethod === "mobile_money" ? "pending_ussd" : "checkout_ready";
    let providerTxId: string | null = null;

    if (maishapayPublicKey && maishapaySecretKey) {
      if (dbMethod === "mobile_money") {
        // Déclenchement du Push USSD Maishapay côté serveur (clés secrètes jamais exposées au client)
        try {
          const restRes = await fetch(maishapayRestUrl, {
            method: "POST",
            headers: { "Content-Type": "application/json" },
            body: JSON.stringify({
              gatewayMode: 1,
              publicApiKey: maishapayPublicKey,
              secretApiKey: maishapaySecretKey,
              transactionReference: reference,
              amount: Number(amount),
              currency: apiCurrency,
              customerFullName: donor_name || "Fidèle EECC",
              customerPhoneNumber: donor_phone,
              customerEmailAddress: donor_email || "don@eecc-eglise.org",
              chanel: "MOBILEMONEY",
              provider: maishapayProvider,
              walletID: donor_phone,
              callbackUrl: `${supabaseUrl}/functions/v1/maishapay-webhook`,
            }),
          });

          const restText = await restRes.text();
          let restJson: Record<string, unknown> = {};
          try {
            restJson = JSON.parse(restText);
          } catch {
            // Réponse non JSON
          }

          if (restRes.ok) {
            ussdPushSent = true;
            ussdStatus = "ussd_sent";
            providerTxId =
              (restJson.transactionId as string) ||
              (restJson.transaction_id as string) ||
              null;
            checkoutUrl =
              (restJson.paymentUrl as string) ||
              (restJson.checkoutUrl as string) ||
              null;
          } else {
            ussdStatus = "ussd_fallback_checkout";
          }
        } catch (err) {
          console.error("Erreur appel REST Maishapay USSD:", err);
          ussdStatus = "ussd_fallback_checkout";
        }
      }

      // Pour Carte Bancaire (ou fallback checkout si besoin) :
      // Génération de session Checkout Maishapay côté serveur sans divulguer secretApiKey
      if (dbMethod === "card" || (!ussdPushSent && !checkoutUrl)) {
        try {
          const formBody = new URLSearchParams({
            gatewayMode: "1",
            publicApiKey: maishapayPublicKey,
            secretApiKey: maishapaySecretKey,
            transactionReference: reference,
            amount: String(Number(amount)),
            currency: apiCurrency,
            customerFullName: donor_name || "Fidèle EECC",
            customerPhoneNumber: donor_phone || "+243000000000",
            customerEmailAddress: donor_email || "don@eecc-eglise.org",
          });

          const checkoutRes = await fetch(maishapayCheckoutUrl, {
            method: "POST",
            headers: { "Content-Type": "application/x-www-form-urlencoded" },
            body: formBody.toString(),
            redirect: "manual",
          });

          const redirectLocation = checkoutRes.headers.get("location");
          if (redirectLocation) {
            checkoutUrl = redirectLocation;
          } else if (checkoutRes.url && checkoutRes.url !== maishapayCheckoutUrl) {
            checkoutUrl = checkoutRes.url;
          } else {
            const ct = checkoutRes.headers.get("content-type") || "";
            if (ct.includes("application/json")) {
              const jsonBody = await checkoutRes.json();
              checkoutUrl = jsonBody.paymentUrl || jsonBody.checkoutUrl || jsonBody.url || null;
            }
          }
        } catch (err) {
          console.error("Erreur session Checkout Maishapay:", err);
        }

        if (!checkoutUrl) {
          checkoutUrl = `${maishapayCheckoutUrl}?transactionReference=${encodeURIComponent(reference)}&amount=${encodeURIComponent(String(amount))}&currency=${encodeURIComponent(apiCurrency)}`;
        }
      }
    } else {
      ussdStatus = "secrets_not_configured";
    }

    await supabaseClient
      .from("donations")
      .update({
        checkout_url: checkoutUrl,
        ussd_status: ussdStatus,
        provider_transaction_id: providerTxId,
      })
      .eq("id", donation.id);

    await supabaseClient.rpc("log_audit_event", {
      p_actor_id: donorId,
      p_action: "DONATION_INTENT_CREATED",
      p_entity_type: "donations",
      p_entity_id: donation.id,
      p_metadata: {
        reference: donation.reference,
        amount: donation.amount,
        currency: donation.currency,
        method: dbMethod,
        payment_channel: channelLabel,
        ussd_push_sent: ussdPushSent,
        status: donation.status,
      },
    });

    return new Response(
      JSON.stringify({
        success: true,
        ussd_push_sent: ussdPushSent,
        ussd_status: ussdStatus,
        checkout_url: checkoutUrl,
        donation: {
          id: donation.id,
          reference: donation.reference,
          amount: donation.amount,
          currency: donation.currency,
          method: dbMethod,
          payment_channel: channelLabel,
          status: donation.status,
        },
      }),
      { headers: { ...corsHeaders, "Content-Type": "application/json" } }
    );
  } catch (error) {
    return new Response(JSON.stringify({ error: (error as Error).message }), {
      status: 500,
      headers: { ...corsHeaders, "Content-Type": "application/json" },
    });
  }
});
