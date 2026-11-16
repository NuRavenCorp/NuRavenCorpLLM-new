using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace NuRavenCorpLLM.Entities;

public enum MediaAgentPlatform { Podcast = 0, Karaoke = 1, GoLive = 2 }
public enum MediaAgentSessionStatus { Active = 0, Ended = 1, Error = 2 }

public class MediaAgentSession : BaseEntity
{
    [MaxLength(80)]
    public string SessionRef { get; set; } = string.Empty;    // nanoid, human-readable

    public MediaAgentPlatform Platform { get; set; }
    public Guid UserId { get; set; }

    [MaxLength(200)]
    public string? ExternalSessionRef { get; set; }           // Wiseravenshare session ID

    [MaxLength(80)]
    public string ExtensionKey { get; set; } = "wiseravenshare";

    public MediaAgentSessionStatus Status { get; set; } = MediaAgentSessionStatus.Active;
    public int TurnCount { get; set; }

    // Serialised sliding context window (JSON array of {Role, Content})
    public string HistoryJson { get; set; } = "[]";

    public DateTime? EndedAt { get; set; }

    public virtual ICollection<MediaAgentTurn> Turns { get; set; } = new List<MediaAgentTurn>();
}

public class MediaAgentTurn : BaseEntity
{
    public Guid SessionId { get; set; }
    public virtual MediaAgentSession Session { get; set; } = null!;

    public int TurnIndex { get; set; }

    public string UserInput { get; set; } = string.Empty;
    public string? AssistantText { get; set; }

    // JSON arrays of tool calls and results
    public JsonDocument? ToolCallsJson { get; set; }
    public JsonDocument? ToolResultsJson { get; set; }

    public bool HasError { get; set; }

    [MaxLength(2000)]
    public string? ErrorMessage { get; set; }

    public int LatencyMs { get; set; }
}
