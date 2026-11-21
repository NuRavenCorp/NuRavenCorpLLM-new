-- Migration 04: Bot-transparency columns on articles
-- Adds is_bot flag auto-detected from author_user_id prefix pattern.
-- Also adds author_display_name for human-readable bylines in the feed.

ALTER TABLE journalism_articles
    ADD COLUMN IF NOT EXISTS is_bot BOOLEAN NOT NULL DEFAULT FALSE;

ALTER TABLE journalism_articles
    ADD COLUMN IF NOT EXISTS author_display_name VARCHAR(200) NOT NULL DEFAULT '';

-- Back-fill existing rows with empty display name (will appear as "Anonymous")
-- New posts set this from the JWT Name claim at insert time.

CREATE INDEX IF NOT EXISTS idx_articles_is_bot
    ON journalism_articles(is_bot, published_at DESC) WHERE is_bot = TRUE;
