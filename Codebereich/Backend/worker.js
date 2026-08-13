// GustavosClothes License API — Cloudflare Worker
// Deploy at: Cloudflare Dashboard → Workers → your worker → Edit Code → paste this
//
// REQUIRED secrets (Workers → Settings → Variables and Secrets → add as "Secret"):
//   SUPABASE_KEY   → your Supabase service_role key
//   ADMIN_SECRET   → a long random string you keep private (used to create licenses)

const SUPABASE_URL = "https://xnxlqmntnfnwhiypempa.supabase.co"; // project URL (not secret)

const CORS = {
  "Access-Control-Allow-Origin": "*",
  "Access-Control-Allow-Methods": "POST, OPTIONS",
  "Access-Control-Allow-Headers": "Content-Type, X-Admin-Secret",
};

export default {
  async fetch(request, env) {
    if (request.method === "OPTIONS") {
      return new Response(null, { headers: CORS });
    }

    const url = new URL(request.url);

    if (request.method === "POST" && url.pathname === "/api/license/validate") {
      return handleValidate(request, env);
    }

    if (request.method === "POST" && url.pathname === "/api/license/deactivate") {
      return handleDeactivate(request, env);
    }

    if (request.method === "POST" && url.pathname === "/api/license/create") {
      return handleCreate(request, env);
    }

    if (request.method === "POST" && url.pathname === "/api/license/revoke") {
      return handleRevoke(request, env);
    }

    if (request.method === "POST" && url.pathname === "/api/license/list") {
      return handleList(request, env);
    }

    if (request.method === "POST" && url.pathname === "/api/admin/verify") {
      return handleVerify(request, env);
    }

    return json({ error: "Not found" }, 404);
  },
};

// ── Validate ───────────────────────────────────────────────────────────────────

async function handleValidate(request, env) {
  let body;
  try {
    body = await request.json();
  } catch {
    return json({ error: "Invalid JSON" }, 400);
  }

  const { key, hwid, product } = body;
  if (!key || !hwid) return json({ error: "Missing key or hwid" }, 400);

  const ip = request.headers.get("CF-Connecting-IP") ?? "unknown";

  const license = await supabaseFetch(
    env,
    `rest/v1/licenses?key=eq.${encodeURIComponent(key)}&select=*`,
    "GET"
  );

  if (!license || license.length === 0) {
    await log(env, key, hwid, ip, false, "License not found");
    return json({ error: "Invalid license key." }, 403);
  }

  const lic = license[0];

  if (!lic.is_active) {
    await log(env, key, hwid, ip, false, "License deactivated");
    return json({ error: "This license has been deactivated." }, 403);
  }

  if (lic.expires_at && new Date(lic.expires_at) < new Date()) {
    await log(env, key, hwid, ip, false, "License expired");
    return json({ error: "Your license has expired." }, 403);
  }

  // Product separation: a license tagged for product X is only valid in product X.
  // Legacy licenses (product is null) remain valid everywhere (backward compatible).
  if (lic.product && product && lic.product !== product) {
    await log(env, key, hwid, ip, false, `Wrong product (${product} vs ${lic.product})`);
    return json({ error: "This license is not valid for this program." }, 403);
  }

  // HWID check: bind on first use, reject if mismatch
  if (!lic.hwid) {
    await supabaseFetch(env, `rest/v1/licenses?key=eq.${encodeURIComponent(key)}`, "PATCH", {
      hwid,
      last_seen_at: new Date().toISOString(),
    });
  } else if (lic.hwid !== hwid) {
    await log(env, key, hwid, ip, false, "HWID mismatch");
    return json({ error: "License is bound to a different device. Contact support to reset." }, 403);
  } else {
    await supabaseFetch(env, `rest/v1/licenses?key=eq.${encodeURIComponent(key)}`, "PATCH", {
      last_seen_at: new Date().toISOString(),
    });
  }

  await log(env, key, hwid, ip, true, "OK");

  // Signed verdict token. REQUIRED: the native client (gc_auth.dll) verifies this ECDSA-P256
  // signature against its embedded public key and refuses any response without a valid one — so
  // SIGNING_KEY MUST be configured, otherwise every client validation fails. (The 7-day window is
  // also what would back any future offline-grace mode; today the client is online-only.)
  const now = new Date();
  const offlineUntil = new Date(now.getTime() + 7 * 24 * 60 * 60 * 1000); // 7-day grace
  const token = await signLicenseToken(env, {
    key,
    hwid,
    tier: lic.tier,
    username: lic.username,
    expiresAt: lic.expires_at,
    product: lic.product ?? null,
    issuedAt: now.toISOString(),
    offlineUntil: offlineUntil.toISOString(),
    // Build-unlock secret, carried INSIDE the signed token so it can't be forged. The native core
    // releases it only after verifying the signature; the client then uses it to decrypt the build
    // seal (functional anti-crack gate — see gc_auth.cpp gc_unlock + GustavosClothes.Builder/BuildSeal).
    // 64-hex (32 bytes). If UNLOCK_KEY isn't configured the gate is simply inert (build not sealed).
    unlock: env.UNLOCK_KEY ?? null,
  });

  return json({
    tier: lic.tier,
    username: lic.username,
    expiresAt: lic.expires_at,
    product: lic.product ?? null,
    token, // null if SIGNING_KEY not configured — WARNING: the native client then rejects ALL logins
  });
}

