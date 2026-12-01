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

public sealed class AuditEntry
{
    public Guid Id { get; set; }
    public Guid? UserId { get; set; }
    public string Path { get; set; } = string.Empty;
    public string Method { get; set; } = string.Empty;
    public int StatusCode { get; set; }
    public string? Ip { get; set; }
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// One row per chat request. Used for offline nDCG / citation-accuracy evaluation.
/// </summary>
public sealed class QueryLog
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public Guid ConversationId { get; set; }
    public string Query { get; set; } = string.Empty;
    public Guid? KnowledgeBaseId { get; set; }
    /// <summary>JSON array of ChunkId strings, in retrieval rank order.</summary>
    public string? RetrievedChunkIdsJson { get; set; }
    /// <summary>JSON array of ChunkId strings that appeared in the assistant's citations.</summary>
    public string? CitedChunkIdsJson { get; set; }
    public string ModelTarget { get; set; } = string.Empty;
    /// <summary>1 = thumbs-up, -1 = thumbs-down, null = no feedback yet.</summary>
    public int? UserRating { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}
