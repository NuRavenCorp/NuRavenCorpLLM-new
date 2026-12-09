PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS journalism_media_submissions (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    user_id TEXT NOT NULL,
    staging_key TEXT NOT NULL,
    public_cdn_url TEXT,
    content_type TEXT NOT NULL,
    user_caption TEXT NOT NULL,
    decision TEXT NOT NULL DEFAULT 'HOLD_FOR_HUMAN',
    confidence_score REAL NOT NULL DEFAULT 0.000,
    flags TEXT NOT NULL DEFAULT '[]',
    rejection_reason TEXT,
    media_transcript TEXT,
    visual_summary TEXT,
    pipeline_used TEXT NOT NULL,
    reviewed_by_admin_id TEXT,
    reviewed_at TEXT,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_media_submissions_decision
    ON journalism_media_submissions(decision, created_at);

CREATE TABLE IF NOT EXISTS journalism_articles (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    author_user_id TEXT NOT NULL,
    media_submission_id TEXT REFERENCES journalism_media_submissions(id) ON DELETE SET NULL,
    headline TEXT NOT NULL,
    body_text TEXT NOT NULL,
    public_media_url TEXT,
    zip_code TEXT,
    city TEXT,
    state_code TEXT,
    ai_assisted INTEGER NOT NULL DEFAULT 0,
    accepted_edits_count INTEGER NOT NULL DEFAULT 0,
    promoted_to_main_feed INTEGER NOT NULL DEFAULT 0,
    upvotes INTEGER NOT NULL DEFAULT 0,
    promoted_at TEXT,
    comment_count INTEGER NOT NULL DEFAULT 0,
    is_bot INTEGER NOT NULL DEFAULT 0,
    author_display_name TEXT NOT NULL DEFAULT '',
    published_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_articles_zip_published ON journalism_articles(zip_code, published_at DESC);
CREATE INDEX IF NOT EXISTS idx_articles_national_published ON journalism_articles(published_at DESC);
CREATE INDEX IF NOT EXISTS idx_articles_promoted ON journalism_articles(promoted_to_main_feed, upvotes DESC);
CREATE INDEX IF NOT EXISTS idx_articles_promoted_at ON journalism_articles(promoted_at DESC) WHERE promoted_to_main_feed = 1;
CREATE INDEX IF NOT EXISTS idx_articles_is_bot ON journalism_articles(is_bot, published_at DESC) WHERE is_bot = 1;

CREATE TABLE IF NOT EXISTS journalism_article_audit_logs (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    article_id TEXT NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    media_submission_id TEXT REFERENCES journalism_media_submissions(id) ON DELETE SET NULL,
    author_user_id TEXT NOT NULL,
    raw_headline TEXT NOT NULL,
    raw_draft_text TEXT NOT NULL,
    published_headline TEXT NOT NULL,
    published_body_text TEXT NOT NULL,
    ai_suggestions_json TEXT NOT NULL DEFAULT '{}',
    accepted_edits_count INTEGER NOT NULL DEFAULT 0,
    headline_match_score REAL,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_article_audit_article_id ON journalism_article_audit_logs(article_id);

CREATE TABLE IF NOT EXISTS journalism_article_upvotes (
    article_id TEXT NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    user_id TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (article_id, user_id)
);

CREATE INDEX IF NOT EXISTS idx_article_upvotes_user ON journalism_article_upvotes(user_id);

CREATE TABLE IF NOT EXISTS journalism_article_comments (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    article_id TEXT NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    author_user_id TEXT NOT NULL,
    author_display_name TEXT NOT NULL DEFAULT 'Anonymous',
    body TEXT NOT NULL CHECK (length(body) BETWEEN 1 AND 2000),
    is_bot INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE INDEX IF NOT EXISTS idx_comments_article_created
    ON journalism_article_comments(article_id, created_at DESC);

CREATE INDEX IF NOT EXISTS idx_comments_author
    ON journalism_article_comments(author_user_id);

CREATE TRIGGER IF NOT EXISTS trg_comment_count_insert
AFTER INSERT ON journalism_article_comments
FOR EACH ROW
BEGIN
    UPDATE journalism_articles
    SET comment_count = comment_count + 1
    WHERE id = NEW.article_id;
END;

CREATE TRIGGER IF NOT EXISTS trg_comment_count_delete
AFTER DELETE ON journalism_article_comments
FOR EACH ROW
BEGIN
    UPDATE journalism_articles
    SET comment_count = CASE WHEN comment_count > 0 THEN comment_count - 1 ELSE 0 END
    WHERE id = OLD.article_id;
END;
