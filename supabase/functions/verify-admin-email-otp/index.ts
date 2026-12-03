import { createClient } from "https://esm.sh/@supabase/supabase-js@2";

type JwtClaims = {
  sub?: string;
  session_id?: string;
  exp?: number;
  amr?: Array<{ method?: string }>;
};

const corsHeaders = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Headers": "authorization, apikey, content-type",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
  "Cache-Control": "no-store",
};

const uuidPattern = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

Deno.serve(async (request) => {
  if (request.method === "OPTIONS") {
    return new Response("ok", { headers: corsHeaders });
  }

  if (request.method !== "POST") {
    return jsonResponse({ error: "Method not allowed." }, 405);
  }

  const projectUrl = Deno.env.get("SUPABASE_URL");
  const anonKey = Deno.env.get("SUPABASE_ANON_KEY");
  const serviceRoleKey = Deno.env.get("SUPABASE_SERVICE_ROLE_KEY");
  if (!projectUrl || !anonKey || !serviceRoleKey) {
    return jsonResponse({ error: "Server authentication is not configured." }, 500);
  }

  const otpToken = readBearerToken(request.headers.get("authorization"));
  if (!otpToken) {
    return jsonResponse({ error: "A verified email session is required." }, 401);
  }

  let passwordAccessToken: unknown;
  try {
    const body = await request.json();
    passwordAccessToken = body?.password_access_token;
  } catch {
    return jsonResponse({ error: "Invalid request body." }, 400);
  }

  if (typeof passwordAccessToken !== "string" || passwordAccessToken.length > 8192) {
    return jsonResponse({ error: "A valid password session is required." }, 400);
  }

  const authClient = createClient(projectUrl, anonKey, {
    auth: { autoRefreshToken: false, persistSession: false },
  });
  const admin = createClient(projectUrl, serviceRoleKey, {
    auth: { autoRefreshToken: false, persistSession: false },
  });

  const [otpClaims, passwordClaims] = [
    decodeClaims(otpToken),
    decodeClaims(passwordAccessToken),
  ];
  if (
    !otpClaims ||
    !passwordClaims ||
    !hasAuthMethod(otpClaims, "otp") ||
    !hasAuthMethod(passwordClaims, "password") ||
    !otpClaims.sub ||
    otpClaims.sub !== passwordClaims.sub ||
    !otpClaims.session_id ||
    !uuidPattern.test(otpClaims.session_id) ||
    typeof otpClaims.exp !== "number" ||
    otpClaims.exp <= Math.floor(Date.now() / 1000)
  ) {
    return jsonResponse({ error: "The password and email sessions do not match." }, 401);
  }

  const [otpUserResult, passwordUserResult] = await Promise.all([
    authClient.auth.getUser(otpToken),
    authClient.auth.getUser(passwordAccessToken),
  ]);
  const otpUser = otpUserResult.data.user;
  const passwordUser = passwordUserResult.data.user;
  if (
    otpUserResult.error ||
    passwordUserResult.error ||
    !otpUser ||
    !passwordUser ||
    otpUser.id !== passwordUser.id ||
    otpUser.id !== otpClaims.sub
  ) {
    console.error("Admin email-link user verification failed.", {
      emailTokenError: otpUserResult.error?.message ?? null,
      passwordTokenError: passwordUserResult.error?.message ?? null,
      emailUserFound: Boolean(otpUser),
      passwordUserFound: Boolean(passwordUser),
      usersMatch: Boolean(otpUser && passwordUser && otpUser.id === passwordUser.id),
    });
    return jsonResponse({ error: "The password and email sessions could not be verified." }, 401);
  }

  const userId = otpUser.id;
  const [profileResult, ownerResult] = await Promise.all([
    admin.from("profiles").select("role_tag").eq("id", userId).maybeSingle(),
    admin.from("app_owners").select("user_id").eq("user_id", userId).maybeSingle(),
  ]);
  if (profileResult.error || ownerResult.error) {
    return jsonResponse({ error: "Administrator status could not be verified." }, 500);
  }
  if (profileResult.data?.role_tag !== "Admin" && !ownerResult.data) {
    return jsonResponse({ error: "This account does not have administrator access." }, 403);
  }

  const expiresAt = new Date(otpClaims.exp * 1000).toISOString();
  const { error: cleanupError } = await admin
    .from("admin_verified_sessions")
    .delete()
    .lt("expires_at", new Date().toISOString());
  if (cleanupError) {
    return jsonResponse({ error: "Could not clear expired verification sessions." }, 500);
  }

  const { error: insertError } = await admin.from("admin_verified_sessions").upsert({
    session_id: otpClaims.session_id,
    user_id: userId,
    expires_at: expiresAt,
  });
  if (insertError) {
    return jsonResponse({ error: "Could not register the verified administrator session." }, 500);
  }

  return jsonResponse({ verified: true }, 200);
});

function readBearerToken(header: string | null): string | null {
  if (!header?.startsWith("Bearer ")) {
    return null;
  }
  return header.slice("Bearer ".length);
}

function decodeClaims(token: string): JwtClaims | null {
  const payload = token.split(".")[1];
  if (!payload) {
    return null;
  }

  try {
    const base64 = payload.replace(/-/g, "+").replace(/_/g, "/");
    const padded = base64.padEnd(Math.ceil(base64.length / 4) * 4, "=");
    const bytes = Uint8Array.from(atob(padded), (character) => character.charCodeAt(0));
    return JSON.parse(new TextDecoder().decode(bytes)) as JwtClaims;
  } catch {
    return null;
  }
}

function hasAuthMethod(claims: JwtClaims, method: string): boolean {
  return Array.isArray(claims.amr) && claims.amr.some((entry) => entry?.method === method);
}

function jsonResponse(body: Record<string, unknown>, status: number): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { ...corsHeaders, "Content-Type": "application/json" },
  });
}
