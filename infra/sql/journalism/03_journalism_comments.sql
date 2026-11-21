-- Migration 03: Article comments table for engagement / bot responses
-- Run after 01 and 02 migrations.

CREATE TABLE IF NOT EXISTS journalism_article_comments (
    id                  UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
    article_id          UUID        NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    author_user_id      VARCHAR(128) NOT NULL,
    author_display_name VARCHAR(200) NOT NULL DEFAULT 'Anonymous',
    body                TEXT        NOT NULL CHECK (char_length(body) BETWEEN 1 AND 2000),
    is_bot              BOOLEAN     NOT NULL DEFAULT FALSE,
    created_at          TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_comments_article_created
    ON journalism_article_comments(article_id, created_at DESC);

CREATE INDEX IF NOT EXISTS idx_comments_author
    ON journalism_article_comments(author_user_id);

-- Article comment count cache (updated via trigger)
ALTER TABLE journalism_articles
    ADD COLUMN IF NOT EXISTS comment_count INT NOT NULL DEFAULT 0;

CREATE OR REPLACE FUNCTION trg_sync_comment_count()
RETURNS TRIGGER LANGUAGE plpgsql AS $$
BEGIN
    IF TG_OP = 'INSERT' THEN
        UPDATE journalism_articles SET comment_count = comment_count + 1 WHERE id = NEW.article_id;
    ELSIF TG_OP = 'DELETE' THEN
        UPDATE journalism_articles SET comment_count = GREATEST(0, comment_count - 1) WHERE id = OLD.article_id;
    END IF;
    RETURN NULL;
END;
$$;

DROP TRIGGER IF EXISTS trg_comment_count ON journalism_article_comments;
CREATE TRIGGER trg_comment_count
AFTER INSERT OR DELETE ON journalism_article_comments
FOR EACH ROW EXECUTE FUNCTION trg_sync_comment_count();
