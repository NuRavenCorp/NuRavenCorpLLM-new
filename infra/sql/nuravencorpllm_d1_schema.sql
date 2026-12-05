-- =============================================================================
-- NuRavenCorpLLM — Cloudflare D1 (SQLite) full schema
-- Translated from docker/postgres/init.sql + all EF migrations
-- Apply with:
--   npx wrangler d1 execute nuravencorpllm_db --remote --file infra/sql/nuravencorpllm_d1_schema.sql
-- =============================================================================

PRAGMA foreign_keys = ON;

-- ---------------------------------------------------------------------------
-- Core / Users
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS "Users" (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "DisplayName" TEXT NOT NULL,
    "Email"       TEXT,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

-- ---------------------------------------------------------------------------
-- Craft domain hierarchy
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS "CraftDomains" (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Key"         TEXT NOT NULL,
    "Name"        TEXT NOT NULL,
    "Description" TEXT,
    "IconEmoji"   TEXT,
    "SortOrder"   INTEGER NOT NULL DEFAULT 0,
    "IsActive"    INTEGER NOT NULL DEFAULT 1,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

CREATE TABLE IF NOT EXISTS "CraftSkills" (
    "Id"                TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "CraftDomainId"     TEXT NOT NULL REFERENCES "CraftDomains"("Id") ON DELETE CASCADE,
    "Key"               TEXT NOT NULL,
    "Name"              TEXT NOT NULL,
    "Description"       TEXT,
    "Difficulty"        INTEGER NOT NULL DEFAULT 0,
    "MeasurementSignal" TEXT,
    "Weight"            INTEGER NOT NULL DEFAULT 0,
    "ParentSkillId"     TEXT REFERENCES "CraftSkills"("Id"),
    "CreatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"         INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"         TEXT
);

CREATE TABLE IF NOT EXISTS "CraftPrinciples" (
    "Id"             TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "CraftDomainId"  TEXT NOT NULL REFERENCES "CraftDomains"("Id") ON DELETE CASCADE,
    "SkillId"        TEXT,
    "Title"          TEXT NOT NULL,
    "Body"           TEXT NOT NULL,
    "Example"        TEXT,
    "CounterExample" TEXT,
    "Author"         TEXT,
    "SourceUrl"      TEXT,
    "Kind"           INTEGER NOT NULL DEFAULT 0,
    "Importance"     INTEGER NOT NULL DEFAULT 0,
    "Tags"           TEXT,
    "Embedding"      TEXT,
    "CreatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"      INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"      TEXT
);

CREATE TABLE IF NOT EXISTS "CraftSources" (
    "Id"            TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "CraftDomainId" TEXT NOT NULL REFERENCES "CraftDomains"("Id") ON DELETE CASCADE,
    "Title"         TEXT NOT NULL,
    "Author"        TEXT,
    "Kind"          INTEGER NOT NULL DEFAULT 0,
    "Status"        INTEGER NOT NULL DEFAULT 0,
    "Url"           TEXT,
    "RawContent"    TEXT,
    "ContentLength" INTEGER NOT NULL DEFAULT 0,
    "IngestedAt"    TEXT,
    "ErrorMessage"  TEXT,
    "Metadata"      TEXT,
    "CreatedAt"     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"     INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"     TEXT
);

CREATE TABLE IF NOT EXISTS "CraftInsights" (
    "Id"              TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "SourceId"        TEXT NOT NULL REFERENCES "CraftSources"("Id") ON DELETE CASCADE,
    "Title"           TEXT NOT NULL,
    "Content"         TEXT NOT NULL,
    "Quote"           TEXT,
    "PageOrTimestamp" INTEGER,
    "Embedding"       TEXT,
    "Quality"         INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"       TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"       TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"       INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"       TEXT
);

CREATE TABLE IF NOT EXISTS "CraftLessons" (
    "Id"                  TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "CraftDomainId"       TEXT NOT NULL REFERENCES "CraftDomains"("Id") ON DELETE CASCADE,
    "SkillId"             TEXT REFERENCES "CraftSkills"("Id"),
    "Title"               TEXT NOT NULL,
    "Summary"             TEXT NOT NULL,
    "Content"             TEXT NOT NULL,
    "Format"              INTEGER NOT NULL DEFAULT 0,
    "Level"               INTEGER NOT NULL DEFAULT 0,
    "EstimatedMinutes"    INTEGER NOT NULL DEFAULT 0,
    "OrderIndex"          INTEGER NOT NULL DEFAULT 0,
    "MasterExamples"      TEXT,
    "MasterPractitioners" TEXT,
    "Evidence"            TEXT,
    "PersonalizedPrompt"  TEXT,
    "Prerequisites"       TEXT,
    "RelatedSkills"       TEXT,
    "Embedding"           TEXT,
    "CreatedAt"           TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"           TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"           INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"           TEXT
);

CREATE TABLE IF NOT EXISTS "CraftMasters" (
    "Id"             TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Name"           TEXT NOT NULL,
    "Domains"        TEXT,
    "Bio"            TEXT,
    "SignatureStyle" TEXT,
    "NotableWorks"   TEXT,
    "Techniques"     TEXT,
    "Analysis"       TEXT,
    "StyleEmbedding" TEXT,
    "CreatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"      INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"      TEXT
);

CREATE TABLE IF NOT EXISTS "CraftObservations" (
    "Id"              TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"          TEXT NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "ContentId"       TEXT,
    "DomainKey"       TEXT NOT NULL,
    "Type"            INTEGER NOT NULL DEFAULT 0,
    "Action"          INTEGER NOT NULL DEFAULT 0,
    "SuccessMetric"   REAL,
    "MetricName"      TEXT,
    "Signals"         TEXT,
    "Features"        TEXT,
    "Context"         TEXT,
    "DetectedPattern" TEXT,
    "Embedding"       TEXT,
    "CreatedAt"       TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"       TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"       INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"       TEXT
);

CREATE TABLE IF NOT EXISTS "UserCraftProfiles" (
    "Id"                 TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"             TEXT NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "PrimaryDomain"      TEXT NOT NULL,
    "FocusDomains"       TEXT,
    "DomainScores"       TEXT,
    "CraftLevel"         INTEGER NOT NULL DEFAULT 0,
    "TotalCraftPoints"   INTEGER NOT NULL DEFAULT 0,
    "LearningStreakDays"  INTEGER NOT NULL DEFAULT 0,
    "LastAnalyzedAt"     TEXT,
    "LastCoachedAt"      TEXT,
    "CreatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"          INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"          TEXT
);

CREATE TABLE IF NOT EXISTS "UserCraftSkillScore" (
    "Id"                 TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"             TEXT NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "SkillId"            TEXT NOT NULL REFERENCES "CraftSkills"("Id") ON DELETE CASCADE,
    "Score"              REAL NOT NULL DEFAULT 0,
    "SampleSize"         INTEGER NOT NULL DEFAULT 0,
    "Confidence"         REAL NOT NULL DEFAULT 0,
    "LastUpdated"        TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "Evidence"           TEXT,
    "UserCraftProfileId" TEXT REFERENCES "UserCraftProfiles"("Id"),
    "CreatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"          INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"          TEXT
);

CREATE TABLE IF NOT EXISTS "CraftCoachingSessions" (
    "Id"                 TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"             TEXT NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
    "ContentId"          TEXT,
    "DomainKey"          TEXT NOT NULL,
    "Trigger"            INTEGER NOT NULL DEFAULT 0,
    "Input"              TEXT NOT NULL DEFAULT '',
    "Context"            TEXT,
    "Output"             TEXT,
    "OverallScore"       REAL,
    "Summary"            TEXT,
    "AppliedAt"          TEXT,
    "AppliedImpact"      REAL,
    "UserCraftProfileId" TEXT REFERENCES "UserCraftProfiles"("Id"),
    "CreatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"          INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"          TEXT
);

CREATE TABLE IF NOT EXISTS "CraftCoachingSuggestions" (
    "Id"             TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "SessionId"      TEXT NOT NULL REFERENCES "CraftCoachingSessions"("Id") ON DELETE CASCADE,
    "SkillKey"       TEXT NOT NULL,
    "Kind"           INTEGER NOT NULL DEFAULT 0,
    "Title"          TEXT NOT NULL,
    "Detail"         TEXT NOT NULL DEFAULT '',
    "Example"        TEXT,
    "Priority"       INTEGER NOT NULL DEFAULT 0,
    "MasterExamples" TEXT,
    "Citations"      TEXT,
    "Accepted"       INTEGER NOT NULL DEFAULT 0,
    "Dismissed"      INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"      INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"      TEXT
);

CREATE TABLE IF NOT EXISTS "CraftLessonCompletions" (
    "Id"            TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "LessonId"      TEXT NOT NULL REFERENCES "CraftLessons"("Id") ON DELETE CASCADE,
    "UserId"        TEXT NOT NULL,
    "Score"         REAL,
    "Applied"       INTEGER NOT NULL DEFAULT 0,
    "AppliedImpact" REAL,
    "CompletedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "CreatedAt"     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"     INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"     TEXT
);

-- ---------------------------------------------------------------------------
-- AI data query / registry
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS "DataQueries" (
    "Id"             TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"         TEXT NOT NULL,
    "ConversationId" TEXT,
    "Prompt"         TEXT NOT NULL,
    "Intent"         TEXT NOT NULL,
    "Sources"        TEXT,
    "Filters"        TEXT,
    "Result"         TEXT,
    "OutputBlocks"   TEXT,
    "LatencyMs"      INTEGER NOT NULL DEFAULT 0,
    "TokenUsage"     INTEGER NOT NULL DEFAULT 0,
    "RowsReturned"   INTEGER NOT NULL DEFAULT 0,
    "Status"         INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"      INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"      TEXT
);

CREATE TABLE IF NOT EXISTS "DataQueryTemplates" (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Title"       TEXT NOT NULL,
    "Prompt"      TEXT NOT NULL,
    "Description" TEXT,
    "Category"    TEXT NOT NULL,
    "Sources"     TEXT,
    "SortOrder"   INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

CREATE TABLE IF NOT EXISTS "DataSourceRegistries" (
    "Id"           TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Key"          TEXT NOT NULL,
    "Name"         TEXT NOT NULL,
    "Description"  TEXT,
    "Category"     TEXT NOT NULL,
    "Capabilities" TEXT,
    "Metrics"      TEXT,
    "Dimensions"   TEXT,
    "SchemaHint"   TEXT,
    "IsEnabled"    INTEGER NOT NULL DEFAULT 1,
    "CreatedAt"    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"    INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"    TEXT
);

-- ---------------------------------------------------------------------------
-- Assistant
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS assistant_conversations (
    "Id"                      TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"                  TEXT NOT NULL,
    "Title"                   TEXT NOT NULL DEFAULT '',
    "Channel"                 INTEGER NOT NULL DEFAULT 0,
    "Persona"                 INTEGER NOT NULL DEFAULT 0,
    "IsVoiceEnabled"          INTEGER NOT NULL DEFAULT 1,
    "IsWebGroundingEnabled"   INTEGER NOT NULL DEFAULT 1,
    "IsLearningEnabled"       INTEGER NOT NULL DEFAULT 1,
    "VoiceId"                 TEXT,
    "SystemPromptOverride"    TEXT,
    "MessageCount"            INTEGER NOT NULL DEFAULT 0,
    "TokenUsage"              INTEGER NOT NULL DEFAULT 0,
    "LastMessageAt"           TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "CreatedAt"               TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"               TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"               INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"               TEXT
);

CREATE TABLE IF NOT EXISTS assistant_messages (
    "Id"               TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "ConversationId"   TEXT NOT NULL REFERENCES assistant_conversations("Id") ON DELETE CASCADE,
    "UserId"           TEXT,
    "Role"             INTEGER NOT NULL DEFAULT 0,
    "Content"          TEXT NOT NULL DEFAULT '',
    "AudioUrl"         TEXT,
    "AudioDurationMs"  INTEGER,
    "Transcript"       TEXT,
    "PromptTokens"     INTEGER NOT NULL DEFAULT 0,
    "CompletionTokens" INTEGER NOT NULL DEFAULT 0,
    "LatencyMs"        INTEGER NOT NULL DEFAULT 0,
    "Citations"        TEXT,
    "ToolCalls"        TEXT,
    "Metadata"         TEXT,
    "Status"           INTEGER NOT NULL DEFAULT 1,
    "CreatedAt"        TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"        TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"        INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"        TEXT
);

CREATE TABLE IF NOT EXISTS assistant_knowledge (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Title"       TEXT NOT NULL DEFAULT '',
    "Content"     TEXT NOT NULL DEFAULT '',
    "ContentHash" TEXT NOT NULL DEFAULT '',
    "Source"      TEXT NOT NULL DEFAULT 'wiseravenshare',
    "SourceUrl"   TEXT,
    "SourceId"    TEXT,
    "Category"    TEXT,
    "Tags"        TEXT,
    "IsPublic"    INTEGER NOT NULL DEFAULT 1,
    "IsApproved"  INTEGER NOT NULL DEFAULT 0,
    "ApprovedBy"  TEXT,
    "Metadata"    TEXT,
    "TokenCount"  INTEGER NOT NULL DEFAULT 0,
    "Embedding"   TEXT,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

CREATE TABLE IF NOT EXISTS assistant_learning_samples (
    "Id"                TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Source"            INTEGER NOT NULL DEFAULT 0,
    "Status"            INTEGER NOT NULL DEFAULT 0,
    "UserPrompt"        TEXT NOT NULL DEFAULT '',
    "AssistantResponse" TEXT,
    "IdealResponse"     TEXT,
    "Context"           TEXT,
    "Metadata"          TEXT,
    "ContentHash"       TEXT,
    "QualityScore"      REAL,
    "ConversationId"    TEXT,
    "MessageId"         TEXT,
    "SourceUserId"      TEXT,
    "UsedInTrainingAt"  TEXT,
    "TrainingBatchId"   TEXT,
    "CreatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"         INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"         TEXT
);

CREATE TABLE IF NOT EXISTS assistant_preference_samples (
    "Id"                 TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"             TEXT,
    "ConversationId"     TEXT,
    "MessageId"          TEXT,
    "Prompt"             TEXT NOT NULL DEFAULT '',
    "ChosenResponse"     TEXT NOT NULL DEFAULT '',
    "RejectedResponse"   TEXT NOT NULL DEFAULT '',
    "Source"             TEXT NOT NULL DEFAULT 'feedback',
    "PreferenceStrength" REAL,
    "IsUsedInTraining"   INTEGER NOT NULL DEFAULT 0,
    "UsedInTrainingAt"   TEXT,
    "TrainingBatchId"    TEXT,
    "CreatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"          INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"          TEXT
);

CREATE TABLE IF NOT EXISTS assistant_feedback (
    "Id"                TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "MessageId"         TEXT NOT NULL REFERENCES assistant_messages("Id") ON DELETE CASCADE,
    "UserId"            TEXT,
    "Vote"              INTEGER NOT NULL DEFAULT 0,
    "Rating"            INTEGER,
    "Comment"           TEXT,
    "CorrectedResponse" TEXT,
    "IsUsedInTraining"  INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"         INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"         TEXT
);

-- ---------------------------------------------------------------------------
-- Agency hub / identity memory
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS agency_extensions (
    "Id"                TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Key"               TEXT NOT NULL,
    "DisplayName"       TEXT NOT NULL DEFAULT '',
    "BaseUrl"           TEXT,
    "RouterPath"        TEXT NOT NULL DEFAULT '/agent/router/execute',
    "SchemaPath"        TEXT NOT NULL DEFAULT '/agent/tools/schema',
    "MetadataJson"      TEXT,
    "IsEnabled"         INTEGER NOT NULL DEFAULT 1,
    "IsAgencyExtension" INTEGER NOT NULL DEFAULT 1,
    "LastHealthyAt"     TEXT,
    "CreatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"         TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"         INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"         TEXT
);

CREATE TABLE IF NOT EXISTS user_identity_profiles (
    "Id"               TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"           TEXT NOT NULL,
    "PreferredName"    TEXT,
    "LegalName"        TEXT,
    "Alias"            TEXT,
    "Notes"            TEXT,
    "UsePreferredName" INTEGER NOT NULL DEFAULT 1,
    "CreatedAt"        TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"        TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"        INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"        TEXT
);

CREATE TABLE IF NOT EXISTS system_identity_records (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Key"         TEXT NOT NULL,
    "Value"       TEXT NOT NULL DEFAULT '',
    "Description" TEXT,
    "IsLocked"    INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

-- ---------------------------------------------------------------------------
-- Media agent sessions
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS media_agent_sessions (
    "Id"                 TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "SessionRef"         TEXT NOT NULL,
    "Platform"           INTEGER NOT NULL DEFAULT 0,
    "UserId"             TEXT NOT NULL,
    "ExternalSessionRef" TEXT,
    "ExtensionKey"       TEXT NOT NULL DEFAULT 'wiseravenshare',
    "Status"             INTEGER NOT NULL DEFAULT 0,
    "TurnCount"          INTEGER NOT NULL DEFAULT 0,
    "HistoryJson"        TEXT NOT NULL DEFAULT '[]',
    "EndedAt"            TEXT,
    "CreatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"          TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"          INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"          TEXT
);

CREATE TABLE IF NOT EXISTS media_agent_turns (
    "Id"              TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "SessionId"       TEXT NOT NULL REFERENCES media_agent_sessions("Id") ON DELETE CASCADE,
    "TurnIndex"       INTEGER NOT NULL DEFAULT 0,
    "UserInput"       TEXT NOT NULL DEFAULT '',
    "AssistantText"   TEXT,
    "ToolCallsJson"   TEXT,
    "ToolResultsJson" TEXT,
    "HasError"        INTEGER NOT NULL DEFAULT 0,
    "ErrorMessage"    TEXT,
    "LatencyMs"       INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"       TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"       TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"       INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"       TEXT
);

CREATE TABLE IF NOT EXISTS karaoke_tracks (
    "Id"        TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Title"     TEXT NOT NULL DEFAULT '',
    "Artist"    TEXT,
    "TrackUrl"  TEXT,
    "Source"    TEXT NOT NULL DEFAULT 'karaoke_tracks',
    "CreatedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted" INTEGER NOT NULL DEFAULT 0,
    "DeletedAt" TEXT
);

CREATE TABLE IF NOT EXISTS karaoke_song_files (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "OwnerUserId" TEXT NOT NULL,
    "Title"       TEXT NOT NULL DEFAULT '',
    "Artist"      TEXT,
    "FileUrl"     TEXT NOT NULL DEFAULT '',
    "IsPublic"    INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

CREATE TABLE IF NOT EXISTS live_stream_sessions (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "OwnerUserId" TEXT NOT NULL,
    "StreamTitle" TEXT NOT NULL DEFAULT '',
    "Scene"       TEXT NOT NULL DEFAULT 'default',
    "IsLive"      INTEGER NOT NULL DEFAULT 0,
    "MicMuted"    INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "IsDeleted"   INTEGER NOT NULL DEFAULT 0,
    "DeletedAt"   TEXT
);

-- ---------------------------------------------------------------------------
-- Agent memory (from AddAgentMemorySchema)
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS agent_chat_sessions (
    "SessionId" TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"    TEXT NOT NULL,
    "AgentId"   TEXT NOT NULL,
    "Title"     TEXT NOT NULL DEFAULT 'New Conversation',
    "CreatedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UpdatedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS agent_chat_messages (
    "Id"           TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "SessionId"    TEXT NOT NULL,
    "UserId"       TEXT NOT NULL,
    "AgentId"      TEXT NOT NULL,
    "Role"         TEXT NOT NULL,
    "Content"      TEXT NOT NULL,
    "IsSummarized" INTEGER NOT NULL DEFAULT 0,
    "CreatedAt"    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS agent_session_summaries (
    "SessionId"   TEXT PRIMARY KEY,
    "SummaryText" TEXT NOT NULL DEFAULT '',
    "UpdatedAt"   TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS agent_user_memories (
    "Id"             TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"         TEXT NOT NULL,
    "AgentId"        TEXT,
    "Fact"           TEXT NOT NULL,
    "Category"       TEXT NOT NULL DEFAULT 'general',
    "Embedding"      TEXT,
    "IsPinned"       INTEGER NOT NULL DEFAULT 0,
    "AccessCount"    INTEGER NOT NULL DEFAULT 1,
    "UpdatedAt"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "LastAccessedAt" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS agent_knowledge_chunks (
    "Id"          TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"      TEXT NOT NULL,
    "AgentId"     TEXT,
    "FileName"    TEXT NOT NULL,
    "ChunkIndex"  INTEGER NOT NULL,
    "Content"     TEXT NOT NULL,
    "Embedding"   TEXT,
    "UploadedAt"  TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- ---------------------------------------------------------------------------
-- Neurocentric (nc_*) — from EF Core migrations
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS nc_knowledge_bases (
    "Id"         TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "Name"       TEXT NOT NULL,
    "CreatedUtc" TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UserId"     TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'
);

CREATE TABLE IF NOT EXISTS nc_documents (
    "Id"              TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "KnowledgeBaseId" TEXT NOT NULL REFERENCES nc_knowledge_bases("Id"),
    "FileName"        TEXT NOT NULL,
    "ContentType"     TEXT,
    "StoragePath"     TEXT NOT NULL,
    "Status"          TEXT NOT NULL,
    "Error"           TEXT,
    "CreatedUtc"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS nc_chunks (
    "Id"              TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "DocumentId"      TEXT NOT NULL REFERENCES nc_documents("Id"),
    "KnowledgeBaseId" TEXT NOT NULL REFERENCES nc_knowledge_bases("Id"),
    "Text"            TEXT NOT NULL,
    "Embedding"       TEXT NOT NULL DEFAULT '[]'
);

CREATE TABLE IF NOT EXISTS nc_conversations (
    "Id"              TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "KnowledgeBaseId" TEXT,
    "Title"           TEXT NOT NULL DEFAULT '',
    "CreatedUtc"      TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    "UserId"          TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000'
);

CREATE TABLE IF NOT EXISTS nc_messages (
    "Id"             TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "ConversationId" TEXT NOT NULL REFERENCES nc_conversations("Id"),
    "Role"           TEXT NOT NULL,
    "Text"           TEXT NOT NULL,
    "CitationsJson"  TEXT,
    "CreatedUtc"     TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS nc_routing_feedback (
    "Id"            TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "QueryText"     TEXT NOT NULL,
    "ChosenTarget"  TEXT NOT NULL,
    "Accepted"      INTEGER NOT NULL,
    "CreatedUtc"    TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS nc_audit_entries (
    "Id"         TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"     TEXT,
    "Path"       TEXT NOT NULL,
    "Method"     TEXT NOT NULL,
    "StatusCode" INTEGER NOT NULL,
    "Ip"         TEXT,
    "Timestamp"  TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

CREATE TABLE IF NOT EXISTS nc_query_logs (
    "Id"                   TEXT NOT NULL PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    "UserId"               TEXT NOT NULL,
    "ConversationId"       TEXT NOT NULL,
    "Query"                TEXT NOT NULL,
    "KnowledgeBaseId"      TEXT,
    "RetrievedChunkIdsJson" TEXT,
    "CitedChunkIdsJson"    TEXT,
    "ModelTarget"          TEXT NOT NULL,
    "UserRating"           INTEGER,
    "CreatedUtc"           TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

-- ---------------------------------------------------------------------------
-- Journalism (from infra/sql/journalism/01-04 + D1 patterns)
-- ---------------------------------------------------------------------------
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

CREATE TABLE IF NOT EXISTS journalism_article_upvotes (
    article_id TEXT NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    user_id TEXT NOT NULL,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
    PRIMARY KEY (article_id, user_id)
);

CREATE TABLE IF NOT EXISTS journalism_article_comments (
    id TEXT PRIMARY KEY DEFAULT (lower(hex(randomblob(16)))),
    article_id TEXT NOT NULL REFERENCES journalism_articles(id) ON DELETE CASCADE,
    author_user_id TEXT NOT NULL,
    author_display_name TEXT NOT NULL DEFAULT 'Anonymous',
    body TEXT NOT NULL CHECK (length(body) BETWEEN 1 AND 2000),
    is_bot INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
);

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

-- ---------------------------------------------------------------------------
-- Indexes
-- ---------------------------------------------------------------------------
CREATE INDEX IF NOT EXISTS "IX_AssistantConversations_UserId" ON assistant_conversations("UserId");
CREATE INDEX IF NOT EXISTS "IX_AssistantMessages_ConversationId" ON assistant_messages("ConversationId");
CREATE INDEX IF NOT EXISTS "IX_AssistantFeedback_MessageId" ON assistant_feedback("MessageId");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_agency_extensions_key" ON agency_extensions("Key");
CREATE INDEX IF NOT EXISTS "IX_agency_extensions_enabled_key" ON agency_extensions("IsEnabled","Key");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_user_identity_profiles_userid" ON user_identity_profiles("UserId");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_system_identity_records_key" ON system_identity_records("Key");
CREATE INDEX IF NOT EXISTS "IX_media_agent_sessions_sessionref" ON media_agent_sessions("SessionRef");
CREATE INDEX IF NOT EXISTS "IX_media_agent_sessions_user_status_created" ON media_agent_sessions("UserId","Status","CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_media_agent_turns_session_index" ON media_agent_turns("SessionId","TurnIndex");
CREATE INDEX IF NOT EXISTS "IX_karaoke_tracks_title" ON karaoke_tracks("Title");
CREATE INDEX IF NOT EXISTS "IX_karaoke_song_files_owner_public" ON karaoke_song_files("OwnerUserId","IsPublic","CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_live_stream_sessions_owner_live" ON live_stream_sessions("OwnerUserId","IsLive","UpdatedAt");
CREATE INDEX IF NOT EXISTS "IX_agent_chat_sessions_user_agent" ON agent_chat_sessions("UserId","AgentId","UpdatedAt");
CREATE INDEX IF NOT EXISTS "IX_agent_chat_messages_session" ON agent_chat_messages("SessionId","IsSummarized","CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_agent_user_memories_user_agent" ON agent_user_memories("UserId","AgentId");
CREATE INDEX IF NOT EXISTS "IX_agent_knowledge_chunks_user_agent" ON agent_knowledge_chunks("UserId","AgentId");
CREATE INDEX IF NOT EXISTS "IX_nc_chunks_DocumentId" ON nc_chunks("DocumentId");
CREATE INDEX IF NOT EXISTS "IX_nc_chunks_KnowledgeBaseId" ON nc_chunks("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_conversations_KnowledgeBaseId" ON nc_conversations("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_conversations_UserId" ON nc_conversations("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_documents_KnowledgeBaseId" ON nc_documents("KnowledgeBaseId");
CREATE INDEX IF NOT EXISTS "IX_nc_knowledge_bases_UserId" ON nc_knowledge_bases("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_messages_ConversationId_CreatedUtc" ON nc_messages("ConversationId","CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_routing_feedback_ChosenTarget" ON nc_routing_feedback("ChosenTarget","Accepted");
CREATE INDEX IF NOT EXISTS "IX_nc_routing_feedback_CreatedUtc" ON nc_routing_feedback("CreatedUtc");
CREATE INDEX IF NOT EXISTS "IX_nc_audit_entries_Timestamp" ON nc_audit_entries("Timestamp");
CREATE INDEX IF NOT EXISTS "IX_nc_audit_entries_UserId" ON nc_audit_entries("UserId");
CREATE INDEX IF NOT EXISTS "IX_nc_query_logs_ConversationId" ON nc_query_logs("ConversationId");
CREATE INDEX IF NOT EXISTS "IX_nc_query_logs_UserId_CreatedUtc" ON nc_query_logs("UserId","CreatedUtc");
CREATE INDEX IF NOT EXISTS idx_media_submissions_decision ON journalism_media_submissions(decision,created_at);
CREATE INDEX IF NOT EXISTS idx_articles_zip_published ON journalism_articles(zip_code,published_at);
CREATE INDEX IF NOT EXISTS idx_articles_national_published ON journalism_articles(published_at);
CREATE INDEX IF NOT EXISTS idx_articles_promoted ON journalism_articles(promoted_to_main_feed,upvotes);
CREATE INDEX IF NOT EXISTS idx_articles_promoted_at ON journalism_articles(promoted_at) WHERE promoted_to_main_feed = 1;
CREATE INDEX IF NOT EXISTS idx_articles_is_bot ON journalism_articles(is_bot,published_at) WHERE is_bot = 1;
CREATE INDEX IF NOT EXISTS idx_article_audit_article_id ON journalism_article_audit_logs(article_id);
CREATE INDEX IF NOT EXISTS idx_article_upvotes_user ON journalism_article_upvotes(user_id);
CREATE INDEX IF NOT EXISTS idx_comments_article_created ON journalism_article_comments(article_id,created_at);
CREATE INDEX IF NOT EXISTS idx_comments_author ON journalism_article_comments(author_user_id);

-- ---------------------------------------------------------------------------
-- Seed data: agency extensions + system identity records
-- ---------------------------------------------------------------------------
INSERT INTO agency_extensions ("Key","DisplayName","BaseUrl","RouterPath","SchemaPath","IsEnabled","IsAgencyExtension","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'wiseravenshare','Wiseravenshare','https://wiseravenshare.com','/agent/router/execute','/agent/tools/schema',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key"='wiseravenshare');

INSERT INTO agency_extensions ("Key","DisplayName","BaseUrl","RouterPath","SchemaPath","MetadataJson","IsEnabled","IsAgencyExtension","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'wiseravenshare-podcast','Wiseravenshare Podcast','https://wiseravenshare.com','/agent/podcast/execute','/agent/podcast/schemas','{"platform":"podcast"}',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key"='wiseravenshare-podcast');

INSERT INTO agency_extensions ("Key","DisplayName","BaseUrl","RouterPath","SchemaPath","MetadataJson","IsEnabled","IsAgencyExtension","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'wiseravenshare-karaoke','Wiseravenshare Karaoke','https://wiseravenshare.com','/agent/karaoke/execute','/agent/karaoke/schemas','{"platform":"karaoke"}',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key"='wiseravenshare-karaoke');

INSERT INTO agency_extensions ("Key","DisplayName","BaseUrl","RouterPath","SchemaPath","MetadataJson","IsEnabled","IsAgencyExtension","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'wiseravenshare-golive','Wiseravenshare Go Live','https://wiseravenshare.com','/agent/golive/execute','/agent/golive/schemas','{"platform":"golive"}',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key"='wiseravenshare-golive');

INSERT INTO agency_extensions ("Key","DisplayName","BaseUrl","RouterPath","SchemaPath","MetadataJson","IsEnabled","IsAgencyExtension","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'voterallianceus','VoterAlliance US','https://voterallianceus.com','/agent/router/execute','/agent/tools/schema','{"platform":"civic"}',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key"='voterallianceus');

INSERT INTO agency_extensions ("Key","DisplayName","BaseUrl","RouterPath","SchemaPath","MetadataJson","IsEnabled","IsAgencyExtension","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'wiseravenstream','Wiseravenstream','https://wiseravenstream.com','/agent/router/execute','/agent/tools/schema','{"platform":"stream"}',1,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key"='wiseravenstream');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'creator.primary_name','Arnold Spence','Primary creator identity.',1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='creator.primary_name');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'creator.role','Creator','Role label for the creator identity.',1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='creator.role');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'integration.wiseravenshare.base_url','https://wiseravenshare.com','Base URL for Wiseravenshare API calls.',0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='integration.wiseravenshare.base_url');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'integration.wiseravenshare.platforms','podcast,karaoke,golive','Platforms on Wiseravenshare.',0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='integration.wiseravenshare.platforms');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'integration.voterallianceus.base_url','https://voterallianceus.com','Base URL for VoterAlliance US.',0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='integration.voterallianceus.base_url');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'agent.max_tools_per_turn','5','Max tool calls per turn.',0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='agent.max_tools_per_turn');

INSERT INTO system_identity_records ("Key","Value","Description","IsLocked","CreatedAt","UpdatedAt","IsDeleted")
SELECT 'agent.max_history_messages','24','Context window size.',0,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP,0
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key"='agent.max_history_messages');
