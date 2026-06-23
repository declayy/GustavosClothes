-- GustavosClothes License Database Schema
-- Paste this into: Supabase Dashboard → SQL Editor → New Query → Run

CREATE TABLE IF NOT EXISTS licenses (
  id           UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  key          TEXT UNIQUE NOT NULL,
  tier         TEXT NOT NULL DEFAULT 'basic',   -- 'basic' or 'pro'
  username     TEXT NOT NULL,
  email        TEXT,
  hwid         TEXT,                            -- bound after first activation
  is_active    BOOLEAN NOT NULL DEFAULT true,
  expires_at   TIMESTAMPTZ,                     -- NULL = lifetime
  created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  last_seen_at TIMESTAMPTZ
);

CREATE TABLE IF NOT EXISTS validation_logs (
  id          UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  license_key TEXT NOT NULL,
  hwid        TEXT NOT NULL,
  ip          TEXT,
  success     BOOLEAN NOT NULL,
  reason      TEXT,
  created_at  TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

-- Index for fast key lookups
CREATE INDEX IF NOT EXISTS idx_licenses_key ON licenses(key);

-- Row Level Security (RLS)
-- Blocks all public access. Only the service_role key (used by the Worker) bypasses RLS.
ALTER TABLE licenses ENABLE ROW LEVEL SECURITY;
ALTER TABLE validation_logs ENABLE ROW LEVEL SECURITY;

-- No public policies = nobody with anon/authenticated key can read or write
-- The Cloudflare Worker uses service_role which bypasses RLS entirely → still works

-- Insert a test license so you can log in immediately
INSERT INTO licenses (key, tier, username, email, expires_at)
VALUES (
  'TEST-0000-0000-0001',
  'pro',
  'Gustavo',
  'test@gustavosclothes.com',
  NULL  -- lifetime
) ON CONFLICT DO NOTHING;
