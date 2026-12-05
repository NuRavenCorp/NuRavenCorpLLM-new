CREATE TABLE IF NOT EXISTS cross_site_events (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    source_site TEXT NOT NULL,
    event_type TEXT NOT NULL,
    payload TEXT NOT NULL DEFAULT '{}',
    status TEXT NOT NULL DEFAULT 'received',
    processed_at TEXT,
    error TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE TABLE IF NOT EXISTS cross_site_registrations (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    site_key TEXT NOT NULL UNIQUE,
    display_name TEXT NOT NULL,
    base_url TEXT NOT NULL,
    api_key_hash TEXT NOT NULL,
    capabilities TEXT NOT NULL DEFAULT '[]',
    is_active INTEGER NOT NULL DEFAULT 1,
    last_seen_at TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    updated_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);
CREATE INDEX IF NOT EXISTS idx_cross_site_events_source ON cross_site_events(source_site, event_type, created_at);
CREATE INDEX IF NOT EXISTS idx_cross_site_events_status ON cross_site_events(status, created_at);
INSERT INTO cross_site_registrations (site_key, display_name, base_url, api_key_hash, capabilities)
SELECT 'wiseravenshare','WiseRavenShare','https://wiseravenshare.com','pending-setup','["journalism","karaoke","golive","social"]'
WHERE NOT EXISTS (SELECT 1 FROM cross_site_registrations WHERE site_key='wiseravenshare');
INSERT INTO cross_site_registrations (site_key, display_name, base_url, api_key_hash, capabilities)
SELECT 'wiseravenstream','WiseRavenStream','https://wiseravenstream.com','pending-setup','["streaming","golive","library","pages"]'
WHERE NOT EXISTS (SELECT 1 FROM cross_site_registrations WHERE site_key='wiseravenstream');
INSERT INTO cross_site_registrations (site_key, display_name, base_url, api_key_hash, capabilities)
SELECT 'voterallianceus','VoterAlliance US','https://voterallianceus.com','pending-setup','["civic","voter-data","elections"]'
WHERE NOT EXISTS (SELECT 1 FROM cross_site_registrations WHERE site_key='voterallianceus');
INSERT INTO cross_site_registrations (site_key, display_name, base_url, api_key_hash, capabilities)
SELECT 'wiserraven','WiseRaven','https://wiserraven.org','pending-setup','["ai","chat","neurocentric"]'
WHERE NOT EXISTS (SELECT 1 FROM cross_site_registrations WHERE site_key='wiserraven');
