using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;
using System.Security.Claims;

namespace NeurocentricAI.Api.Data;

public sealed class AppDbContext(
    DbContextOptions<AppDbContext> options,
    IHttpContextAccessor httpContextAccessor) : DbContext(options)
{
    private Guid? CurrentUserId
    {
        get
        {
            var user = httpContextAccessor.HttpContext?.User;
            if (user?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var raw = user.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(raw, out var value) ? value : null;
        }
    }

    public DbSet<KnowledgeBase> KnowledgeBases => Set<KnowledgeBase>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Document> Documents => Set<Document>();
    public DbSet<Chunk> Chunks => Set<Chunk>();
    public DbSet<RoutingFeedback> RoutingFeedback => Set<RoutingFeedback>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<QueryLog> QueryLogs => Set<QueryLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        builder.HasPostgresExtension("vector");

        builder.Entity<KnowledgeBase>(entity =>
        {
            entity.ToTable("nc_knowledge_bases");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Name).HasMaxLength(200);
            entity.HasIndex(x => x.UserId);
            entity.HasQueryFilter(x => CurrentUserId == null || x.UserId == CurrentUserId);
        });

        builder.Entity<Conversation>(entity =>
        {
            entity.ToTable("nc_conversations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Title).HasMaxLength(200);
            entity.HasIndex(x => x.UserId);
            entity.HasIndex(x => x.KnowledgeBaseId);
            entity.HasQueryFilter(x => CurrentUserId == null || x.UserId == CurrentUserId);
        });

        builder.Entity<Message>(entity =>
        {
            entity.ToTable("nc_messages");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Role).HasMaxLength(16);
            entity.Property(x => x.CitationsJson).HasColumnType("text");
            entity.HasIndex(x => new { x.ConversationId, x.CreatedUtc });
        });

        builder.Entity<Document>(entity =>
        {
            entity.ToTable("nc_documents");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.FileName).HasMaxLength(260);
            entity.Property(x => x.Status).HasMaxLength(32);
            entity.Property(x => x.StoragePath).HasMaxLength(1200);
            entity.HasIndex(x => x.KnowledgeBaseId);
        });

        builder.Entity<Chunk>(entity =>
        {
            entity.ToTable("nc_chunks");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Embedding).HasColumnType("vector(768)");
            entity.HasIndex(x => x.DocumentId);
            entity.HasIndex(x => x.KnowledgeBaseId);
        });

        builder.Entity<RoutingFeedback>(entity =>
        {
            entity.ToTable("nc_routing_feedback");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.QueryText).HasColumnType("text");
            entity.Property(x => x.ChosenTarget).HasMaxLength(64);
            entity.HasIndex(x => x.CreatedUtc);
            entity.HasIndex(x => new { x.ChosenTarget, x.Accepted });
        });

        builder.Entity<AuditEntry>(entity =>
        {
            entity.ToTable("nc_audit_entries");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Path).HasMaxLength(500);
            entity.Property(x => x.Method).HasMaxLength(10);
            entity.Property(x => x.Ip).HasMaxLength(64);
            entity.HasIndex(x => x.UserId);
            entity.HasIndex(x => x.Timestamp);
        });

        builder.Entity<QueryLog>(entity =>
        {
            entity.ToTable("nc_query_logs");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Query).HasColumnType("text");
            entity.Property(x => x.RetrievedChunkIdsJson).HasColumnType("text");
            entity.Property(x => x.CitedChunkIdsJson).HasColumnType("text");
            entity.Property(x => x.ModelTarget).HasMaxLength(64);
            entity.HasIndex(x => new { x.UserId, x.CreatedUtc });
            entity.HasIndex(x => x.ConversationId);
        });
    }
}
