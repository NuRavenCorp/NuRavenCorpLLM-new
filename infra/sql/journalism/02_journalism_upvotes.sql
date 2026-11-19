CREATE TABLE IF NOT EXISTS journalism_article_upvotes (
    article_id UUID NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    user_id VARCHAR(128) NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    PRIMARY KEY (article_id, user_id)
);

CREATE INDEX IF NOT EXISTS idx_article_upvotes_user ON journalism_article_upvotes(user_id);

ALTER TABLE journalism_articles
    ADD COLUMN IF NOT EXISTS promoted_at TIMESTAMPTZ;
