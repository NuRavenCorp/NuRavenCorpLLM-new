-- Password Encryption Agent (PEA) D1 schema
-- Apply with: npx wrangler d1 execute nuravencorpllm_db --remote --file infra/sql/pea_d1_schema.sql

PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS pea_site_registry (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    site_key TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    base_url TEXT NOT NULL,
    admin_contact_email TEXT,
    is_active INTEGER NOT NULL DEFAULT 1,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS pea_password_policies (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    site_key TEXT NOT NULL UNIQUE REFERENCES pea_site_registry(site_key) ON DELETE CASCADE,
    min_length INTEGER NOT NULL DEFAULT 20,
    max_length INTEGER NOT NULL DEFAULT 64,
    require_upper INTEGER NOT NULL DEFAULT 1,
    require_lower INTEGER NOT NULL DEFAULT 1,
    require_digit INTEGER NOT NULL DEFAULT 1,
    require_special INTEGER NOT NULL DEFAULT 1,
    special_chars TEXT NOT NULL DEFAULT '!@#$%^&*()-_=+[]{}|;:,.<>?',
    rotation_days INTEGER NOT NULL DEFAULT 90,
    prevent_reuse_count INTEGER NOT NULL DEFAULT 10,
    algorithm TEXT NOT NULL DEFAULT 'pbkdf2-sha512',
    iterations INTEGER NOT NULL DEFAULT 600000,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS pea_admin_credentials (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    site_key TEXT NOT NULL REFERENCES pea_site_registry(site_key) ON DELETE CASCADE,
    admin_id TEXT NOT NULL,
    email TEXT NOT NULL,
    display_name TEXT,
    password_hash TEXT,
    salt TEXT,
    algorithm TEXT NOT NULL DEFAULT 'pbkdf2-sha512',
    status TEXT NOT NULL DEFAULT 'active',
    last_rotated_at TEXT,
    next_rotation_due TEXT,
    provisioned_by TEXT,
    provisioned_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    revoked_at TEXT,
    revoked_by TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    UNIQUE(site_key, email)
);

CREATE TABLE IF NOT EXISTS pea_rotation_log (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    credential_id TEXT NOT NULL REFERENCES pea_admin_credentials(id) ON DELETE CASCADE,
    site_key TEXT NOT NULL,
    admin_id TEXT NOT NULL,
    action TEXT NOT NULL,
    performed_by TEXT,
    old_hash_hint TEXT,
    success INTEGER NOT NULL DEFAULT 1,
    failure_reason TEXT,
    ip_address TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS pea_broadcast_jobs (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    admin_id TEXT NOT NULL,
    email TEXT NOT NULL,
    initiated_by TEXT,
    target_sites TEXT NOT NULL DEFAULT '[]',
    completed_sites TEXT NOT NULL DEFAULT '[]',
    failed_sites TEXT NOT NULL DEFAULT '[]',
    status TEXT NOT NULL DEFAULT 'pending',
    started_at TEXT,
    completed_at TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_pea_credentials_site_email ON pea_admin_credentials(site_key, email);
CREATE INDEX IF NOT EXISTS idx_pea_credentials_status ON pea_admin_credentials(status, next_rotation_due);
CREATE INDEX IF NOT EXISTS idx_pea_rotation_log_credential ON pea_rotation_log(credential_id, created_at);
CREATE INDEX IF NOT EXISTS idx_pea_rotation_log_site ON pea_rotation_log(site_key, created_at);
CREATE INDEX IF NOT EXISTS idx_pea_broadcast_jobs_admin ON pea_broadcast_jobs(admin_id, status);

-- Site registry seeds
INSERT INTO pea_site_registry (site_key, display_name, base_url)
SELECT 'nuravencorpllm', 'NuRavenCorpLLM', 'https://wise-ravens.com'
WHERE NOT EXISTS (SELECT 1 FROM pea_site_registry WHERE site_key='nuravencorpllm');

INSERT INTO pea_site_registry (site_key, display_name, base_url)
SELECT 'wiserraven', 'WiseRaven', 'https://wiserraven.org'
WHERE NOT EXISTS (SELECT 1 FROM pea_site_registry WHERE site_key='wiserraven');

INSERT INTO pea_site_registry (site_key, display_name, base_url)
SELECT 'wiseravenshare', 'WiseRavenShare', 'https://wiseravenshare.com'
WHERE NOT EXISTS (SELECT 1 FROM pea_site_registry WHERE site_key='wiseravenshare');

INSERT INTO pea_site_registry (site_key, display_name, base_url)
SELECT 'wiseravenstream', 'WiseRavenStream', 'https://wiseravenstream.com'
WHERE NOT EXISTS (SELECT 1 FROM pea_site_registry WHERE site_key='wiseravenstream');

INSERT INTO pea_site_registry (site_key, display_name, base_url)
SELECT 'voterallianceus', 'VoterAlliance US', 'https://voterallianceus.com'
WHERE NOT EXISTS (SELECT 1 FROM pea_site_registry WHERE site_key='voterallianceus');

-- Default policies for each site
INSERT INTO pea_password_policies (site_key, min_length, rotation_days)
SELECT 'nuravencorpllm', 24, 90
WHERE NOT EXISTS (SELECT 1 FROM pea_password_policies WHERE site_key='nuravencorpllm');

INSERT INTO pea_password_policies (site_key, min_length, rotation_days)
SELECT 'wiserraven', 24, 90
WHERE NOT EXISTS (SELECT 1 FROM pea_password_policies WHERE site_key='wiserraven');

INSERT INTO pea_password_policies (site_key, min_length, rotation_days)
SELECT 'wiseravenshare', 24, 60
WHERE NOT EXISTS (SELECT 1 FROM pea_password_policies WHERE site_key='wiseravenshare');

INSERT INTO pea_password_policies (site_key, min_length, rotation_days)
SELECT 'wiseravenstream', 24, 60
WHERE NOT EXISTS (SELECT 1 FROM pea_password_policies WHERE site_key='wiseravenstream');

INSERT INTO pea_password_policies (site_key, min_length, rotation_days)
SELECT 'voterallianceus', 32, 30
WHERE NOT EXISTS (SELECT 1 FROM pea_password_policies WHERE site_key='voterallianceus');
