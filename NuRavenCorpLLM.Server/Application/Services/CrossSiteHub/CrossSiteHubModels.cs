// Application/Services/CrossSiteHub/CrossSiteHubModels.cs
namespace NuRavenCorpLLM.Application.Services.CrossSiteHub;

// ── Incoming events from remote sites ─────────────────────────────────────────

/// <summary>
/// Envelope sent by any registered Cloudflare site to NuRavenCorpLLM.
/// Each site authenticates with its cross-app API key in the Authorization header.
/// </summary>
public sealed record CrossSiteEvent(
    string SourceSite,
    string EventType,
    string PayloadJson,
    string? CorrelationId = null);

/// <summary>Known event types. Expand as each site's capabilities grow.</summary>
public static class CrossSiteEventTypes
{
    // Journalism (WiseRavenShare)
    public const string ArticlePublished   = "journalism.article.published";
    public const string ArticleUpvoted     = "journalism.article.upvoted";
    public const string ModerationRequired = "journalism.moderation.required";

    // Streaming (WiseRavenStream)
    public const string StreamStarted  = "stream.session.started";
    public const string StreamEnded    = "stream.session.ended";
    public const string StreamClip     = "stream.clip.created";

    // Civic (VoterAlliance US)
    public const string VoterRegistered = "civic.voter.registered";
    public const string ElectionAlert   = "civic.election.alert";

    // AI / NeuRaven
    public const string AgentToolCall   = "ai.agent.tool_call";
    public const string ChatCompleted   = "ai.chat.completed";

    // Credential management
    public const string AdminProvisioned = "pea.admin.provisioned";
    public const string PasswordRotated  = "pea.password.rotated";
}

// ── Hub responses ──────────────────────────────────────────────────────────────

public sealed record EventAck(
    string EventId,
    string Status,
    DateTime ReceivedAt);

public sealed record SiteStatus(
    string SiteKey,
    string DisplayName,
    string BaseUrl,
    bool IsActive,
    DateTime? LastSeenAt,
    IReadOnlyList<string> Capabilities);

public sealed record HubHealthResponse(
    bool Ok,
    string HubVersion,
    int RegisteredSites,
    int ActiveSites,
    DateTime CheckedAt);

public sealed record PythonMatrixResult(
    string SiteKey,
    string Operation,
    bool Success,
    int StatusCode,
    string ResponseJson,
    string? Error,
    DateTime ProcessedAt);

// ── Postgres connection descriptor ────────────────────────────────────────────

/// <summary>
/// Describes the shared Postgres connection that NuRavenCorpLLM owns.
/// All Cloudflare sites access Postgres through NuRavenCorpLLM's hub API —
/// they never connect directly to Postgres from the edge.
///
/// When Cloudflare Hyperdrive is configured, the connection string becomes
/// the Hyperdrive proxy URL (connectionString starts with "hyperdrive://").
/// </summary>
public sealed record PostgresConnectionInfo(
    string Host,
    int Port,
    string Database,
    string SslMode,
    bool IsHyperdriveEnabled,
    string? HyperdriveId);
