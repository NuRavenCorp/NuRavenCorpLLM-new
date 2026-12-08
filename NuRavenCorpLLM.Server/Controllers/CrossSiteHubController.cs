// Controllers/CrossSiteHubController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.CrossSiteHub;

namespace NuRavenCorpLLM.Controllers;

/// <summary>
/// Cross-site hub API — binds all NuRavenCorp Cloudflare sites to the
/// shared PostgreSQL instance through NuRavenCorpLLM.
///
/// Authentication:
///   Remote sites send their cross-app API key in the Authorization header:
///     Authorization: Bearer &lt;site-api-key&gt;
///   NuRavenCorpLLM admin routes use the standard JWT [Authorize] policy.
/// </summary>
[ApiController]
[Route("api/hub")]
public sealed class CrossSiteHubController(ICrossSiteHubService hub) : ControllerBase
{
    // ── Health (public) ────────────────────────────────────────────────────────

    /// <summary>GET /api/hub/health — Hub + Postgres connectivity check.</summary>
    [HttpGet("health")]
    [AllowAnonymous]
    public async Task<IActionResult> Health(CancellationToken ct) =>
        Ok(await hub.GetHealthAsync(ct));

    // ── Site-to-hub: inbound events from Cloudflare sites ─────────────────────

    /// <summary>
    /// POST /api/hub/events — Receive an event from a registered Cloudflare site.
    /// Authenticates via Bearer token (site's cross-app API key).
    /// </summary>
    [HttpPost("events")]
    public async Task<IActionResult> ReceiveEvent(
        [FromBody] InboundEventRequest req, CancellationToken ct)
    {
        var siteKey = await AuthenticateSiteFromHeaderAsync(ct);
        if (siteKey is null) return Unauthorized(new { error = "Invalid or unregistered site API key." });

        var evt = new CrossSiteEvent(siteKey, req.EventType, req.PayloadJson ?? "{}", req.CorrelationId);
        var ack = await hub.ReceiveEventAsync(evt, ct);
        return Ok(ack);
    }

    /// <summary>
    /// GET /api/hub/status — Returns this site's own registration status.
    /// Authenticated with site API key.
    /// </summary>
    [HttpGet("status")]
    public async Task<IActionResult> SiteStatus(CancellationToken ct)
    {
        var siteKey = await AuthenticateSiteFromHeaderAsync(ct);
        if (siteKey is null) return Unauthorized();

        var status = await hub.GetSiteStatusAsync(siteKey, ct);
        return status is null ? NotFound() : Ok(status);
    }

    /// <summary>
    /// POST /api/hub/query — Execute a read-only SQL query against shared Postgres.
    /// Only SELECT is permitted. Authenticated with site API key.
    /// </summary>
    [HttpPost("query")]
    public async Task<IActionResult> Query([FromBody] HubQueryRequest req, CancellationToken ct)
    {
        var siteKey = await AuthenticateSiteFromHeaderAsync(ct);
        if (siteKey is null) return Unauthorized();

        try
        {
            var rows = await hub.QueryAsync(siteKey, req.Sql, req.Parameters, ct);
            return Ok(new { siteKey, rows });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    /// <summary>
    /// POST /api/hub/python-matrix — Execute shared Python matrix operation.
    /// Available to wiseravenshare, wiseravenstream, and voterallianceus.
    /// Authenticated with site API key.
    /// </summary>
    [HttpPost("python-matrix")]
    public async Task<IActionResult> PythonMatrix(
        [FromBody] PythonMatrixRequest req, CancellationToken ct)
    {
        var siteKey = await AuthenticateSiteFromHeaderAsync(ct);
        if (siteKey is null) return Unauthorized();

        try
        {
            var result = await hub.ExecutePythonMatrixAsync(
                siteKey,
                req.Operation,
                req.PayloadJson ?? "{}",
                ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    // ── Hub-to-site: admin routes ──────────────────────────────────────────────

    /// <summary>GET /api/hub/sites — List all registered sites (admin only).</summary>
    [HttpGet("sites")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetSites(CancellationToken ct) =>
        Ok(await hub.GetAllSitesAsync(ct));

    /// <summary>GET /api/hub/sites/{siteKey} — Get one site status (admin only).</summary>
    [HttpGet("sites/{siteKey}")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetSite(string siteKey, CancellationToken ct)
    {
        var status = await hub.GetSiteStatusAsync(siteKey, ct);
        return status is null ? NotFound() : Ok(status);
    }

    /// <summary>GET /api/hub/connection — Postgres connection info (admin only).</summary>
    [HttpGet("connection")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> ConnectionInfo(CancellationToken ct) =>
        Ok(await hub.GetConnectionInfoAsync(ct));

    /// <summary>
    /// POST /api/hub/sites/{siteKey}/push — Push an event to a remote site (admin only).
    /// </summary>
    [HttpPost("sites/{siteKey}/push")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> PushEvent(
        string siteKey, [FromBody] PushEventRequest req, CancellationToken ct)
    {
        var ok = await hub.PushEventToSiteAsync(siteKey, req.EventType, req.Payload, ct);
        return ok ? Ok(new { delivered = true }) : StatusCode(502, new { delivered = false });
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private async Task<string?> AuthenticateSiteFromHeaderAsync(CancellationToken ct)
    {
        var authHeader = Request.Headers.Authorization.FirstOrDefault();
        if (authHeader?.StartsWith("Bearer ") != true) return null;
        var key = authHeader["Bearer ".Length..].Trim();
        return await hub.AuthenticateSiteAsync(key, ct);
    }
}

// ── DTOs ──────────────────────────────────────────────────────────────────────

public sealed record InboundEventRequest(
    string EventType,
    string? PayloadJson = null,
    string? CorrelationId = null);

public sealed record HubQueryRequest(
    string Sql,
    Dictionary<string, object?>? Parameters = null);

public sealed record PushEventRequest(
    string EventType,
    object Payload);

public sealed record PythonMatrixRequest(
    string Operation,
    string? PayloadJson = "{}");
