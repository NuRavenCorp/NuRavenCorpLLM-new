CREATE TABLE IF NOT EXISTS journalism_media_submissions (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    user_id VARCHAR(128) NOT NULL,
    staging_key TEXT NOT NULL,
    public_cdn_url TEXT,
    content_type VARCHAR(100) NOT NULL,
    user_caption TEXT NOT NULL,
    decision VARCHAR(32) NOT NULL DEFAULT 'HOLD_FOR_HUMAN',
    confidence_score NUMERIC(4, 3) NOT NULL DEFAULT 0.000,
    flags JSONB NOT NULL DEFAULT '[]'::jsonb,
    rejection_reason TEXT,
    media_transcript TEXT,
    visual_summary TEXT,
    pipeline_used VARCHAR(64) NOT NULL,
    reviewed_by_admin_id VARCHAR(128),
    reviewed_at TIMESTAMPTZ,
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_media_submissions_decision
    ON journalism_media_submissions(decision, created_at);

CREATE TABLE IF NOT EXISTS journalism_articles (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    author_user_id VARCHAR(128) NOT NULL,
    media_submission_id UUID REFERENCES journalism_media_submissions(id) ON DELETE SET NULL,
    headline TEXT NOT NULL,
    body_text TEXT NOT NULL,
    public_media_url TEXT,
    zip_code VARCHAR(10),
    city VARCHAR(100),
    state_code VARCHAR(2),
    ai_assisted BOOLEAN NOT NULL DEFAULT FALSE,
    accepted_edits_count INT NOT NULL DEFAULT 0,
    promoted_to_main_feed BOOLEAN NOT NULL DEFAULT FALSE,
    upvotes INT NOT NULL DEFAULT 0,
    promoted_at TIMESTAMPTZ,
    published_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_articles_zip_published ON journalism_articles(zip_code, published_at DESC);
CREATE INDEX IF NOT EXISTS idx_articles_national_published ON journalism_articles(published_at DESC);
CREATE INDEX IF NOT EXISTS idx_articles_promoted ON journalism_articles(promoted_to_main_feed, upvotes DESC);
CREATE INDEX IF NOT EXISTS idx_articles_promoted_at ON journalism_articles(promoted_at DESC) WHERE promoted_to_main_feed = TRUE;

CREATE TABLE IF NOT EXISTS journalism_article_audit_logs (
    id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
    article_id UUID NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    media_submission_id UUID REFERENCES journalism_media_submissions(id) ON DELETE SET NULL,
    author_user_id VARCHAR(128) NOT NULL,
    raw_headline TEXT NOT NULL,
    raw_draft_text TEXT NOT NULL,
    published_headline TEXT NOT NULL,
    published_body_text TEXT NOT NULL,
    ai_suggestions_json JSONB NOT NULL DEFAULT '{}'::jsonb,
    accepted_edits_count INT NOT NULL DEFAULT 0,
    headline_match_score NUMERIC(4, 3),
    created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS idx_article_audit_article_id ON journalism_article_audit_logs(article_id);
