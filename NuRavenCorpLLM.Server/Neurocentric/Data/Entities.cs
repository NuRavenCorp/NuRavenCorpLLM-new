using Pgvector;

namespace NeurocentricAI.Api.Data;

public sealed class KnowledgeBase
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class Conversation
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid? KnowledgeBaseId { get; set; }
    public string Title { get; set; } = "New chat";
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class Message
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public string? CitationsJson { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class Document
{
    public Guid Id { get; set; }
    public Guid KnowledgeBaseId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string? ContentType { get; set; }
    public string StoragePath { get; set; } = string.Empty;
    public string Status { get; set; } = "pending";
    public string? Error { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class Chunk
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public Guid KnowledgeBaseId { get; set; }
    public string Text { get; set; } = string.Empty;
    public Vector Embedding { get; set; } = null!;
}

public sealed class RoutingFeedback
{
    public Guid Id { get; set; }
    public string QueryText { get; set; } = string.Empty;
    public string ChosenTarget { get; set; } = string.Empty;
    public bool Accepted { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
