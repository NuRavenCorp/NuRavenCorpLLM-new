-- NuRavenCorpLLM full PostgreSQL schema bootstrap
-- Run from repository root with psql:
--   psql "$DATABASE_URL" -f infra/sql/nuravencorpllm_full_postgres_schema.sql

-- Core schema (users/craft/assistant/agency/media-agent/karaoke/live-stream + indexes/seeds)
\ir ../../docker/postgres/init.sql

-- Journalism schema
\ir journalism/01_journalism_schema.sql
\ir journalism/02_journalism_upvotes.sql
\ir journalism/03_journalism_comments.sql
\ir journalism/04_bot_transparency.sql

-- Agent memory schema (from AddAgentMemorySchema migration)
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS agent_chat_sessions (
    "SessionId" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL,
    "AgentId" character varying(120) NOT NULL,
    "Title" character varying(160) NOT NULL DEFAULT 'New Conversation',
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS agent_chat_messages (
    "Id" uuid PRIMARY KEY,
    "SessionId" uuid NOT NULL,
    "UserId" uuid NOT NULL,
    "AgentId" character varying(120) NOT NULL,
    "Role" character varying(24) NOT NULL,
    "Content" text NOT NULL,
    "IsSummarized" boolean NOT NULL DEFAULT false,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS agent_session_summaries (
    "SessionId" uuid PRIMARY KEY,
    "SummaryText" text NOT NULL DEFAULT '',
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS agent_user_memories (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL,
    "AgentId" character varying(120) NULL,
    "Fact" text NOT NULL,
    "Category" character varying(48) NOT NULL DEFAULT 'general',
    "Embedding" vector(1536) NOT NULL,
    "IsPinned" boolean NOT NULL DEFAULT false,
    "AccessCount" integer NOT NULL DEFAULT 1,
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "LastAccessedAt" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE TABLE IF NOT EXISTS agent_knowledge_chunks (
    "Id" uuid PRIMARY KEY,
    "UserId" uuid NOT NULL,
    "AgentId" character varying(120) NULL,
    "FileName" character varying(260) NOT NULL,
    "ChunkIndex" integer NOT NULL,
    "Content" text NOT NULL,
    "Embedding" vector(1536) NOT NULL,
    "UploadedAt" timestamp with time zone NOT NULL DEFAULT NOW()
);

CREATE INDEX IF NOT EXISTS "IX_agent_chat_sessions_user_agent_updated"
    ON agent_chat_sessions ("UserId", "AgentId", "UpdatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_agent_chat_messages_session_summary_created"
    ON agent_chat_messages ("SessionId", "IsSummarized", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_agent_chat_messages_user_agent_created"
    ON agent_chat_messages ("UserId", "AgentId", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_agent_user_memories_user_agent"
    ON agent_user_memories ("UserId", "AgentId");
CREATE INDEX IF NOT EXISTS "IX_agent_user_memories_embedding_hnsw"
    ON agent_user_memories USING hnsw ("Embedding" vector_cosine_ops);
CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_user_agent"
    ON agent_knowledge_chunks ("UserId", "AgentId");
CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_user_file"
    ON agent_knowledge_chunks ("UserId", "FileName");
CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_embedding_hnsw"
    ON agent_knowledge_chunks USING hnsw ("Embedding" vector_cosine_ops);

-- Neurocentric schema (from MultiTenantAndFTS + TenancyAndFeedback + AuditAndQueryLog)
CREATE EXTENSION IF NOT EXISTS vector;

CREATE TABLE IF NOT EXISTS nc_chunks (
    "Id" uuid NOT NULL,
    "DocumentId" uuid NOT NULL,
    "KnowledgeBaseId" uuid NOT NULL,
    "Text" text NOT NULL,
    "Embedding" vector(768) NOT NULL,
    CONSTRAINT "PK_nc_chunks" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_conversations (
    "Id" uuid NOT NULL,
    "KnowledgeBaseId" uuid NULL,
    "Title" character varying(200) NOT NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    CONSTRAINT "PK_nc_conversations" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_documents (
    "Id" uuid NOT NULL,
    "KnowledgeBaseId" uuid NOT NULL,
    "FileName" character varying(260) NOT NULL,
    "ContentType" text NULL,
    "StoragePath" character varying(1200) NOT NULL,
    "Status" character varying(32) NOT NULL,
    "Error" text NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_nc_documents" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_knowledge_bases (
    "Id" uuid NOT NULL,
    "Name" character varying(200) NOT NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    "UserId" uuid NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
    CONSTRAINT "PK_nc_knowledge_bases" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_messages (
    "Id" uuid NOT NULL,
    "ConversationId" uuid NOT NULL,
    "Role" character varying(16) NOT NULL,
    "Text" text NOT NULL,
    "CitationsJson" text NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_nc_messages" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_routing_feedback (
    "Id" uuid NOT NULL,
    "QueryText" text NOT NULL,
    "ChosenTarget" character varying(64) NOT NULL,
    "Accepted" boolean NOT NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_nc_routing_feedback" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_audit_entries (
    "Id" uuid NOT NULL,
    "UserId" uuid NULL,
    "Path" character varying(500) NOT NULL,
    "Method" character varying(10) NOT NULL,
    "StatusCode" integer NOT NULL,
    "Ip" character varying(64) NULL,
    "Timestamp" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_nc_audit_entries" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS nc_query_logs (
    "Id" uuid NOT NULL,
    "UserId" uuid NOT NULL,
    "ConversationId" uuid NOT NULL,
    "Query" text NOT NULL,
    "KnowledgeBaseId" uuid NULL,
    "RetrievedChunkIdsJson" text NULL,
    "CitedChunkIdsJson" text NULL,
    "ModelTarget" character varying(64) NOT NULL,
    "UserRating" integer NULL,
    "CreatedUtc" timestamp with time zone NOT NULL,
    CONSTRAINT "PK_nc_query_logs" PRIMARY KEY ("Id")
);

CREATE INDEX IF NOT EXISTS "IX_nc_chunks_DocumentId" ON nc_chunks ("DocumentId");
CREATE INDEX IF NOT EXISTS "IX_nc_chunks_KnowledgeBaseId" ON nc_chunks ("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_conversations_KnowledgeBaseId" ON nc_conversations ("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_conversations_UserId" ON nc_conversations ("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_documents_KnowledgeBaseId" ON nc_documents ("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_knowledge_bases_UserId" ON nc_knowledge_bases ("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_messages_ConversationId_CreatedUtc" ON nc_messages ("ConversationId", "CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_routing_feedback_ChosenTarget_Accepted" ON nc_routing_feedback ("ChosenTarget", "Accepted");
CREATE INDEX IF NOT EXISTS "IX_nc_routing_feedback_CreatedUtc" ON nc_routing_feedback ("CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_audit_entries_Timestamp" ON nc_audit_entries ("Timestamp");
CREATE INDEX IF NOT EXISTS "IX_nc_audit_entries_UserId" ON nc_audit_entries ("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_query_logs_ConversationId" ON nc_query_logs ("ConversationId");
CREATE INDEX IF NOT EXISTS "IX_nc_query_logs_UserId_CreatedUtc" ON nc_query_logs ("UserId", "CreatedUtc");

ALTER TABLE nc_chunks
ADD COLUMN IF NOT EXISTS "SearchVector" tsvector
GENERATED ALWAYS AS (to_tsvector('english', coalesce("Text", ''))) STORED;

CREATE INDEX IF NOT EXISTS "ix_chunks_search" ON nc_chunks USING GIN ("SearchVector");
