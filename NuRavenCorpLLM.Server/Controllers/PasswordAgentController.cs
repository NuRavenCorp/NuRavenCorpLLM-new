// Controllers/PasswordAgentController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.PasswordAgent;

namespace NuRavenCorpLLM.Controllers;

/// <summary>
/// Password Encryption Agent REST API.
/// All endpoints require admin-level auth (policy: "AdminOnly").
/// Plaintext passwords are returned once — they are never stored.
/// </summary>
[ApiController]
[Route("api/password-agent")]
[Authorize(Policy = "AdminOnly")]
public sealed class PasswordAgentController(IPasswordEncryptionAgent agent) : ControllerBase
{
    // ── Sites ──────────────────────────────────────────────────────────────────

    /// <summary>GET /api/password-agent/sites — List all managed sites + policies.</summary>
    [HttpGet("sites")]
    public async Task<IActionResult> GetSites(CancellationToken ct) =>
        Ok(await agent.GetManagedSitesAsync(ct));

    // ── Admins ─────────────────────────────────────────────────────────────────

    /// <summary>GET /api/password-agent/sites/{siteKey}/admins — List site admins (no hashes).</summary>
    [HttpGet("sites/{siteKey}/admins")]
    public async Task<IActionResult> GetAdmins(string siteKey, CancellationToken ct) =>
        Ok(await agent.GetSiteAdminsAsync(siteKey, ct));

    /// <summary>POST /api/password-agent/sites/{siteKey}/admins — Provision new admin.</summary>
    [HttpPost("sites/{siteKey}/admins")]
    public async Task<IActionResult> ProvisionAdmin(
        string siteKey, [FromBody] ProvisionAdminRequest req, CancellationToken ct)
    {
        var result = await agent.ProvisionAdminAsync(
            siteKey, req.AdminId, req.Email, req.DisplayName,
            User.Identity?.Name, ct);
        // Plaintext returned once in response — log that it was delivered.
        return Ok(result);
    }

    /// <summary>DELETE /api/password-agent/sites/{siteKey}/admins/{adminId} — Revoke admin.</summary>
    [HttpDelete("sites/{siteKey}/admins/{adminId}")]
    public async Task<IActionResult> RevokeAdmin(
        string siteKey, string adminId, CancellationToken ct)
    {
        await agent.RevokeAdminAsync(siteKey, adminId, User.Identity?.Name, ct);
        return NoContent();
    }

    // ── Rotation ───────────────────────────────────────────────────────────────

    /// <summary>POST /api/password-agent/sites/{siteKey}/admins/{adminId}/rotate — Rotate single credential.</summary>
    [HttpPost("sites/{siteKey}/admins/{adminId}/rotate")]
    public async Task<IActionResult> RotatePassword(
        string siteKey, string adminId, CancellationToken ct)
    {
        var result = await agent.RotatePasswordAsync(siteKey, adminId, User.Identity?.Name, ct);
        return Ok(result);
    }

    /// <summary>POST /api/password-agent/admins/{adminId}/broadcast-rotate — Rotate across all sites.</summary>
    [HttpPost("admins/{adminId}/broadcast-rotate")]
    public async Task<IActionResult> BroadcastRotate(string adminId, CancellationToken ct)
    {
        var result = await agent.BroadcastRotationAsync(adminId, User.Identity?.Name, ct);
        return Ok(result);
    }

    // ── Status ─────────────────────────────────────────────────────────────────

    /// <summary>GET /api/password-agent/sites/{siteKey}/rotation-status — Rotation health.</summary>
    [HttpGet("sites/{siteKey}/rotation-status")]
    public async Task<IActionResult> GetRotationStatus(string siteKey, CancellationToken ct) =>
        Ok(await agent.GetRotationStatusAsync(siteKey, ct));

    // ── Generation (utility) ───────────────────────────────────────────────────

    /// <summary>POST /api/password-agent/generate — Generate a policy-compliant password without storing it.</summary>
    [HttpPost("generate")]
    public async Task<IActionResult> GeneratePassword(
        [FromQuery] string siteKey = "default", CancellationToken ct = default)
    {
        var result = await agent.GeneratePasswordAsync(siteKey, ct);
        // Strip hash/salt from utility preview endpoint
        return Ok(new { result.Plaintext, result.Algorithm, result.GeneratedAt });
    }
}

// ── DTOs ──────────────────────────────────────────────────────────────────────

public sealed record ProvisionAdminRequest(
    string AdminId,
    string Email,
    string? DisplayName = null);
