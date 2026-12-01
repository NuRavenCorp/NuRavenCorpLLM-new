using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Entities.Ai;
using NuRavenCorpLLM.Entities.Craft;

namespace NuRavenCorpLLM.Infrastructure.Data;

public class ApplicationDbContext : DbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    public DbSet<User> Users => Set<User>();
    public DbSet<AgencyExtension> AgencyExtensions => Set<AgencyExtension>();
    public DbSet<UserIdentityProfile> UserIdentityProfiles => Set<UserIdentityProfile>();
    public DbSet<SystemIdentityRecord> SystemIdentityRecords => Set<SystemIdentityRecord>();
    public DbSet<AssistantConversation> AssistantConversations => Set<AssistantConversation>();
    public DbSet<AssistantMessage> AssistantMessages => Set<AssistantMessage>();
    public DbSet<AssistantFeedback> AssistantFeedback => Set<AssistantFeedback>();
    public DbSet<AssistantKnowledge> AssistantKnowledge => Set<AssistantKnowledge>();
    public DbSet<AssistantLearningSample> AssistantLearningSamples => Set<AssistantLearningSample>();
    public DbSet<AssistantPreferenceSample> AssistantPreferenceSamples => Set<AssistantPreferenceSample>();
    public DbSet<MediaAgentSession> MediaAgentSessions => Set<MediaAgentSession>();
    public DbSet<MediaAgentTurn> MediaAgentTurns => Set<MediaAgentTurn>();
    public DbSet<KaraokeTrack> KaraokeTracks => Set<KaraokeTrack>();
    public DbSet<KaraokeSongFile> KaraokeSongFiles => Set<KaraokeSongFile>();
    public DbSet<LiveStreamSession> LiveStreamSessions => Set<LiveStreamSession>();
    public DbSet<PodcastSessionMember> PodcastSessionMembers => Set<PodcastSessionMember>();
    public DbSet<PodcastWriterAiScriptSession> PodcastWriterAiScriptSessions => Set<PodcastWriterAiScriptSession>();
    public DbSet<AgentChatMessage> AgentChatMessages => Set<AgentChatMessage>();
    public DbSet<AgentSessionSummary> AgentSessionSummaries => Set<AgentSessionSummary>();
    public DbSet<AgentUserMemory> AgentUserMemories => Set<AgentUserMemory>();
    public DbSet<AgentChatSession> AgentChatSessions => Set<AgentChatSession>();
    public DbSet<AgentKnowledgeChunk> AgentKnowledgeChunks => Set<AgentKnowledgeChunk>();

    public DbSet<DataQuery> DataQueries => Set<DataQuery>();
    public DbSet<DataQueryTemplate> DataQueryTemplates => Set<DataQueryTemplate>();
    public DbSet<DataSourceRegistry> DataSourceRegistries => Set<DataSourceRegistry>();

    public DbSet<CraftDomain> CraftDomains => Set<CraftDomain>();
    public DbSet<CraftSkill> CraftSkills => Set<CraftSkill>();
    public DbSet<CraftPrinciple> CraftPrinciples => Set<CraftPrinciple>();
    public DbSet<CraftObservation> CraftObservations => Set<CraftObservation>();
    public DbSet<CraftSource> CraftSources => Set<CraftSource>();
    public DbSet<CraftInsight> CraftInsights => Set<CraftInsight>();
    public DbSet<CraftLesson> CraftLessons => Set<CraftLesson>();
    public DbSet<CraftLessonCompletion> CraftLessonCompletions => Set<CraftLessonCompletion>();
    public DbSet<CraftMaster> CraftMasters => Set<CraftMaster>();
    public DbSet<CraftCoachingSession> CraftCoachingSessions => Set<CraftCoachingSession>();
    public DbSet<CraftCoachingSuggestion> CraftCoachingSuggestions => Set<CraftCoachingSuggestion>();
    public DbSet<UserCraftProfile> UserCraftProfiles => Set<UserCraftProfile>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Keep EF model aligned with existing assistant tables created by migration.
        modelBuilder.Entity<AssistantConversation>().ToTable("assistant_conversations");
        modelBuilder.Entity<AssistantMessage>().ToTable("assistant_messages");
        modelBuilder.Entity<AssistantKnowledge>(entity =>
        {
            entity.ToTable("assistant_knowledge");
            entity.Property(x => x.Embedding).HasColumnName("embedding");
        });
        modelBuilder.Entity<AssistantLearningSample>().ToTable("assistant_learning_samples");
        modelBuilder.Entity<AssistantPreferenceSample>().ToTable("assistant_preference_samples");
        modelBuilder.Entity<AssistantFeedback>(entity =>
        {
            entity.ToTable("assistant_feedback");
            entity.Property(x => x.IsProcessed).HasColumnName("IsUsedInTraining");
        });
        modelBuilder.Entity<AgencyExtension>().ToTable("agency_extensions");
        modelBuilder.Entity<UserIdentityProfile>().ToTable("user_identity_profiles");
        modelBuilder.Entity<SystemIdentityRecord>().ToTable("system_identity_records");
        modelBuilder.Entity<MediaAgentSession>(entity =>
        {
            entity.ToTable("media_agent_sessions");
            entity.HasIndex(x => x.SessionRef).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.ExternalSessionRef, x.ExtensionKey })
                  .HasFilter("\"ExternalSessionRef\" IS NOT NULL");
        });
        modelBuilder.Entity<MediaAgentTurn>(entity =>
        {
            entity.ToTable("media_agent_turns");
            entity.HasIndex(x => new { x.SessionId, x.TurnIndex });
            entity.HasOne(x => x.Session)
                  .WithMany(x => x.Turns)
                  .HasForeignKey(x => x.SessionId)
                  .OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<KaraokeTrack>(entity =>
        {
            entity.ToTable("karaoke_tracks");
            entity.HasIndex(x => x.Title);
            entity.HasIndex(x => x.Artist);
        });
        modelBuilder.Entity<KaraokeSongFile>(entity =>
        {
            entity.ToTable("karaoke_song_files");
            entity.HasIndex(x => new { x.OwnerUserId, x.IsPublic, x.CreatedAt });
            entity.HasIndex(x => x.Title);
        });
        modelBuilder.Entity<LiveStreamSession>(entity =>
        {
            entity.ToTable("live_stream_sessions");
            entity.HasIndex(x => new { x.OwnerUserId, x.IsLive, x.UpdatedAt });
        });
        modelBuilder.Entity<PodcastSessionMember>(entity =>
        {
            entity.ToTable("podcast_session_members");
            entity.HasIndex(x => new { x.OwnerUserId, x.SessionRef, x.Role, x.CreatedAt });
            entity.HasIndex(x => new { x.OwnerUserId, x.SessionRef, x.DisplayName }).IsUnique();
        });
        modelBuilder.Entity<PodcastWriterAiScriptSession>(entity =>
        {
            entity.ToTable("podcast_writer_ai_script_sessions");
            entity.HasIndex(x => new { x.OwnerUserId, x.SessionRef, x.Status, x.CreatedAt });
            entity.HasIndex(x => new { x.OwnerUserId, x.NextDeliveryAt });
        });
        modelBuilder.Entity<AgentChatMessage>(entity =>
        {
            entity.ToTable("agent_chat_messages");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.SessionId, x.IsSummarized, x.CreatedAt });
            entity.HasIndex(x => new { x.UserId, x.AgentId, x.CreatedAt });
            entity.Property(x => x.Role).HasMaxLength(24);
            entity.Property(x => x.AgentId).HasMaxLength(120);
        });
        modelBuilder.Entity<AgentSessionSummary>(entity =>
        {
            entity.ToTable("agent_session_summaries");
            entity.HasKey(x => x.SessionId);
        });
        modelBuilder.Entity<AgentUserMemory>(entity =>
        {
            entity.ToTable("agent_user_memories");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.UserId, x.AgentId });
            entity.Property(x => x.AgentId).HasMaxLength(120);
            entity.Property(x => x.Category).HasMaxLength(48);
            entity.Property(x => x.Embedding).HasColumnName("Embedding");
        });
        modelBuilder.Entity<AgentChatSession>(entity =>
        {
            entity.ToTable("agent_chat_sessions");
            entity.HasKey(x => x.SessionId);
            entity.HasIndex(x => new { x.UserId, x.AgentId, x.UpdatedAt });
            entity.Property(x => x.AgentId).HasMaxLength(120);
            entity.Property(x => x.Title).HasMaxLength(160);
        });
        modelBuilder.Entity<AgentKnowledgeChunk>(entity =>
        {
            entity.ToTable("agent_knowledge_chunks");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.UserId, x.AgentId });
            entity.HasIndex(x => new { x.UserId, x.FileName });
            entity.Property(x => x.AgentId).HasMaxLength(120);
            entity.Property(x => x.FileName).HasMaxLength(260);
            entity.Property(x => x.Embedding).HasColumnName("Embedding");
        });
    }
}