// ── Deactivate ─────────────────────────────────────────────────────────────────

async function handleDeactivate(request, env) {
  let body;
  try {
    body = await request.json();
  } catch {
    return json({ error: "Invalid JSON" }, 400);
  }

  const { key, hwid } = body;
  if (!key || !hwid) return json({ error: "Missing fields" }, 400);

  const license = await supabaseFetch(
    env,
    `rest/v1/licenses?key=eq.${encodeURIComponent(key)}&select=hwid`,
    "GET"
  );

  if (!license || license.length === 0 || license[0].hwid !== hwid) {
    return json({ error: "Not authorized." }, 403);
  }

  await supabaseFetch(env, `rest/v1/licenses?key=eq.${encodeURIComponent(key)}`, "PATCH", {
    hwid: null,
  });

  return json({ success: true });
}

// ── Create (admin only) ──────────────────────────────────────────────────────────
// Generates one or more license keys. Protected by the X-Admin-Secret header.
//
// Request body (all optional except tier):
//   { "tier": "pro", "username": "Customer", "expiresAt": "2027-06-06" | null, "count": 1 }
// Response:
//   { "success": true, "keys": ["GC-XXXX-XXXX-XXXX-XXXX", ...] }

async function handleCreate(request, env) {
  // Auth: constant-time-ish check against the admin secret.
  const provided = request.headers.get("X-Admin-Secret") ?? "";
  if (!env.ADMIN_SECRET || provided !== env.ADMIN_SECRET) {
    return json({ error: "Unauthorized." }, 401);
  }

  let body;
  try {
    body = await request.json();
  } catch {
    return json({ error: "Invalid JSON" }, 400);
  }

  const tier = (body.tier ?? "pro").toLowerCase();
  if (tier !== "basic" && tier !== "pro") {
    return json({ error: "tier must be 'basic' or 'pro'." }, 400);
  }

  const username = body.username ?? null;
  const expiresAt = body.expiresAt ?? null; // null = lifetime
  const product  = body.product ? String(body.product).trim() : null; // which program this key is for
  let count = parseInt(body.count ?? 1, 10);
  if (isNaN(count) || count < 1) count = 1;
  if (count > 100) count = 100; // safety cap per request

  const rows = [];
  for (let i = 0; i < count; i++) {
    const row = {
      key: generateKey(),
      tier,
      username,
      expires_at: expiresAt,
      is_active: true,
      hwid: null,
    };
    if (product) row.product = product;   // requires the 'product' column (see SQL)
    rows.push(row);
  }

  const err = {};
  const inserted = await supabaseFetch(env, "rest/v1/licenses", "POST", rows, err);

  if (!inserted) {
    // Der Endpunkt ist bereits durch X-Admin-Secret geschuetzt, der Text geht also
    // nur an dich. Ohne ihn ist die Fehlersuche Raten.
    return json({
      error: "Failed to create license(s).",
      detail: err.text ?? "kein Fehlertext von Supabase",
      hint: "Haeufigste Ursachen: 'username' ist NOT NULL und fehlte, oder die Spalte "
          + "'product' existiert nicht.",
    }, 500);
  }

  return json({ success: true, keys: rows.map((r) => r.key) });
}

// ── Revoke (admin only) ──────────────────────────────────────────────────────
// Deactivates a license key (is_active = false). Protected by X-Admin-Secret.
//   { "key": "GC-XXXX-XXXX-XXXX-XXXX" }
async function handleRevoke(request, env) {
  const provided = request.headers.get("X-Admin-Secret") ?? "";
  if (!env.ADMIN_SECRET || provided !== env.ADMIN_SECRET) {
    return json({ error: "Unauthorized." }, 401);
  }

  let body;
  try { body = await request.json(); } catch { return json({ error: "Invalid JSON" }, 400); }
  const key = body.key;
  if (!key) return json({ error: "Missing key." }, 400);

  const lic = await supabaseFetch(env, `rest/v1/licenses?key=eq.${encodeURIComponent(key)}&select=key`, "GET");
  if (!lic || lic.length === 0) return json({ error: "License not found." }, 404);

  await supabaseFetch(env, `rest/v1/licenses?key=eq.${encodeURIComponent(key)}`, "PATCH", {
    is_active: false,
    hwid: null,
  });
  return json({ success: true });
}

