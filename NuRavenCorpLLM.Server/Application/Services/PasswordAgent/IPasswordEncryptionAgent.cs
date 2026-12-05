// Application/Services/PasswordAgent/IPasswordEncryptionAgent.cs
namespace NuRavenCorpLLM.Application.Services.PasswordAgent;

/// <summary>
/// Password Encryption Agent (PEA) — central authority for admin credential
/// lifecycle across all NuRavenCorp-managed sites.
///
/// Design intent:
///   Each method is a discrete, audited action. The agent never returns a
///   plaintext password after storing the hash — the plaintext is returned once
///   at generation/rotation time and must be delivered to the admin immediately.
///   All operations are appended to pea_rotation_log for full audit trails.
///
/// Expansion path:
///   1. Add IPasswordNotifier to email/Signal the plaintext securely on provision.
///   2. Add ICredentialVault to push hashes to per-site REST APIs on rotation.
///   3. Add IComplianceScanner to validate policy adherence before acceptance.
///   4. Add IZeroKnowledgeProof for challenge-response without hash exposure.
/// </summary>
public interface IPasswordEncryptionAgent
{
    // ── Generation ────────────────────────────────────────────────────────────

    /// <summary>
    /// Generates a cryptographically secure password conforming to the site policy.
    /// Does not persist anything — use <see cref="ProvisionAdmin"/> or
    /// <see cref="RotatePassword"/> to persist.
    /// </summary>
    Task<GeneratePasswordResult> GeneratePasswordAsync(
        string siteKey,
        CancellationToken ct = default);

    /// <summary>
    /// Hashes a plaintext password using the site's configured algorithm
    /// (default: PBKDF2-SHA512, 600k iterations).
    /// Returns hash + salt; plaintext is never stored.
    /// </summary>
    Task<(string Hash, string Salt)> HashPasswordAsync(
        string plaintext,
        string siteKey,
        CancellationToken ct = default);

    /// <summary>
    /// Verifies a plaintext password against a stored hash + salt.
    /// Constant-time comparison to prevent timing attacks.
    /// </summary>
    Task<bool> VerifyPasswordAsync(
        string plaintext,
        string hash,
        string salt,
        string algorithm,
        CancellationToken ct = default);

    // ── Credential lifecycle ──────────────────────────────────────────────────

    /// <summary>
    /// Creates a new admin credential entry for a site.
    /// Generates a policy-compliant password, hashes it, stores the credential,
    /// and logs the provisioning action.
    /// Returns plaintext once — deliver securely to the admin immediately.
    /// </summary>
    Task<ProvisionAdminResult> ProvisionAdminAsync(
        string siteKey,
        string adminId,
        string email,
        string? displayName = null,
        string? provisionedBy = null,
        CancellationToken ct = default);

    /// <summary>
    /// Rotates the password for a specific admin on a specific site.
    /// Generates a new policy-compliant password, re-hashes, updates the
    /// credential record, and appends a rotation log entry.
    /// </summary>
    Task<RotatePasswordResult> RotatePasswordAsync(
        string siteKey,
        string adminId,
        string? performedBy = null,
        CancellationToken ct = default);

    /// <summary>
    /// Revokes an admin credential. Status is set to 'revoked'; the hash is
    /// nulled out. A revocation log entry is created.
    /// </summary>
    Task RevokeAdminAsync(
        string siteKey,
        string adminId,
        string? revokedBy = null,
        CancellationToken ct = default);

    // ── Cross-site broadcast ──────────────────────────────────────────────────

    /// <summary>
    /// Rotates the password for one admin across all active sites where that
    /// admin has a credential. Creates a broadcast job, processes each site,
    /// and returns a full report of completions and failures.
    /// Future expansion: push new hashes to each site's credential API.
    /// </summary>
    Task<BroadcastRotationResult> BroadcastRotationAsync(
        string adminId,
        string? initiatedBy = null,
        CancellationToken ct = default);

    // ── Status & reporting ────────────────────────────────────────────────────

    /// <summary>
    /// Returns rotation status for all admin credentials on a given site.
    /// Flags credentials that are overdue or due within the next 14 days.
    /// </summary>
    Task<RotationStatusResult> GetRotationStatusAsync(
        string siteKey,
        CancellationToken ct = default);

    /// <summary>
    /// Returns all registered managed sites with their active password policies.
    /// </summary>
    Task<IReadOnlyList<SiteInfo>> GetManagedSitesAsync(
        CancellationToken ct = default);

    /// <summary>
    /// Returns all admin credentials for a site (hashes never included in result).
    /// </summary>
    Task<IReadOnlyList<AdminCredential>> GetSiteAdminsAsync(
        string siteKey,
        CancellationToken ct = default);
}
