// ==============================================================================
// EECC Ecosystem - Edge Function : brevo-send-otp
// Génération et envoi sécurisé d'OTP à 5 caractères via Brevo
// Supporte :
//   - purpose = 'withdrawal' (défaut, retrait de trésorerie)
//   - purpose = 'registration' (validation OTP à la création de compte EECC TV)
//   - purpose = 'admin_login' (validation OTP lors de la connexion Trésorerie Studio)
// ==============================================================================

import { serve } from "https://deno.land/std@0.177.0/http/server.ts";
import { createClient } from "https://esm.sh/@supabase/supabase-js@2.39.0";

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, x-client-info, apikey, content-type",
};

function generateSecure5CharOtp(): string {
  const charset = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
  const randomBytes = new Uint8Array(5);
  crypto.getRandomValues(randomBytes);
  let result = "";
  for (let i = 0; i < 5; i++) {
    result += charset[randomBytes[i] % charset.length];
  }
  return result;
}

async function hashOtpWithSalt(otp: string, salt: string): Promise<string> {
  const encoder = new TextEncoder();
  const data = encoder.encode(otp.toUpperCase().trim() + salt);
  const hashBuffer = await crypto.subtle.digest("SHA-256", data);
  const hashArray = Array.from(new Uint8Array(hashBuffer));
  return hashArray.map((b) => b.toString(16).padStart(2, "0")).join("");
}

function maskEmail(email: string): string {
  const [user, domain] = email.split("@");
  if (!user || !domain) return "***@***";
  return `${user.slice(0, 2)}***@${domain}`;
}

async function sendBrevoEmail(
  brevoApiKey: string,
  senderEmail: string,
  senderName: string,
  targetEmail: string,
  subject: string,
  htmlContent: string
): Promise<{ ok: boolean; errorText?: string }> {
  const brevoRes = await fetch("https://api.brevo.com/v3/smtp/email", {
    method: "POST",
    headers: {
      "api-key": brevoApiKey,
      "Content-Type": "application/json",
    },
    body: JSON.stringify({
      sender: { name: senderName, email: senderEmail },
      to: [{ email: targetEmail }],
      subject,
      htmlContent,
    }),
  });

  if (!brevoRes.ok) {
    return { ok: false, errorText: await brevoRes.text() };
  }
  return { ok: true };
}

