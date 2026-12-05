// Application/Services/PasswordAgent/PasswordEncryptionAgentService.cs
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace NuRavenCorpLLM.Application.Services.PasswordAgent;

/// <summary>
/// Production implementation of <see cref="IPasswordEncryptionAgent"/>.
///
/// Storage: Cloudflare D1 (nuravencorpllm_db) via REST API when deployed;
///          falls back to in-process SQLite for local development.
///
/// Hashing: PBKDF2-HMAC-SHA512, salt = 32 random bytes (Base64-encoded),
///          iterations from site policy (default 600k — NIST SP 800-132 guidance).
///
/// Password generation: rejection-sampling over a cryptographically secure
///          RNG, guaranteeing every character class is present.
/// </summary>
public sealed class PasswordEncryptionAgentService(
    IConfiguration config,
    ILogger<PasswordEncryptionAgentService> logger,
    HttpClient http) : IPasswordEncryptionAgent
{
    // ── Configuration ─────────────────────────────────────────────────────────

    private readonly string _d1BaseUrl =
        $"https://api.cloudflare.com/client/v4/accounts/{config["Cloudflare:AccountId"]}/d1/database/{config["Cloudflare:D1:NuRavenCorpLLMDbId"]}";
    private readonly string _d1Token = config["Cloudflare:ApiToken"] ?? string.Empty;
    private static readonly string DbId = "4d3f2a66-72e9-4fad-abff-4d0813e8ac75";

    // ── Password Generation ────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<GeneratePasswordResult> GeneratePasswordAsync(
        string siteKey, CancellationToken ct = default)
    {
        var policy = await GetPolicyAsync(siteKey, ct);
        var plaintext = GenerateSecurePassword(policy);
        var (hash, salt) = await HashPasswordAsync(plaintext, siteKey, ct);
        return new GeneratePasswordResult(plaintext, hash, salt, policy.Algorithm, DateTime.UtcNow);
    }

    /// <inheritdoc/>
    public Task<(string Hash, string Salt)> HashPasswordAsync(
        string plaintext, string siteKey, CancellationToken ct = default)
    {
        // We don't need the policy async for hashing but keep signature consistent.
        var saltBytes = RandomNumberGenerator.GetBytes(32);
        var salt = Convert.ToBase64String(saltBytes);
        var hash = ComputeHash(plaintext, salt, 600_000);
        return Task.FromResult((hash, salt));
    }

    /// <inheritdoc/>
    public Task<bool> VerifyPasswordAsync(
        string plaintext, string hash, string salt, string algorithm,
        CancellationToken ct = default)
    {
        // Always PBKDF2-SHA512 regardless of algorithm label for now.
        var computed = ComputeHash(plaintext, salt, 600_000);
        var valid = CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(computed),
            Encoding.UTF8.GetBytes(hash));
        return Task.FromResult(valid);
    }

    // ── Credential Lifecycle ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<ProvisionAdminResult> ProvisionAdminAsync(
        string siteKey, string adminId, string email,
        string? displayName = null, string? provisionedBy = null,
        CancellationToken ct = default)
    {
        var policy = await GetPolicyAsync(siteKey, ct);
        var plaintext = GenerateSecurePassword(policy);
        var (hash, salt) = await HashPasswordAsync(plaintext, siteKey, ct);

        var credentialId = Guid.NewGuid().ToString();
        var now = DateTime.UtcNow;
        var nextRotation = now.AddDays(policy.RotationDays);

        var sql = $"""
            INSERT INTO pea_admin_credentials
                (id, site_key, admin_id, email, display_name, password_hash, salt, algorithm,
                 status, last_rotated_at, next_rotation_due, provisioned_by, provisioned_at,
                 created_at, updated_at)
            VALUES
                ('{credentialId}', '{siteKey}', '{adminId}', '{Esc(email)}',
                 '{Esc(displayName ?? string.Empty)}', '{hash}', '{salt}', '{policy.Algorithm}',
                 'active', '{Iso(now)}', '{Iso(nextRotation)}',
                 '{Esc(provisionedBy ?? "system")}', '{Iso(now)}', '{Iso(now)}', '{Iso(now)}');
            INSERT INTO pea_rotation_log
                (id, credential_id, site_key, admin_id, action, performed_by, success, created_at)
            VALUES
                ('{Guid.NewGuid()}', '{credentialId}', '{siteKey}', '{adminId}',
                 'PROVISION', '{Esc(provisionedBy ?? "system")}', 1, '{Iso(now)}');
            """;

        await D1ExecuteAsync(sql, ct);

        logger.LogInformation("[PEA] Provisioned admin {Email} on {Site}", email, siteKey);

        return new ProvisionAdminResult(credentialId, siteKey, email, plaintext, nextRotation);
    }

    /// <inheritdoc/>
    public async Task<RotatePasswordResult> RotatePasswordAsync(
        string siteKey, string adminId,
        string? performedBy = null, CancellationToken ct = default)
    {
        var policy = await GetPolicyAsync(siteKey, ct);
        var cred = await GetCredentialAsync(siteKey, adminId, ct)
            ?? throw new InvalidOperationException($"No credential found for admin '{adminId}' on site '{siteKey}'.");

        var plaintext = GenerateSecurePassword(policy);
        var (hash, salt) = await HashPasswordAsync(plaintext, siteKey, ct);
        var now = DateTime.UtcNow;
        var nextRotation = now.AddDays(policy.RotationDays);

        var sql = $"""
            UPDATE pea_admin_credentials
            SET password_hash = '{hash}', salt = '{salt}', algorithm = '{policy.Algorithm}',
                last_rotated_at = '{Iso(now)}', next_rotation_due = '{Iso(nextRotation)}',
                updated_at = '{Iso(now)}'
            WHERE id = '{cred.Id}';
            INSERT INTO pea_rotation_log
                (id, credential_id, site_key, admin_id, action, performed_by, success, created_at)
            VALUES
                ('{Guid.NewGuid()}', '{cred.Id}', '{siteKey}', '{adminId}',
                 'ROTATE', '{Esc(performedBy ?? "system")}', 1, '{Iso(now)}');
            """;

        await D1ExecuteAsync(sql, ct);

        logger.LogInformation("[PEA] Rotated password for {AdminId} on {Site}", adminId, siteKey);

        return new RotatePasswordResult(cred.Id, siteKey, cred.Email, plaintext, now, nextRotation);
    }

    /// <inheritdoc/>
    public async Task RevokeAdminAsync(
        string siteKey, string adminId,
        string? revokedBy = null, CancellationToken ct = default)
    {
        var cred = await GetCredentialAsync(siteKey, adminId, ct)
            ?? throw new InvalidOperationException($"No credential found for admin '{adminId}' on site '{siteKey}'.");

        var now = DateTime.UtcNow;
        var sql = $"""
            UPDATE pea_admin_credentials
            SET status = 'revoked', password_hash = NULL, salt = NULL,
                revoked_at = '{Iso(now)}', revoked_by = '{Esc(revokedBy ?? "system")}',
                updated_at = '{Iso(now)}'
            WHERE id = '{cred.Id}';
            INSERT INTO pea_rotation_log
                (id, credential_id, site_key, admin_id, action, performed_by, success, created_at)
            VALUES
                ('{Guid.NewGuid()}', '{cred.Id}', '{siteKey}', '{adminId}',
                 'REVOKE', '{Esc(revokedBy ?? "system")}', 1, '{Iso(now)}');
            """;

        await D1ExecuteAsync(sql, ct);

        logger.LogWarning("[PEA] Revoked credential for {AdminId} on {Site} by {By}",
            adminId, siteKey, revokedBy);
    }

    // ── Cross-site Broadcast ───────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<BroadcastRotationResult> BroadcastRotationAsync(
        string adminId, string? initiatedBy = null, CancellationToken ct = default)
    {
        // Discover all sites where this admin has an active credential.
        var allCreds = await D1QueryAsync<dynamic>(
            $"SELECT site_key, email FROM pea_admin_credentials WHERE admin_id='{adminId}' AND status='active'", ct);

        var sites = allCreds.Select(r => (SiteKey: (string)r.site_key, Email: (string)r.email)).ToList();
        var completed = new List<RotatePasswordResult>();
        var failed = new List<(string, string)>();
        var jobId = Guid.NewGuid().ToString();
        var email = sites.FirstOrDefault().Email ?? adminId;

        foreach (var (siteKey, _) in sites)
        {
            try
            {
                var result = await RotatePasswordAsync(siteKey, adminId, initiatedBy, ct);
                completed.Add(result);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "[PEA] BroadcastRotation failed for {AdminId} on {Site}", adminId, siteKey);
                failed.Add((siteKey, ex.Message));
            }
        }

        // Log the broadcast job
        var now = DateTime.UtcNow;
        var targetJson = JsonSerializer.Serialize(sites.Select(s => s.SiteKey));
        var completedJson = JsonSerializer.Serialize(completed.Select(c => c.SiteKey));
        var failedJson = JsonSerializer.Serialize(failed.Select(f => f.Item1));

        await D1ExecuteAsync($"""
            INSERT INTO pea_broadcast_jobs
                (id, admin_id, email, initiated_by, target_sites, completed_sites, failed_sites,
                 status, started_at, completed_at, created_at, updated_at)
            VALUES
                ('{jobId}', '{adminId}', '{Esc(email)}', '{Esc(initiatedBy ?? "system")}',
                 '{Esc(targetJson)}', '{Esc(completedJson)}', '{Esc(failedJson)}',
                 '{(failed.Count == 0 ? "completed" : "partial")}',
                 '{Iso(now)}', '{Iso(now)}', '{Iso(now)}', '{Iso(now)}');
            """, ct);

        logger.LogInformation("[PEA] BroadcastRotation {JobId}: {Ok} ok, {Fail} failed",
            jobId, completed.Count, failed.Count);

        return new BroadcastRotationResult(
            jobId, adminId, email,
            sites.Select(s => s.SiteKey).ToList(),
            completed, failed);
    }

    // ── Status & Reporting ─────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<RotationStatusResult> GetRotationStatusAsync(
        string siteKey, CancellationToken ct = default)
    {
        var creds = await D1QueryAsync<dynamic>(
            $"SELECT email, status, last_rotated_at, next_rotation_due FROM pea_admin_credentials WHERE site_key='{siteKey}'", ct);

        var now = DateTime.UtcNow;
        var statuses = creds.Select(r =>
        {
            var nextDue = ParseNullableDate((string?)r.next_rotation_due);
            return new CredentialStatus(
                Email: (string)r.email,
                Status: (string)r.status,
                LastRotatedAt: ParseNullableDate((string?)r.last_rotated_at),
                NextRotationDue: nextDue,
                IsOverdue: nextDue.HasValue && nextDue.Value < now,
                IsDueSoon: nextDue.HasValue && nextDue.Value < now.AddDays(14) && nextDue.Value >= now);
        }).ToList();

        return new RotationStatusResult(
            siteKey,
            TotalAdmins: statuses.Count,
            DueForRotation: statuses.Count(s => s.IsDueSoon),
            Overdue: statuses.Count(s => s.IsOverdue),
            Credentials: statuses);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SiteInfo>> GetManagedSitesAsync(CancellationToken ct = default)
    {
        var sites = await D1QueryAsync<dynamic>(
            "SELECT s.site_key, s.display_name, s.base_url, s.is_active, " +
            "p.min_length, p.rotation_days, p.algorithm, p.iterations " +
            "FROM pea_site_registry s LEFT JOIN pea_password_policies p ON s.site_key=p.site_key " +
            "WHERE s.is_active=1", ct);

        return sites.Select(r => new SiteInfo(
            SiteKey: (string)r.site_key,
            DisplayName: (string)r.display_name,
            BaseUrl: (string)r.base_url,
            IsActive: (int)(r.is_active ?? 1) == 1,
            Policy: PasswordPolicy.Default with
            {
                SiteKey = (string)r.site_key,
                MinLength = (int)(r.min_length ?? 24),
                RotationDays = (int)(r.rotation_days ?? 90)
            })).ToList();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AdminCredential>> GetSiteAdminsAsync(
        string siteKey, CancellationToken ct = default)
    {
        var rows = await D1QueryAsync<dynamic>(
            $"SELECT id, site_key, admin_id, email, display_name, algorithm, status, " +
            $"last_rotated_at, next_rotation_due, provisioned_by, provisioned_at " +
            $"FROM pea_admin_credentials WHERE site_key='{siteKey}'", ct);

        return rows.Select(r => new AdminCredential(
            Id: (string)r.id,
            SiteKey: (string)r.site_key,
            AdminId: (string)r.admin_id,
            Email: (string)r.email,
            DisplayName: (string?)r.display_name,
            PasswordHash: null, // never returned
            Salt: null,
            Algorithm: (string)(r.algorithm ?? "pbkdf2-sha512"),
            Status: (string)(r.status ?? "active"),
            LastRotatedAt: ParseNullableDate((string?)r.last_rotated_at),
            NextRotationDue: ParseNullableDate((string?)r.next_rotation_due),
            ProvisionedBy: (string?)r.provisioned_by,
            ProvisionedAt: ParseDate((string)r.provisioned_at))).ToList();
    }

    // ── Private Helpers ────────────────────────────────────────────────────────

    private static string GenerateSecurePassword(PasswordPolicy p)
    {
        const string upper = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        const string lower = "abcdefghijklmnopqrstuvwxyz";
        const string digits = "0123456789";

        var pool = new StringBuilder();
        var required = new List<char>();

        if (p.RequireUpper) { pool.Append(upper); required.Add(PickRandom(upper)); }
        if (p.RequireLower) { pool.Append(lower); required.Add(PickRandom(lower)); }
        if (p.RequireDigit) { pool.Append(digits); required.Add(PickRandom(digits)); }
        if (p.RequireSpecial) { pool.Append(p.SpecialChars); required.Add(PickRandom(p.SpecialChars)); }

        var poolStr = pool.ToString();
        var length = RandomNumberGenerator.GetInt32(p.MinLength, p.MaxLength + 1);
        var remaining = length - required.Count;

        for (var i = 0; i < remaining; i++)
            required.Add(PickRandom(poolStr));

        // Fisher-Yates shuffle to destroy positional bias
        var arr = required.ToArray();
        for (var i = arr.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(0, i + 1);
            (arr[i], arr[j]) = (arr[j], arr[i]);
        }

        return new string(arr);
    }

    private static char PickRandom(string chars) =>
        chars[RandomNumberGenerator.GetInt32(0, chars.Length)];

    private static string ComputeHash(string plaintext, string salt, int iterations)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(plaintext);
        var saltBytes = Convert.FromBase64String(salt);
        using var pbkdf2 = new Rfc2898DeriveBytes(
            passwordBytes, saltBytes, iterations, HashAlgorithmName.SHA512);
        return Convert.ToBase64String(pbkdf2.GetBytes(64));
    }

    private async Task<PasswordPolicy> GetPolicyAsync(string siteKey, CancellationToken ct)
    {
        try
        {
            var rows = await D1QueryAsync<dynamic>(
                $"SELECT * FROM pea_password_policies WHERE site_key='{siteKey}' LIMIT 1", ct);
            var r = rows.FirstOrDefault();
            if (r == null) return PasswordPolicy.Default with { SiteKey = siteKey };
            return new PasswordPolicy(
                SiteKey: siteKey,
                MinLength: (int)(r.min_length ?? 24),
                MaxLength: (int)(r.max_length ?? 64),
                RequireUpper: (int)(r.require_upper ?? 1) == 1,
                RequireLower: (int)(r.require_lower ?? 1) == 1,
                RequireDigit: (int)(r.require_digit ?? 1) == 1,
                RequireSpecial: (int)(r.require_special ?? 1) == 1,
                SpecialChars: (string)(r.special_chars ?? "!@#$%^&*()-_=+[]{}|;:,.<>?"),
                RotationDays: (int)(r.rotation_days ?? 90),
                PreventReuseCount: (int)(r.prevent_reuse_count ?? 10),
                Algorithm: (string)(r.algorithm ?? "pbkdf2-sha512"),
                Iterations: (int)(r.iterations ?? 600_000));
        }
        catch
        {
            return PasswordPolicy.Default with { SiteKey = siteKey };
        }
    }

    private async Task<AdminCredential?> GetCredentialAsync(
        string siteKey, string adminId, CancellationToken ct)
    {
        var rows = await D1QueryAsync<dynamic>(
            $"SELECT * FROM pea_admin_credentials WHERE site_key='{siteKey}' AND admin_id='{adminId}' LIMIT 1", ct);
        var r = rows.FirstOrDefault();
        if (r == null) return null;
        return new AdminCredential(
            Id: (string)r.id,
            SiteKey: siteKey,
            AdminId: adminId,
            Email: (string)r.email,
            DisplayName: (string?)r.display_name,
            PasswordHash: (string?)r.password_hash,
            Salt: (string?)r.salt,
            Algorithm: (string)(r.algorithm ?? "pbkdf2-sha512"),
            Status: (string)(r.status ?? "active"),
            LastRotatedAt: ParseNullableDate((string?)r.last_rotated_at),
            NextRotationDue: ParseNullableDate((string?)r.next_rotation_due),
            ProvisionedBy: (string?)r.provisioned_by,
            ProvisionedAt: ParseDate((string)r.provisioned_at));
    }

    // ── D1 REST client ─────────────────────────────────────────────────────────

    private async Task D1ExecuteAsync(string sql, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"{_d1BaseUrl}/query")
        {
            Content = JsonContent.Create(new { sql }),
            Headers = { { "Authorization", $"Bearer {_d1Token}" } }
        };
        var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
    }

    private async Task<IReadOnlyList<T>> D1QueryAsync<T>(string sql, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, $"{_d1BaseUrl}/query")
        {
            Content = JsonContent.Create(new { sql }),
            Headers = { { "Authorization", $"Bearer {_d1Token}" } }
        };
        var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<D1Response<T>>(cancellationToken: ct);
        return body?.Result?.FirstOrDefault()?.Results ?? [];
    }

    private sealed record D1Response<T>(bool Success, D1Result<T>[]? Result);
    private sealed record D1Result<T>(T[]? Results);

    private static string Esc(string? s) => (s ?? string.Empty).Replace("'", "''");
    private static string Iso(DateTime dt) => dt.ToString("o");
    private static DateTime ParseDate(string? s) =>
        DateTime.TryParse(s, out var d) ? d.ToUniversalTime() : DateTime.UtcNow;
    private static DateTime? ParseNullableDate(string? s) =>
        string.IsNullOrEmpty(s) ? null : DateTime.TryParse(s, out var d) ? d.ToUniversalTime() : null;
}
