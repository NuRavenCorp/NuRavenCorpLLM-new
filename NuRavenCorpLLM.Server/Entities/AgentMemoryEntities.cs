namespace NuRavenCorpLLM.Entities;

public class AgentChatMessage
{
    public Guid Id { get; set; }
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public string AgentId { get; set; } = "default";
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
    public bool IsSummarized { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class AgentSessionSummary
{
    public Guid SessionId { get; set; }
    public string SummaryText { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class AgentUserMemory
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string? AgentId { get; set; }
    public string Fact { get; set; } = string.Empty;
    public string Category { get; set; } = "general";
    public float[] Embedding { get; set; } = Array.Empty<float>();
    public bool IsPinned { get; set; }
    public int AccessCount { get; set; } = 1;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastAccessedAt { get; set; } = DateTime.UtcNow;
}

public class AgentChatSession
{
    public Guid SessionId { get; set; }
    public Guid UserId { get; set; }
    public string AgentId { get; set; } = "default";
    public string Title { get; set; } = "New Conversation";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class AgentKnowledgeChunk
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string? AgentId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public int ChunkIndex { get; set; }
    public string Content { get; set; } = string.Empty;
    public float[] Embedding { get; set; } = Array.Empty<float>();
    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}
