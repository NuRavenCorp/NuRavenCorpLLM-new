// Application/Services/CrossSiteHub/ICrossSiteHubService.cs
namespace NuRavenCorpLLM.Application.Services.CrossSiteHub;

/// <summary>
/// Central hub that binds all NuRavenCorp Cloudflare sites to the shared
/// PostgreSQL instance running behind NuRavenCorpLLM.
///
/// Architecture:
///   Cloudflare site  ──(HTTPS + API key)──►  NuRavenCorpLLM CrossSiteHub
///                                                    │
///                                             Postgres (DO / Hyperdrive)
///
/// Each site authenticates with a unique cross-app API key stored as
/// a PBKDF2 hash in D1 (cross_site_registrations). NuRavenCorpLLM holds the
/// single Postgres connection pool and acts as the data authority.
///
/// Expansion path:
///   1. Add IEventRouter to fan-out events to multiple downstream handlers.
///   2. Add IReplayBuffer to replay failed events on reconnect.
///   3. Add IHyperdriveClient once Cloudflare Hyperdrive is configured.
///   4. Add per-site Postgres schemas with RLS policies.
/// </summary>
public interface ICrossSiteHubService
{
    // ── Registration & authentication ─────────────────────────────────────────

    /// <summary>
    /// Authenticates an inbound API key against the registered site in D1.
    /// Returns the siteKey on success, null on failure.
    /// </summary>
    Task<string?> AuthenticateSiteAsync(string rawApiKey, CancellationToken ct = default);

    /// <summary>
    /// Returns the status and capabilities of a registered site.
    /// Updates last_seen_at in D1.
    /// </summary>
    Task<SiteStatus?> GetSiteStatusAsync(string siteKey, CancellationToken ct = default);

    /// <summary>
    /// Returns status for all registered sites.
    /// </summary>
    Task<IReadOnlyList<SiteStatus>> GetAllSitesAsync(CancellationToken ct = default);

    // ── Event handling ─────────────────────────────────────────────────────────

    /// <summary>
    /// Receives a cross-site event, persists it to the cross_site_events D1 log,
    /// and dispatches it to the appropriate Postgres handler.
    /// Returns an EventAck with the generated event ID.
    /// </summary>
    Task<EventAck> ReceiveEventAsync(CrossSiteEvent evt, CancellationToken ct = default);

    /// <summary>
    /// Dispatches an event from NuRavenCorpLLM to a remote Cloudflare site.
    /// Used for push notifications (e.g. password rotated, article approved).
    /// Future expansion: queued delivery with retry.
    /// </summary>
    Task<bool> PushEventToSiteAsync(
        string targetSiteKey,
        string eventType,
        object payload,
        CancellationToken ct = default);

    // ── Postgres bridge ────────────────────────────────────────────────────────

    /// <summary>
    /// Returns info about the shared Postgres connection.
    /// Used by admin tooling to verify connectivity.
    /// </summary>
    Task<PostgresConnectionInfo> GetConnectionInfoAsync(CancellationToken ct = default);

    /// <summary>
    /// Executes a parameterized read query against the shared Postgres on behalf
    /// of a registered site. Only SELECT; write operations use specific methods.
    /// Future expansion: per-site row-level security via SET LOCAL app.site_key.
    /// </summary>
    Task<IReadOnlyList<Dictionary<string, object?>>> QueryAsync(
        string siteKey,
        string sql,
        Dictionary<string, object?>? parameters = null,
        CancellationToken ct = default);

    /// <summary>
    /// Executes a Python matrix operation through the configured FastAPI worker.
    /// Intended for cross-site compute shared by WiseRavenShare, WiseRavenStream,
    /// and VoterAllianceUS.
    /// </summary>
    Task<PythonMatrixResult> ExecutePythonMatrixAsync(
        string siteKey,
        string operation,
        string payloadJson,
        CancellationToken ct = default);

    // ── Health ─────────────────────────────────────────────────────────────────

    /// <summary>Hub health check including Postgres connectivity.</summary>
    Task<HubHealthResponse> GetHealthAsync(CancellationToken ct = default);
}