// ── List (admin only) ────────────────────────────────────────────────────────
// Returns all ACTIVE licenses, optionally filtered to one product. Protected by X-Admin-Secret.
//   { "product": "GustavosClothes" }   // optional; omit for all products
async function handleList(request, env) {
  const provided = request.headers.get("X-Admin-Secret") ?? "";
  if (!env.ADMIN_SECRET || provided !== env.ADMIN_SECRET) {
    return json({ error: "Unauthorized." }, 401);
  }

  let body;
  try { body = await request.json(); } catch { body = {}; }
  const product = body.product ? String(body.product).trim() : null;

  let q = "rest/v1/licenses?is_active=eq.true&select=key,tier,username,hwid,expires_at,product,last_seen_at";
  // Strict separation: only licenses tagged for this exact product.
  // (Legacy untagged keys should be tagged once via SQL — see README.)
  if (product) q += `&product=eq.${encodeURIComponent(product)}`;

  const rows = await supabaseFetch(env, q, "GET");
  return json({ licenses: rows ?? [] });
}

// ── Admin verify (login gate for the License Generator) ──────────────────────
// Returns 200 if the supplied X-Admin-Secret matches, 401 otherwise. No DB access.
async function handleVerify(request, env) {
  const provided = request.headers.get("X-Admin-Secret") ?? "";
  if (!env.ADMIN_SECRET || provided !== env.ADMIN_SECRET) {
    return json({ error: "Unauthorized." }, 401);
  }
  return json({ ok: true });
}

// ── Helpers ──────────────────────────────────────────────────────────────────

// GC-XXXX-XXXX-XXXX-XXXX  — uses an unambiguous alphabet (no 0/O/1/I) and crypto RNG.
function generateKey() {
  const alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  let out = "GC";
  for (let i = 0; i < 16; i++) {
    if (i % 4 === 0) out += "-";
    out += alphabet[bytes[i] % alphabet.length];
  }
  return out;
}

// Sign a payload with the ECDSA P-256 private key (PKCS8, base64) from the SIGNING_KEY secret.
// Token format: base64url(payloadJson) + "." + base64url(rawSignature[r||s]).
async function signLicenseToken(env, payloadObj) {
  if (!env.SIGNING_KEY) return null;
  try {
    const keyData = base64ToBytes(env.SIGNING_KEY);
    const key = await crypto.subtle.importKey(
      "pkcs8",
      keyData,
      { name: "ECDSA", namedCurve: "P-256" },
      false,
      ["sign"]
    );
    const payloadBytes = new TextEncoder().encode(JSON.stringify(payloadObj));
    const sig = await crypto.subtle.sign({ name: "ECDSA", hash: "SHA-256" }, key, payloadBytes);
    return base64url(payloadBytes) + "." + base64url(new Uint8Array(sig));
  } catch {
    return null; // signing failure must not break validation
  }
}

function base64ToBytes(b64) {
  const bin = atob(b64);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return bytes;
}

function base64url(bytes) {
  let bin = "";
  for (let i = 0; i < bytes.length; i++) bin += String.fromCharCode(bytes[i]);
  return btoa(bin).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

// errRef: optionales Objekt. Schlaegt die Anfrage fehl, steht danach der Fehlertext
// von Supabase in errRef.text. Ohne errRef verhaelt sich die Funktion wie bisher.
async function supabaseFetch(env, path, method, body, errRef) {
  const res = await fetch(`${SUPABASE_URL}/${path}`, {
    method,
    headers: {
      apikey: env.SUPABASE_KEY,
      Authorization: `Bearer ${env.SUPABASE_KEY}`,
      "Content-Type": "application/json",
      Prefer: method === "PATCH" ? "return=minimal" : "return=representation",
    },
    body: body ? JSON.stringify(body) : undefined,
  });

  if (method === "PATCH") return null;
  if (!res.ok) {
    // Grund festhalten statt wegwerfen. Vorher gab es hier nur null, und jeder
    // Aufrufer konnte daraus bloss "Failed to ..." machen — ein abgewiesener Insert
    // wegen NOT NULL sah damit genauso aus wie eine fehlende Spalte.
    //
    // Der Text landet in einem Objekt, das der Aufrufer mitgibt, nicht in einer
    // Variablen im Modulbereich: ein Worker-Isolat bedient durchaus mehrere Anfragen
    // gleichzeitig, und die wuerden sich ihre Fehlertexte gegenseitig ueberschreiben.
    if (errRef) errRef.text = `${res.status} ${await res.text().catch(() => "")}`.trim();
    return null;
  }
  return res.json();
}

async function log(env, key, hwid, ip, success, reason) {
  await supabaseFetch(env, "rest/v1/validation_logs", "POST", {
    license_key: key,
    hwid,
    ip,
    success,
    reason,
  }).catch(() => {});
}

function json(data, status = 200) {
  return new Response(JSON.stringify(data), {
    status,
    headers: { ...CORS, "Content-Type": "application/json" },
  });
}
