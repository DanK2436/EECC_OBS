// ==============================================================================
// EECC Ecosystem - Edge Function : verify-account-otp
// Validation de l'OTP à 5 caractères pour :
//   - purpose = 'registration' (validation compte fidèle EECC TV)
//   - purpose = 'admin_login' (validation connexion Trésorerie EECC Studio)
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

    const { purpose, otp_code } = await req.json();
    if (!otp_code || typeof otp_code !== "string" || otp_code.trim().length !== 5) {
      return new Response(
        JSON.stringify({ error: "Le code OTP doit contenir exactement 5 caractères." }),
        { status: 400, headers: { ...corsHeaders, "Content-Type": "application/json" } }
      );
    }

    if (purpose === "admin_login") {
      // .limit(1) : un compte peut être admin ET trésorier (deux lignes).
      const { data: userRoles } = await supabaseClient
        .from("user_roles")
        .select("role")
        .eq("user_id", user.id)
        .in("role", ["treasurer", "admin"])
        .limit(1);

      if (!userRoles || userRoles.length === 0) {
        return new Response(JSON.stringify({ error: "Accès admin requis" }), {
          status: 403,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      }

      const { data: settings } = await supabaseClient
        .from("treasury_settings")
        .select("admin_otp_hash, admin_otp_salt, admin_otp_expires_at, admin_otp_attempts")
        .eq("id", 1)
        .single();

      if (!settings?.admin_otp_hash || !settings?.admin_otp_salt) {
        return new Response(JSON.stringify({ error: "Aucun OTP administrateur actif." }), {
          status: 400,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      }

      if (settings.admin_otp_expires_at && new Date(settings.admin_otp_expires_at) < new Date()) {
        return new Response(JSON.stringify({ error: "Code OTP expiré." }), {
          status: 400,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      }

      if ((settings.admin_otp_attempts || 0) >= 5) {
        return new Response(JSON.stringify({ error: "Trop de tentatives. Demandez un nouveau code." }), {
          status: 403,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      }

      const computed = await hashOtpWithSalt(otp_code, settings.admin_otp_salt);
      if (computed !== settings.admin_otp_hash) {
        await supabaseClient
          .from("treasury_settings")
          .update({ admin_otp_attempts: (settings.admin_otp_attempts || 0) + 1 })
          .eq("id", 1);

        return new Response(JSON.stringify({ error: "Code OTP administrateur incorrect." }), {
          status: 400,
          headers: { ...corsHeaders, "Content-Type": "application/json" },
        });
      }

      await supabaseClient
        .from("treasury_settings")
        .update({
          admin_otp_hash: null,
          admin_otp_salt: null,
          admin_otp_attempts: 0,
        })
        .eq("id", 1);

      await supabaseClient.rpc("log_audit_event", {
        p_actor_id: user.id,
        p_action: "ADMIN_LOGIN_OTP_VERIFIED",
        p_entity_type: "treasury_settings",
        p_entity_id: "1",
        p_metadata: { role: userRoles[0].role },
      });

      return new Response(JSON.stringify({ success: true, verified: true, purpose: "admin_login" }), {
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    // Par défaut : validation d'inscription utilisateur (registration)
    const { data: profile } = await supabaseClient
      .from("profiles")
      .select("registration_otp_hash, registration_otp_salt, registration_otp_expires_at, registration_otp_attempts")
      .eq("id", user.id)
      .single();

    if (!profile?.registration_otp_hash || !profile?.registration_otp_salt) {
      return new Response(JSON.stringify({ error: "Aucun code OTP actif pour ce compte." }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    if (profile.registration_otp_expires_at && new Date(profile.registration_otp_expires_at) < new Date()) {
      return new Response(JSON.stringify({ error: "Ce code a expiré. Demandez un renvoi." }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    if ((profile.registration_otp_attempts || 0) >= 5) {
      return new Response(JSON.stringify({ error: "Nombre maximal d'essais atteint. Renvoyez un nouveau code." }), {
        status: 403,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    const computed = await hashOtpWithSalt(otp_code, profile.registration_otp_salt);
    if (computed !== profile.registration_otp_hash) {
      await supabaseClient
        .from("profiles")
        .update({ registration_otp_attempts: (profile.registration_otp_attempts || 0) + 1 })
        .eq("id", user.id);

      return new Response(JSON.stringify({ error: "Code de validation incorrect." }), {
        status: 400,
        headers: { ...corsHeaders, "Content-Type": "application/json" },
      });
    }

    await supabaseClient
      .from("profiles")
      .update({
        otp_verified: true,
        otp_verified_at: new Date().toISOString(),
        registration_otp_hash: null,
        registration_otp_salt: null,
        registration_otp_attempts: 0,
      })
      .eq("id", user.id);

    return new Response(
      JSON.stringify({ success: true, verified: true, purpose: "registration" }),
      { headers: { ...corsHeaders, "Content-Type": "application/json" } }
    );
  } catch (error) {
    return new Response(JSON.stringify({ error: (error as Error).message }), {
      status: 500,
      headers: { ...corsHeaders, "Content-Type": "application/json" },
    });
  }
});
