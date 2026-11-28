using Microsoft.EntityFrameworkCore.Migrations;

public partial class AddAgentMemorySchema : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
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
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(
            """
            DROP TABLE IF EXISTS agent_knowledge_chunks;
            DROP TABLE IF EXISTS agent_user_memories;
            DROP TABLE IF EXISTS agent_session_summaries;
            DROP TABLE IF EXISTS agent_chat_messages;
            DROP TABLE IF EXISTS agent_chat_sessions;
            """);
    }
}
