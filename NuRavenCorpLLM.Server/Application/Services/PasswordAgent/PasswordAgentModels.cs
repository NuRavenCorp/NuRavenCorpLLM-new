// Application/Services/PasswordAgent/PasswordAgentModels.cs
namespace NuRavenCorpLLM.Application.Services.PasswordAgent;

// ── Policy ──────────────────────────────────────────────────────────────────

/// <summary>
/// Controls how passwords are generated and validated for a given site.
/// Loaded from D1 pea_password_policies; fallback to <see cref="PasswordPolicy.Default"/>.
/// </summary>
public sealed record PasswordPolicy(
    string SiteKey,
    int MinLength,
    int MaxLength,
    bool RequireUpper,
    bool RequireLower,
    bool RequireDigit,
    bool RequireSpecial,
    string SpecialChars,
    int RotationDays,
    int PreventReuseCount,
    string Algorithm,
    int Iterations)
{
    public static readonly PasswordPolicy Default = new(
        SiteKey: "default",
        MinLength: 24,
        MaxLength: 64,
        RequireUpper: true,
        RequireLower: true,
        RequireDigit: true,
        RequireSpecial: true,
        SpecialChars: "!@#$%^&*()-_=+[]{}|;:,.<>?",
        RotationDays: 90,
        PreventReuseCount: 10,
        Algorithm: "pbkdf2-sha512",
        Iterations: 600_000);
}

// ── Credential ───────────────────────────────────────────────────────────────

public sealed record AdminCredential(
    string Id,
    string SiteKey,
    string AdminId,
    string Email,
    string? DisplayName,
    string? PasswordHash,
    string? Salt,
    string Algorithm,
    string Status,
    DateTime? LastRotatedAt,
    DateTime? NextRotationDue,
    string? ProvisionedBy,
    DateTime ProvisionedAt);

// ── Results ───────────────────────────────────────────────────────────────────

public sealed record GeneratePasswordResult(
    string Plaintext,
    string Hash,
    string Salt,
    string Algorithm,
    DateTime GeneratedAt);

public sealed record ProvisionAdminResult(
    string CredentialId,
    string SiteKey,
    string Email,
    string Plaintext,
    DateTime NextRotationDue);

public sealed record RotatePasswordResult(
    string CredentialId,
    string SiteKey,
    string Email,
    string Plaintext,
    DateTime RotatedAt,
    DateTime NextRotationDue);

public sealed record BroadcastRotationResult(
    string BroadcastJobId,
    string AdminId,
    string Email,
    IReadOnlyList<string> TargetSites,
    IReadOnlyList<RotatePasswordResult> Completed,
    IReadOnlyList<(string SiteKey, string Error)> Failed);

public sealed record RotationStatusResult(
    string SiteKey,
    int TotalAdmins,
    int DueForRotation,
    int Overdue,
    IReadOnlyList<CredentialStatus> Credentials);

public sealed record CredentialStatus(
    string Email,
    string Status,
    DateTime? LastRotatedAt,
    DateTime? NextRotationDue,
    bool IsOverdue,
    bool IsDueSoon);

public sealed record SiteInfo(
    string SiteKey,
    string DisplayName,
    string BaseUrl,
    bool IsActive,
    PasswordPolicy Policy);