serve(async (req) => {
  if (req.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  try {
    const supabaseUrl = Deno.env.get("SUPABASE_URL")!;
    const supabaseServiceKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY")!;
    const brevoApiKey = Deno.env.get("BREVO_API_KEY");
    const envSenderEmail = Deno.env.get("BREVO_SENDER_EMAIL");
    const senderName = Deno.env.get("BREVO_SENDER_NAME") || "Sécurité EECC";
    if (!brevoApiKey) {
      throw new Error("BREVO_API_KEY non configurée sur le serveur Supabase.");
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

    const body = await req.json();
    const purpose = (body?.purpose as string) || (body?.withdrawal_id ? "withdrawal" : "registration");

    const { data: settings } = await supabaseClient
      .from("treasury_settings")
      .select("verified_security_email, sender_email, otp_validity_minutes")
      .eq("id", 1)
      .maybeSingle();

    // L'adresse d'expéditeur reste dans Supabase (secret BREVO_SENDER_EMAIL ou
    // treasury_settings.sender_email), jamais dans le code des applications.
    // Elle doit être un expéditeur validé dans le compte Brevo, sinon Brevo refuse l'envoi.
    const senderEmail = (envSenderEmail || settings?.sender_email || "").trim();
    if (!senderEmail) {
      return new Response(
        JSON.stringify({
          error: "Expéditeur Brevo non configuré : renseignez le secret BREVO_SENDER_EMAIL " +
            "ou treasury_settings.sender_email dans Supabase (adresse validée dans Brevo).",
        }),
        { status: 500, headers: { ...corsHeaders, "Content-Type": "application/json" } },
      );
    }

    // Message d'erreur Brevo lisible (ne contient aucun secret) pour savoir quoi corriger.
    const brevoFailure = (label: string, errorText?: string) => {
      let detail = "";
      try {
        const parsed = JSON.parse(errorText || "{}");
        detail = parsed.message || parsed.code || "";
      } catch {
        detail = (errorText || "").slice(0, 200);
      }
      return new Response(
        JSON.stringify({
          error: `${label}${detail ? ` (Brevo : ${detail})` : ""}. Vérifiez la clé BREVO_API_KEY ` +
            `et que l'expéditeur ${maskEmail(senderEmail)} est validé dans Brevo.`,
        }),
        { status: 502, headers: { ...corsHeaders, "Content-Type": "application/json" } },
      );
    };

    const validityMinutes = settings?.otp_validity_minutes || 10;
    const otp = generateSecure5CharOtp();
    const salt = crypto.randomUUID();
    const otpHash = await hashOtpWithSalt(otp, salt);
    const expiresAt = new Date(Date.now() + validityMinutes * 60 * 1000).toISOString();

    if (purpose === "registration") {
      const targetEmail = (body?.email || user.email || "").trim();
      if (!targetEmail) {
        return new Response(JSON.stringify({ error: "Adresse e-mail utilisateur introuvable" }), {
          status: 400,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      }

      await supabaseClient
        .from("profiles")
        .update({
          registration_otp_hash: otpHash,
          registration_otp_salt: salt,
          registration_otp_expires_at: expiresAt,
          registration_otp_attempts: 0,
        })
        .eq("id", user.id);

      const emailResult = await sendBrevoEmail(
        brevoApiKey,
        senderEmail,
        "EECC TV — Compte Fidèle",
        targetEmail,
        `[EECC TV] Votre code de validation : ${otp}`,
        `
          <div style="font-family: sans-serif; max-width: 560px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 12px;">
            <h2 style="color: #0284c7; margin-top: 0;">Bienvenue sur EECC TV</h2>
            <p>Voici votre code de confirmation à 5 caractères pour finaliser votre inscription :</p>
            <div style="text-align: center; margin: 28px 0;">
              <div style="font-size: 32px; font-weight: bold; letter-spacing: 8px; color: #0f172a; background: #e0f2fe; padding: 14px 24px; border-radius: 10px; display: inline-block;">
                ${otp}
              </div>
              <p style="font-size: 13px; color: #64748b; margin-top: 10px;">Valable pendant ${validityMinutes} minutes. Ce code ne vous sera plus demandé lors de vos prochaines connexions.</p>
            </div>
          </div>
        `
      );

      if (!emailResult.ok) {
        console.error("Erreur API Brevo (registration):", emailResult.errorText);
        return brevoFailure("Échec d'envoi de l'e-mail de confirmation", emailResult.errorText);
      }

      return new Response(
        JSON.stringify({
          success: true,
          purpose: "registration",
          masked_email: maskEmail(targetEmail),
          expires_in_minutes: validityMinutes,
        }),
        { headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    // Pour withdrawal et admin_login : rôle trésorier ou admin obligatoire
    // .limit(1) et non .maybeSingle() : un compte peut avoir les deux rôles
    // (admin ET trésorier), ce qui faisait échouer maybeSingle() et refuser l'accès.
    const { data: userRoles } = await supabaseClient
      .from("user_roles")
      .select("role")
      .eq("user_id", user.id)
      .in("role", ["treasurer", "admin"])
      .limit(1);

    if (!userRoles || userRoles.length === 0) {
      return new Response(JSON.stringify({ error: "Permissions insuffisantes (Rôle Admin ou Trésorier requis)" }), {
        status: 403,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const targetEmail = (settings?.verified_security_email || "").trim();
    if (!targetEmail) {
      return new Response(
        JSON.stringify({ error: "Aucune adresse e-mail de sécurité configurée dans Supabase" }),
        { status: 400, headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    if (purpose === "admin_login") {
      const adminValidity = settings?.otp_validity_minutes || 5;
      const adminExpires = new Date(Date.now() + adminValidity * 60 * 1000).toISOString();

      await supabaseClient
        .from("treasury_settings")
        .update({
          admin_otp_hash: otpHash,
          admin_otp_salt: salt,
          admin_otp_expires_at: adminExpires,
          admin_otp_attempts: 0,
        })
        .eq("id", 1);

      const emailResult = await sendBrevoEmail(
        brevoApiKey,
        senderEmail,
        senderName,
        targetEmail,
        `[EECC Studio] Code de connexion Trésorerie : ${otp}`,
        `
          <div style="font-family: sans-serif; max-width: 560px; margin: 0 auto; padding: 24px; border: 1px solid #e2e8f0; border-radius: 12px;">
            <h2 style="color: #0284c7; margin-top: 0;">Connexion à l'espace Trésorerie EECC Studio</h2>
            <p>Un accès administrateur a été demandé pour le module Trésorerie et Statistiques.</p>
            <div style="text-align: center; margin: 28px 0;">
              <div style="font-size: 32px; font-weight: bold; letter-spacing: 8px; color: #0f172a; background: #e0f2fe; padding: 14px 24px; border-radius: 10px; display: inline-block;">
                ${otp}
              </div>
              <p style="font-size: 13px; color: #e11d48; margin-top: 10px;">Expire dans ${adminValidity} minutes.</p>
            </div>
          </div>
        `
      );

      if (!emailResult.ok) {
        console.error("Erreur API Brevo (admin_login):", emailResult.errorText);
        return brevoFailure("Échec d'envoi du code OTP administrateur", emailResult.errorText);
      }

      await supabaseClient.rpc("log_audit_event", {
        p_actor_id: user.id,
        p_action: "ADMIN_LOGIN_OTP_SENT",
        p_entity_type: "treasury_settings",
        p_entity_id: "1",
        p_metadata: { masked_email: maskEmail(targetEmail), expires_at: adminExpires },
      });

      return new Response(
        JSON.stringify({
          success: true,
          purpose: "admin_login",
          masked_email: maskEmail(targetEmail),
          expires_in_minutes: adminValidity,
        }),
        { headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    // Cas standard : retrait (withdrawal)
    const withdrawal_id = body?.withdrawal_id;
    if (!withdrawal_id) {
      return new Response(JSON.stringify({ error: "withdrawal_id requis" }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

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

    const withdrawValidity = settings?.otp_validity_minutes || 5;
    const withdrawExpires = new Date(Date.now() + withdrawValidity * 60 * 1000).toISOString();

    // Un nouveau code n'est possible que pour une demande pas encore validée. Sans ce
    // filtre, un retrait déjà payé pouvait repasser « en attente de code » et être payé deux fois.
    const { data: armed, error: armError } = await supabaseClient
      .from("withdrawal_requests")
      .update({
        status: "pending_otp",
        otp_hash: otpHash,
        otp_salt: salt,
        otp_attempts: 0,
        otp_expires_at: withdrawExpires,
      })
      .eq("id", withdrawal_id)
      .in("status", ["draft", "pending_otp", "otp_expired"])
      .select("id");
    if (armError) throw armError;

    if (!armed || armed.length === 0) {
      return new Response(
        JSON.stringify({ error: `Impossible d'envoyer un code : cette demande est au statut « ${withdrawal.status} ».` }),
        { status: 409, headers: { ...corsHeaders, "Content-Type": "application/json" } },
      );
    }

    const emailResult = await sendBrevoEmail(
      brevoApiKey,
      senderEmail,
      senderName,
      targetEmail,
      `[EECC Trésorerie] Code de confirmation de retrait : ${otp}`,
      `
        <div style="font-family: sans-serif; max-width: 600px; margin: 0 auto; padding: 20px; border: 1px solid #e0e0e0; border-radius: 8px;">
          <h2 style="color: #1a365d;">Confirmation de retrait de trésorerie</h2>
          <p>Une demande de retrait de fonds a été initiée depuis EECC Studio.</p>
          <div style="background-color: #f7fafc; padding: 15px; border-radius: 6px; margin: 15px 0;">
            <p><strong>Référence :</strong> ${withdrawal.reference}</p>
            <p><strong>Montant brut :</strong> ${withdrawal.amount_gross} ${withdrawal.currency}</p>
            <p><strong>Montant net estimé :</strong> ${withdrawal.amount_net} ${withdrawal.currency}</p>
            <p><strong>Bénéficiaire :</strong> ${withdrawal.destination_provider} (${withdrawal.destination_account})</p>
          </div>
          <div style="text-align: center; margin: 30px 0;">
            <p style="font-size: 14px; color: #718096; margin-bottom: 5px;">Votre code de vérification (5 caractères) :</p>
            <div style="font-size: 32px; font-weight: bold; letter-spacing: 8px; color: #2b6cb0; background: #edf2f7; padding: 12px; border-radius: 6px; display: inline-block;">
              ${otp}
            </div>
            <p style="font-size: 13px; color: #e53e3e; margin-top: 8px;">Ce code expire dans ${withdrawValidity} minutes.</p>
          </div>
          <p style="font-size: 12px; color: #a0aec0; border-top: 1px solid #e2e8f0; padding-top: 10px;">
            Si vous n’êtes pas à l’origine de cette demande, contactez immédiatement l’administrateur de l’église.
          </p>
        </div>
      `
    );

    if (!emailResult.ok) {
      console.error("Erreur API Brevo:", emailResult.errorText);
      return brevoFailure("Échec d'envoi de l'e-mail de confirmation", emailResult.errorText);
    }

    await supabaseClient.rpc("log_audit_event", {
      p_actor_id: user.id,
      p_action: "OTP_SENT",
      p_entity_type: "withdrawal_requests",
      p_entity_id: withdrawal_id,
      p_metadata: {
        reference: withdrawal.reference,
        masked_email: maskEmail(targetEmail),
        expires_at: withdrawExpires,
      },
    });

    return new Response(
      JSON.stringify({
        success: true,
        purpose: "withdrawal",
        masked_email: maskEmail(targetEmail),
        expires_in_minutes: withdrawValidity,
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
