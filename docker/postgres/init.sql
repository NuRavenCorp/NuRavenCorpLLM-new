-- =============================================================================
-- NuRavenCorpLLM - PostgreSQL initialisation script
-- Runs once on first container start (docker-entrypoint-initdb.d).
-- All statements are idempotent so re-runs are safe.
-- =============================================================================

-- ---------------------------------------------------------------------------
-- Extensions
-- ---------------------------------------------------------------------------
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";
CREATE EXTENSION IF NOT EXISTS vector;          -- pgvector (requires pgvector/pgvector image)

-- ---------------------------------------------------------------------------
-- Core / Users
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS "Users" (
    "Id"          uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "DisplayName" text                     NOT NULL,
    "Email"       text,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone,
    CONSTRAINT "PK_Users" PRIMARY KEY ("Id")
);

-- ---------------------------------------------------------------------------
-- Craft domain hierarchy
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS "CraftDomains" (
    "Id"          uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "Key"         character varying(100)   NOT NULL,
    "Name"        character varying(200)   NOT NULL,
    "Description" character varying(2000),
    "IconEmoji"   character varying(100),
    "SortOrder"   integer                  NOT NULL DEFAULT 0,
    "IsActive"    boolean                  NOT NULL DEFAULT true,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone,
    CONSTRAINT "PK_CraftDomains" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS "CraftSkills" (
    "Id"                uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "CraftDomainId"     uuid                     NOT NULL,
    "Key"               character varying(100)   NOT NULL,
    "Name"              character varying(200)   NOT NULL,
    "Description"       character varying(2000),
    "Difficulty"        integer                  NOT NULL DEFAULT 0,
    "MeasurementSignal" text,
    "Weight"            integer                  NOT NULL DEFAULT 0,
    "ParentSkillId"     uuid,
    "CreatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"         boolean                  NOT NULL DEFAULT false,
    "DeletedAt"         timestamp with time zone,
    CONSTRAINT "PK_CraftSkills"               PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftSkills_CraftDomains"  FOREIGN KEY ("CraftDomainId") REFERENCES "CraftDomains" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_CraftSkills_ParentSkill"   FOREIGN KEY ("ParentSkillId")  REFERENCES "CraftSkills"  ("Id")
);

CREATE TABLE IF NOT EXISTS "CraftPrinciples" (
    "Id"             uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "CraftDomainId"  uuid                     NOT NULL,
    "SkillId"        uuid,
    "Title"          character varying(300)   NOT NULL,
    "Body"           text                     NOT NULL,
    "Example"        text,
    "CounterExample" text,
    "Author"         character varying(100),
    "SourceUrl"      character varying(500),
    "Kind"           integer                  NOT NULL DEFAULT 0,
    "Importance"     integer                  NOT NULL DEFAULT 0,
    "Tags"           jsonb,
    "Embedding"      vector(1536),
    "CreatedAt"      timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"      timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"      boolean                  NOT NULL DEFAULT false,
    "DeletedAt"      timestamp with time zone,
    CONSTRAINT "PK_CraftPrinciples"              PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftPrinciples_CraftDomains" FOREIGN KEY ("CraftDomainId") REFERENCES "CraftDomains" ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "CraftSources" (
    "Id"            uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "CraftDomainId" uuid                     NOT NULL,
    "Title"         character varying(500)   NOT NULL,
    "Author"        character varying(200),
    "Kind"          integer                  NOT NULL DEFAULT 0,
    "Status"        integer                  NOT NULL DEFAULT 0,
    "Url"           character varying(2000),
    "RawContent"    text,
    "ContentLength" integer                  NOT NULL DEFAULT 0,
    "IngestedAt"    timestamp with time zone,
    "ErrorMessage"  text,
    "Metadata"      jsonb,
    "CreatedAt"     timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"     timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"     boolean                  NOT NULL DEFAULT false,
    "DeletedAt"     timestamp with time zone,
    CONSTRAINT "PK_CraftSources"             PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftSources_CraftDomains" FOREIGN KEY ("CraftDomainId") REFERENCES "CraftDomains" ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "CraftInsights" (
    "Id"               uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "SourceId"         uuid                     NOT NULL,
    "Title"            character varying(300)   NOT NULL,
    "Content"          text                     NOT NULL,
    "Quote"            text,
    "PageOrTimestamp"  integer,
    "Embedding"        vector(1536),
    "Quality"          integer                  NOT NULL DEFAULT 0,
    "CreatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"        boolean                  NOT NULL DEFAULT false,
    "DeletedAt"        timestamp with time zone,
    CONSTRAINT "PK_CraftInsights"              PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftInsights_CraftSources" FOREIGN KEY ("SourceId") REFERENCES "CraftSources" ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "CraftLessons" (
    "Id"                   uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "CraftDomainId"        uuid                     NOT NULL,
    "SkillId"              uuid,
    "Title"                character varying(300)   NOT NULL,
    "Summary"              text                     NOT NULL,
    "Content"              text                     NOT NULL,
    "Format"               integer                  NOT NULL DEFAULT 0,
    "Level"                integer                  NOT NULL DEFAULT 0,
    "EstimatedMinutes"     integer                  NOT NULL DEFAULT 0,
    "OrderIndex"           integer                  NOT NULL DEFAULT 0,
    "MasterExamples"       text[],
    "MasterPractitioners"  text[],
    "Evidence"             jsonb,
    "PersonalizedPrompt"   text,
    "Prerequisites"        text[],
    "RelatedSkills"        text[],
    "Embedding"            vector(1536),
    "CreatedAt"            timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"            timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"            boolean                  NOT NULL DEFAULT false,
    "DeletedAt"            timestamp with time zone,
    CONSTRAINT "PK_CraftLessons"               PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftLessons_CraftDomains"  FOREIGN KEY ("CraftDomainId") REFERENCES "CraftDomains" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_CraftLessons_CraftSkills"   FOREIGN KEY ("SkillId")       REFERENCES "CraftSkills"  ("Id")
);

CREATE TABLE IF NOT EXISTS "CraftMasters" (
    "Id"             uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "Name"           character varying(200)   NOT NULL,
    "Domains"        text[],
    "Bio"            character varying(500),
    "SignatureStyle" character varying(2000),
    "NotableWorks"   text[],
    "Techniques"     text[],
    "Analysis"       jsonb,
    "StyleEmbedding" vector(1536),
    "CreatedAt"      timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"      timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"      boolean                  NOT NULL DEFAULT false,
    "DeletedAt"      timestamp with time zone,
    CONSTRAINT "PK_CraftMasters" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS "CraftObservations" (
    "Id"              uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "UserId"          uuid                     NOT NULL,
    "ContentId"       uuid,
    "DomainKey"       character varying(100)   NOT NULL,
    "Type"            integer                  NOT NULL DEFAULT 0,
    "Action"          integer                  NOT NULL DEFAULT 0,
    "SuccessMetric"   numeric,
    "MetricName"      text,
    "Signals"         jsonb,
    "Features"        jsonb,
    "Context"         jsonb,
    "DetectedPattern" text,
    "Embedding"       vector(1536),
    "CreatedAt"       timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"       timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"       boolean                  NOT NULL DEFAULT false,
    "DeletedAt"       timestamp with time zone,
    CONSTRAINT "PK_CraftObservations"         PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftObservations_Users"   FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "UserCraftProfiles" (
    "Id"                uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "UserId"            uuid                     NOT NULL,
    "PrimaryDomain"     character varying(100)   NOT NULL,
    "FocusDomains"      text[],
    "DomainScores"      jsonb,
    "CraftLevel"        integer                  NOT NULL DEFAULT 0,
    "TotalCraftPoints"  integer                  NOT NULL DEFAULT 0,
    "LearningStreakDays" integer                 NOT NULL DEFAULT 0,
    "LastAnalyzedAt"    timestamp with time zone,
    "LastCoachedAt"     timestamp with time zone,
    "CreatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"         boolean                  NOT NULL DEFAULT false,
    "DeletedAt"         timestamp with time zone,
    CONSTRAINT "PK_UserCraftProfiles"       PRIMARY KEY ("Id"),
    CONSTRAINT "FK_UserCraftProfiles_Users" FOREIGN KEY ("UserId") REFERENCES "Users" ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "UserCraftSkillScore" (
    "Id"                  uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "UserId"              uuid                     NOT NULL,
    "SkillId"             uuid                     NOT NULL,
    "Score"               numeric                  NOT NULL DEFAULT 0,
    "SampleSize"          integer                  NOT NULL DEFAULT 0,
    "Confidence"          numeric                  NOT NULL DEFAULT 0,
    "LastUpdated"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "Evidence"            jsonb,
    "UserCraftProfileId"  uuid,
    "CreatedAt"           timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"           timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"           boolean                  NOT NULL DEFAULT false,
    "DeletedAt"           timestamp with time zone,
    CONSTRAINT "PK_UserCraftSkillScore"                  PRIMARY KEY ("Id"),
    CONSTRAINT "FK_UserCraftSkillScore_CraftSkills"      FOREIGN KEY ("SkillId")            REFERENCES "CraftSkills"      ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_UserCraftSkillScore_UserCraftProfiles" FOREIGN KEY ("UserCraftProfileId") REFERENCES "UserCraftProfiles" ("Id"),
    CONSTRAINT "FK_UserCraftSkillScore_Users"            FOREIGN KEY ("UserId")             REFERENCES "Users"            ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "CraftCoachingSessions" (
    "Id"                  uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "UserId"              uuid                     NOT NULL,
    "ContentId"           uuid,
    "DomainKey"           character varying(100)   NOT NULL,
    "Trigger"             integer                  NOT NULL DEFAULT 0,
    "Input"               text                     NOT NULL DEFAULT '',
    "Context"             text,
    "Output"              jsonb,
    "OverallScore"        numeric,
    "Summary"             text,
    "AppliedAt"           timestamp with time zone,
    "AppliedImpact"       numeric,
    "UserCraftProfileId"  uuid,
    "CreatedAt"           timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"           timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"           boolean                  NOT NULL DEFAULT false,
    "DeletedAt"           timestamp with time zone,
    CONSTRAINT "PK_CraftCoachingSessions"                    PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftCoachingSessions_UserCraftProfiles"  FOREIGN KEY ("UserCraftProfileId") REFERENCES "UserCraftProfiles" ("Id"),
    CONSTRAINT "FK_CraftCoachingSessions_Users"              FOREIGN KEY ("UserId")             REFERENCES "Users"            ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "CraftCoachingSuggestions" (
    "Id"               uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "SessionId"        uuid                     NOT NULL,
    "SkillKey"         character varying(100)   NOT NULL,
    "Kind"             integer                  NOT NULL DEFAULT 0,
    "Title"            character varying(300)   NOT NULL,
    "Detail"           text                     NOT NULL DEFAULT '',
    "Example"          text,
    "Priority"         integer                  NOT NULL DEFAULT 0,
    "MasterExamples"   text[],
    "Citations"        text[],
    "Accepted"         boolean                  NOT NULL DEFAULT false,
    "Dismissed"        boolean                  NOT NULL DEFAULT false,
    "CreatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"        boolean                  NOT NULL DEFAULT false,
    "DeletedAt"        timestamp with time zone,
    CONSTRAINT "PK_CraftCoachingSuggestions"                PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftCoachingSuggestions_CoachingSessions" FOREIGN KEY ("SessionId") REFERENCES "CraftCoachingSessions" ("Id") ON DELETE CASCADE
);

CREATE TABLE IF NOT EXISTS "CraftLessonCompletions" (
    "Id"            uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "LessonId"      uuid                     NOT NULL,
    "UserId"        uuid                     NOT NULL,
    "Score"         numeric,
    "Applied"       boolean                  NOT NULL DEFAULT false,
    "AppliedImpact" numeric,
    "CompletedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "CreatedAt"     timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"     timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"     boolean                  NOT NULL DEFAULT false,
    "DeletedAt"     timestamp with time zone,
    CONSTRAINT "PK_CraftLessonCompletions"              PRIMARY KEY ("Id"),
    CONSTRAINT "FK_CraftLessonCompletions_CraftLessons" FOREIGN KEY ("LessonId") REFERENCES "CraftLessons" ("Id") ON DELETE CASCADE
);

-- ---------------------------------------------------------------------------
-- AI data query / registry tables
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS "DataQueries" (
    "Id"           uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "UserId"       uuid                     NOT NULL,
    "ConversationId" uuid,
    "Prompt"       text                     NOT NULL,
    "Intent"       text                     NOT NULL,
    "Sources"      text[],
    "Filters"      jsonb,
    "Result"       jsonb,
    "OutputBlocks" jsonb,
    "LatencyMs"    integer                  NOT NULL DEFAULT 0,
    "TokenUsage"   integer                  NOT NULL DEFAULT 0,
    "RowsReturned" integer                  NOT NULL DEFAULT 0,
    "Status"       integer                  NOT NULL DEFAULT 0,
    "CreatedAt"    timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"    timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"    boolean                  NOT NULL DEFAULT false,
    "DeletedAt"    timestamp with time zone,
    CONSTRAINT "PK_DataQueries" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS "DataQueryTemplates" (
    "Id"          uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "Title"       character varying(200)   NOT NULL,
    "Prompt"      text                     NOT NULL,
    "Description" text,
    "Category"    character varying(50)    NOT NULL,
    "Sources"     text[],
    "SortOrder"   integer                  NOT NULL DEFAULT 0,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone,
    CONSTRAINT "PK_DataQueryTemplates" PRIMARY KEY ("Id")
);

CREATE TABLE IF NOT EXISTS "DataSourceRegistries" (
    "Id"           uuid                     NOT NULL DEFAULT uuid_generate_v4(),
    "Key"          character varying(80)    NOT NULL,
    "Name"         character varying(200)   NOT NULL,
    "Description"  character varying(1000),
    "Category"     character varying(100)   NOT NULL,
    "Capabilities" text[],
    "Metrics"      text[],
    "Dimensions"   text[],
    "SchemaHint"   jsonb,
    "IsEnabled"    boolean                  NOT NULL DEFAULT true,
    "CreatedAt"    timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"    timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"    boolean                  NOT NULL DEFAULT false,
    "DeletedAt"    timestamp with time zone,
    CONSTRAINT "PK_DataSourceRegistries" PRIMARY KEY ("Id")
);

-- ---------------------------------------------------------------------------
-- Assistant tables (lowercase snake_case — mapped explicitly in EF Core
-- OnModelCreating and used by raw SQL in PgVectorStore / EnsureAssistantSchema)
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS assistant_conversations (
    "Id"                      uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "UserId"                  uuid                     NOT NULL,
    "Title"                   character varying(255)   NOT NULL DEFAULT '',
    "Channel"                 integer                  NOT NULL DEFAULT 0,
    "Persona"                 integer                  NOT NULL DEFAULT 0,
    "IsVoiceEnabled"          boolean                  NOT NULL DEFAULT true,
    "IsWebGroundingEnabled"   boolean                  NOT NULL DEFAULT true,
    "IsLearningEnabled"       boolean                  NOT NULL DEFAULT true,
    "VoiceId"                 text,
    "SystemPromptOverride"    text,
    "MessageCount"            integer                  NOT NULL DEFAULT 0,
    "TokenUsage"              integer                  NOT NULL DEFAULT 0,
    "LastMessageAt"           timestamp with time zone NOT NULL DEFAULT NOW(),
    "CreatedAt"               timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"               timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"               boolean                  NOT NULL DEFAULT false,
    "DeletedAt"               timestamp with time zone
);

CREATE TABLE IF NOT EXISTS assistant_messages (
    "Id"               uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "ConversationId"   uuid                     NOT NULL,
    "UserId"           uuid,
    "Role"             integer                  NOT NULL DEFAULT 0,
    "Content"          text                     NOT NULL DEFAULT '',
    "AudioUrl"         text,
    "AudioDurationMs"  integer,
    "Transcript"       text,
    "PromptTokens"     integer                  NOT NULL DEFAULT 0,
    "CompletionTokens" integer                  NOT NULL DEFAULT 0,
    "LatencyMs"        integer                  NOT NULL DEFAULT 0,
    "Citations"        jsonb,
    "ToolCalls"        jsonb,
    "Metadata"         jsonb,
    "Status"           integer                  NOT NULL DEFAULT 1,
    "CreatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"        boolean                  NOT NULL DEFAULT false,
    "DeletedAt"        timestamp with time zone,
    CONSTRAINT "FK_assistant_messages_conv" FOREIGN KEY ("ConversationId")
        REFERENCES assistant_conversations ("Id") ON DELETE CASCADE
);

-- vector(1536) for OpenAI text-embedding-3-small; adjust dimension for other models.
CREATE TABLE IF NOT EXISTS assistant_knowledge (
    "Id"          uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "Title"       character varying(500)   NOT NULL DEFAULT '',
    "Content"     text                     NOT NULL DEFAULT '',
    "ContentHash" text                     NOT NULL DEFAULT '',
    "Source"      character varying(100)   NOT NULL DEFAULT 'wiseravenshare',
    "SourceUrl"   character varying(2000),
    "SourceId"    character varying(500),
    "Category"    character varying(100),
    "Tags"        text[],
    "IsPublic"    boolean                  NOT NULL DEFAULT true,
    "IsApproved"  boolean                  NOT NULL DEFAULT false,
    "ApprovedBy"  uuid,
    "Metadata"    jsonb,
    "TokenCount"  integer                  NOT NULL DEFAULT 0,
    "embedding"   vector(1536),
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone
);

CREATE TABLE IF NOT EXISTS assistant_learning_samples (
    "Id"                 uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "Source"             integer                  NOT NULL DEFAULT 0,
    "Status"             integer                  NOT NULL DEFAULT 0,
    "UserPrompt"         text                     NOT NULL DEFAULT '',
    "AssistantResponse"  text,
    "IdealResponse"      text,
    "Context"            text,
    "Metadata"           jsonb,
    "ContentHash"        text,
    "QualityScore"       real,
    "ConversationId"     uuid,
    "MessageId"          uuid,
    "SourceUserId"       uuid,
    "UsedInTrainingAt"   timestamp with time zone,
    "TrainingBatchId"    text,
    "CreatedAt"          timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"          timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"          boolean                  NOT NULL DEFAULT false,
    "DeletedAt"          timestamp with time zone
);

CREATE TABLE IF NOT EXISTS assistant_preference_samples (
    "Id"                 uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "UserId"             uuid,
    "ConversationId"     uuid,
    "MessageId"          uuid,
    "Prompt"             text                     NOT NULL DEFAULT '',
    "ChosenResponse"     text                     NOT NULL DEFAULT '',
    "RejectedResponse"   text                     NOT NULL DEFAULT '',
    "Source"             character varying(80)    NOT NULL DEFAULT 'feedback',
    "PreferenceStrength" real,
    "IsUsedInTraining"   boolean                  NOT NULL DEFAULT false,
    "UsedInTrainingAt"   timestamp with time zone,
    "TrainingBatchId"    text,
    "CreatedAt"          timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"          timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"          boolean                  NOT NULL DEFAULT false,
    "DeletedAt"          timestamp with time zone
);

CREATE TABLE IF NOT EXISTS assistant_feedback (
    "Id"                uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "MessageId"         uuid                     NOT NULL,
    "UserId"            uuid,
    "Vote"              integer                  NOT NULL DEFAULT 0,
    "Rating"            integer,
    "Comment"           character varying(2000),
    "CorrectedResponse" text,
    -- EF Core maps IsProcessed -> "IsUsedInTraining" (see ApplicationDbContext.OnModelCreating)
    "IsUsedInTraining"  boolean                  NOT NULL DEFAULT false,
    "CreatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"         boolean                  NOT NULL DEFAULT false,
    "DeletedAt"         timestamp with time zone,
    CONSTRAINT "FK_assistant_feedback_messages" FOREIGN KEY ("MessageId")
        REFERENCES assistant_messages ("Id") ON DELETE CASCADE
);

-- ---------------------------------------------------------------------------
-- Agency hub / identity memory tables
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS agency_extensions (
    "Id"                uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "Key"               character varying(80)    NOT NULL,
    "DisplayName"       character varying(120)   NOT NULL DEFAULT '',
    "BaseUrl"           character varying(2000),
    "RouterPath"        character varying(200)   NOT NULL DEFAULT '/agent/router/execute',
    "SchemaPath"        character varying(200)   NOT NULL DEFAULT '/agent/router/schemas',
    "MetadataJson"      character varying(4000),
    "IsEnabled"         boolean                  NOT NULL DEFAULT true,
    "IsAgencyExtension" boolean                  NOT NULL DEFAULT true,
    "LastHealthyAt"     timestamp with time zone,
    "CreatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"         timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"         boolean                  NOT NULL DEFAULT false,
    "DeletedAt"         timestamp with time zone
);

CREATE TABLE IF NOT EXISTS user_identity_profiles (
    "Id"               uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "UserId"           uuid                     NOT NULL,
    "PreferredName"    character varying(120),
    "LegalName"        character varying(120),
    "Alias"            character varying(120),
    "Notes"            character varying(2000),
    "UsePreferredName" boolean                  NOT NULL DEFAULT true,
    "CreatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"        timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"        boolean                  NOT NULL DEFAULT false,
    "DeletedAt"        timestamp with time zone
);

CREATE TABLE IF NOT EXISTS system_identity_records (
    "Id"          uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "Key"         character varying(120)   NOT NULL,
    "Value"       character varying(2000)  NOT NULL DEFAULT '',
    "Description" character varying(500),
    "IsLocked"    boolean                  NOT NULL DEFAULT false,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone
);

-- ---------------------------------------------------------------------------
-- Indexes
-- ---------------------------------------------------------------------------
CREATE INDEX IF NOT EXISTS "IX_AssistantConversations_UserId"      ON assistant_conversations ("UserId");
CREATE INDEX IF NOT EXISTS "IX_AssistantMessages_ConversationId"   ON assistant_messages      ("ConversationId");
CREATE INDEX IF NOT EXISTS "IX_AssistantFeedback_MessageId"        ON assistant_feedback      ("MessageId");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_agency_extensions_key"       ON agency_extensions       ("Key");
CREATE INDEX IF NOT EXISTS "IX_agency_extensions_enabled_key"      ON agency_extensions       ("IsEnabled", "Key");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_user_identity_profiles_userid" ON user_identity_profiles ("UserId");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_system_identity_records_key" ON system_identity_records ("Key");
CREATE INDEX IF NOT EXISTS "IX_assistant_conversations_user_deleted_lastmessage"
    ON assistant_conversations ("UserId", "IsDeleted", "LastMessageAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_messages_conversation_deleted_created"
    ON assistant_messages ("ConversationId", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_messages_conversation_role_deleted_created"
    ON assistant_messages ("ConversationId", "Role", "IsDeleted", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_feedback_training_queue"
    ON assistant_feedback ("IsUsedInTraining", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_learning_samples_status_deleted_created"
    ON assistant_learning_samples ("Status", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_learning_samples_message_deleted_created"
    ON assistant_learning_samples ("MessageId", "IsDeleted", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_preference_samples_training_queue"
    ON assistant_preference_samples ("IsUsedInTraining", "IsDeleted", "CreatedAt");
CREATE INDEX IF NOT EXISTS "IX_assistant_preference_samples_conversation_deleted_created"
    ON assistant_preference_samples ("ConversationId", "IsDeleted", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_assistant_preference_samples_user_deleted_created"
    ON assistant_preference_samples ("UserId", "IsDeleted", "CreatedAt" DESC);

-- ---------------------------------------------------------------------------
-- Media agent session persistence
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS media_agent_sessions (
    "Id"                 uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "SessionRef"         character varying(80)    NOT NULL,
    "Platform"           integer                  NOT NULL DEFAULT 0,
    "UserId"             uuid                     NOT NULL,
    "ExternalSessionRef" character varying(200),
    "ExtensionKey"       character varying(80)    NOT NULL DEFAULT 'wiseravenshare',
    "Status"             integer                  NOT NULL DEFAULT 0,
    "TurnCount"          integer                  NOT NULL DEFAULT 0,
    "HistoryJson"        text                     NOT NULL DEFAULT '[]',
    "EndedAt"            timestamp with time zone,
    "CreatedAt"          timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"          timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"          boolean                  NOT NULL DEFAULT false,
    "DeletedAt"          timestamp with time zone
);

CREATE TABLE IF NOT EXISTS media_agent_turns (
    "Id"              uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "SessionId"       uuid                     NOT NULL,
    "TurnIndex"       integer                  NOT NULL DEFAULT 0,
    "UserInput"       text                     NOT NULL DEFAULT '',
    "AssistantText"   text,
    "ToolCallsJson"   jsonb,
    "ToolResultsJson" jsonb,
    "HasError"        boolean                  NOT NULL DEFAULT false,
    "ErrorMessage"    character varying(2000),
    "LatencyMs"       integer                  NOT NULL DEFAULT 0,
    "CreatedAt"       timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"       timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"       boolean                  NOT NULL DEFAULT false,
    "DeletedAt"       timestamp with time zone,
    CONSTRAINT "FK_media_agent_turns_session" FOREIGN KEY ("SessionId")
        REFERENCES media_agent_sessions ("Id") ON DELETE CASCADE
);

CREATE UNIQUE INDEX IF NOT EXISTS "IX_media_agent_sessions_sessionref"
    ON media_agent_sessions ("SessionRef");
CREATE INDEX IF NOT EXISTS "IX_media_agent_sessions_user_status_created"
    ON media_agent_sessions ("UserId", "Status", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_media_agent_sessions_externalref_extension"
    ON media_agent_sessions ("ExternalSessionRef", "ExtensionKey")
    WHERE "ExternalSessionRef" IS NOT NULL;
CREATE INDEX IF NOT EXISTS "IX_media_agent_turns_session_index"
    ON media_agent_turns ("SessionId", "TurnIndex");

CREATE TABLE IF NOT EXISTS karaoke_tracks (
    "Id"        uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "Title"     character varying(160)   NOT NULL DEFAULT '',
    "Artist"    character varying(160),
    "TrackUrl"  character varying(2000),
    "Source"    character varying(80)    NOT NULL DEFAULT 'karaoke_tracks',
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt" timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted" boolean                  NOT NULL DEFAULT false,
    "DeletedAt" timestamp with time zone
);

CREATE TABLE IF NOT EXISTS karaoke_song_files (
    "Id"          uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "OwnerUserId" uuid                     NOT NULL,
    "Title"       character varying(160)   NOT NULL DEFAULT '',
    "Artist"      character varying(160),
    "FileUrl"     character varying(2000)  NOT NULL DEFAULT '',
    "IsPublic"    boolean                  NOT NULL DEFAULT false,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone
);

CREATE TABLE IF NOT EXISTS live_stream_sessions (
    "Id"          uuid                     PRIMARY KEY DEFAULT uuid_generate_v4(),
    "OwnerUserId" uuid                     NOT NULL,
    "StreamTitle" character varying(160)   NOT NULL DEFAULT '',
    "Scene"       character varying(80)    NOT NULL DEFAULT 'default',
    "IsLive"      boolean                  NOT NULL DEFAULT false,
    "MicMuted"    boolean                  NOT NULL DEFAULT false,
    "CreatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "UpdatedAt"   timestamp with time zone NOT NULL DEFAULT NOW(),
    "IsDeleted"   boolean                  NOT NULL DEFAULT false,
    "DeletedAt"   timestamp with time zone
);

CREATE INDEX IF NOT EXISTS "IX_karaoke_tracks_title" ON karaoke_tracks ("Title");
CREATE INDEX IF NOT EXISTS "IX_karaoke_tracks_artist" ON karaoke_tracks ("Artist");
CREATE INDEX IF NOT EXISTS "IX_karaoke_song_files_owner_public_created"
    ON karaoke_song_files ("OwnerUserId", "IsPublic", "CreatedAt" DESC);
CREATE INDEX IF NOT EXISTS "IX_karaoke_song_files_title"
    ON karaoke_song_files ("Title");
CREATE INDEX IF NOT EXISTS "IX_live_stream_sessions_owner_live_updated"
    ON live_stream_sessions ("OwnerUserId", "IsLive", "UpdatedAt" DESC);

-- Vector similarity indexes (HNSW — fast approximate nearest-neighbour)
CREATE INDEX IF NOT EXISTS "IX_assistant_knowledge_embedding"      ON assistant_knowledge      USING hnsw (embedding vector_cosine_ops);
CREATE INDEX IF NOT EXISTS "IX_CraftPrinciples_Embedding"          ON "CraftPrinciples"        USING hnsw ("Embedding" vector_cosine_ops);
CREATE INDEX IF NOT EXISTS "IX_CraftInsights_Embedding"            ON "CraftInsights"          USING hnsw ("Embedding" vector_cosine_ops);
CREATE INDEX IF NOT EXISTS "IX_CraftLessons_Embedding"             ON "CraftLessons"           USING hnsw ("Embedding" vector_cosine_ops);

CREATE INDEX IF NOT EXISTS "IX_CraftCoachingSessions_UserId"           ON "CraftCoachingSessions"  ("UserId");
CREATE INDEX IF NOT EXISTS "IX_CraftCoachingSessions_UserCraftProfileId" ON "CraftCoachingSessions" ("UserCraftProfileId");
CREATE INDEX IF NOT EXISTS "IX_CraftCoachingSuggestions_SessionId"     ON "CraftCoachingSuggestions" ("SessionId");
CREATE INDEX IF NOT EXISTS "IX_CraftInsights_SourceId"                 ON "CraftInsights"          ("SourceId");
CREATE INDEX IF NOT EXISTS "IX_CraftLessonCompletions_LessonId"        ON "CraftLessonCompletions" ("LessonId");
CREATE INDEX IF NOT EXISTS "IX_CraftLessons_CraftDomainId"             ON "CraftLessons"           ("CraftDomainId");
CREATE INDEX IF NOT EXISTS "IX_CraftLessons_SkillId"                   ON "CraftLessons"           ("SkillId");
CREATE INDEX IF NOT EXISTS "IX_CraftObservations_UserId"               ON "CraftObservations"      ("UserId");
CREATE INDEX IF NOT EXISTS "IX_CraftPrinciples_CraftDomainId"          ON "CraftPrinciples"        ("CraftDomainId");
CREATE INDEX IF NOT EXISTS "IX_CraftSkills_CraftDomainId"              ON "CraftSkills"            ("CraftDomainId");
CREATE INDEX IF NOT EXISTS "IX_CraftSkills_ParentSkillId"              ON "CraftSkills"            ("ParentSkillId");
CREATE INDEX IF NOT EXISTS "IX_CraftSources_CraftDomainId"             ON "CraftSources"           ("CraftDomainId");
CREATE INDEX IF NOT EXISTS "IX_UserCraftProfiles_UserId"               ON "UserCraftProfiles"      ("UserId");
CREATE INDEX IF NOT EXISTS "IX_UserCraftSkillScore_SkillId"            ON "UserCraftSkillScore"    ("SkillId");
CREATE INDEX IF NOT EXISTS "IX_UserCraftSkillScore_UserCraftProfileId" ON "UserCraftSkillScore"    ("UserCraftProfileId");
CREATE INDEX IF NOT EXISTS "IX_UserCraftSkillScore_UserId"             ON "UserCraftSkillScore"    ("UserId");

-- ---------------------------------------------------------------------------
-- Agency defaults
-- ---------------------------------------------------------------------------
INSERT INTO system_identity_records
    ("Key", "Value", "Description", "IsLocked", "CreatedAt", "UpdatedAt", "IsDeleted")
SELECT
    'creator.primary_name',
    'Arnold Spence',
    'Primary creator identity used in highest-priority memory.',
    true,
    NOW(),
    NOW(),
    false
WHERE NOT EXISTS (
    SELECT 1 FROM system_identity_records WHERE "Key" = 'creator.primary_name'
);

INSERT INTO system_identity_records
    ("Key", "Value", "Description", "IsLocked", "CreatedAt", "UpdatedAt", "IsDeleted")
SELECT
    'creator.role',
    'Creator',
    'Role label for the creator identity.',
    true,
    NOW(),
    NOW(),
    false
WHERE NOT EXISTS (
    SELECT 1 FROM system_identity_records WHERE "Key" = 'creator.role'
);

INSERT INTO agency_extensions
    ("Key", "DisplayName", "BaseUrl", "RouterPath", "SchemaPath", "IsEnabled", "IsAgencyExtension", "CreatedAt", "UpdatedAt", "IsDeleted")
SELECT
    'wiseravenshare',
    'Wiseravenshare',
    'https://wiseravenshare.com',
    '/agent/router/execute',
    '/agent/router/schemas',
    true,
    true,
    NOW(),
    NOW(),
    false
WHERE NOT EXISTS (
    SELECT 1 FROM agency_extensions WHERE "Key" = 'wiseravenshare'
);

-- Platform-specific extension registrations
INSERT INTO agency_extensions
    ("Key", "DisplayName", "BaseUrl", "RouterPath", "SchemaPath", "MetadataJson", "IsEnabled", "IsAgencyExtension", "CreatedAt", "UpdatedAt", "IsDeleted")
SELECT k, n, 'https://wiseravenshare.com', r, s, m, true, true, NOW(), NOW(), false
FROM (VALUES
    ('wiseravenshare-podcast', 'Wiseravenshare Podcast', '/agent/podcast/execute', '/agent/podcast/schemas', '{"platform":"podcast","capabilities":["chapter_markers","research_notes","clip_highlights","co_host","audience_qa"]}'),
    ('wiseravenshare-karaoke', 'Wiseravenshare Karaoke', '/agent/karaoke/execute', '/agent/karaoke/schemas', '{"platform":"karaoke","capabilities":["tempo","lyric_speed","queue","vocal_key","audio_effects","scoring"]}'),
    ('wiseravenshare-golive',  'Wiseravenshare Go Live', '/agent/golive/execute',  '/agent/golive/schemas',  '{"platform":"golive","capabilities":["overlays","camera","mute","blur","chat_moderation","audience_summary"]}')
) AS t(k, n, r, s, m)
WHERE NOT EXISTS (SELECT 1 FROM agency_extensions WHERE "Key" = k);

-- Integration + agent configuration identity records
INSERT INTO system_identity_records
    ("Key", "Value", "Description", "IsLocked", "CreatedAt", "UpdatedAt", "IsDeleted")
SELECT k, v, d, false, NOW(), NOW(), false
FROM (VALUES
    ('integration.wiseravenshare.name',     'Wiseravenshare',              'Display name of the primary Wiseravenshare extension.'),
    ('integration.wiseravenshare.base_url',  'https://wiseravenshare.com',  'Base URL for Wiseravenshare API calls.'),
    ('integration.wiseravenshare.platforms', 'podcast,karaoke,golive',      'Comma-separated media platforms enabled on Wiseravenshare.'),
    ('agent.max_tools_per_turn',             '5',                           'Maximum tool calls the media agent may make in one turn.'),
    ('agent.max_history_messages',           '24',                          'Sliding context window size for media agent sessions.')
) AS t(k, v, d)
WHERE NOT EXISTS (SELECT 1 FROM system_identity_records WHERE "Key" = k);
