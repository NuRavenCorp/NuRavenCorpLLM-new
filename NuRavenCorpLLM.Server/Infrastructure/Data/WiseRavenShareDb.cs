using Npgsql;

namespace NuRavenCorpLLM.Infrastructure.Data;

/// <summary>
/// Provides read-only access to the WiseRavenShare PostgreSQL database so that
/// NuRavenCorpLLM data-source adapters can query real platform data.
///
/// Configuration (in order of precedence):
///   1. WiseRavenShare:ConnectionString  (appsettings / env override)
///   2. WISEHAVENSHARE_DATABASE_URL       (env var – DigitalOcean app platform)
///   3. DATABASE_URL                      (shared env var – same DB as wiseravenshare)
/// </summary>
public interface IWiseRavenShareDb
{
    /// <summary>Returns true when a connection string is configured and reachable.</summary>
    bool IsAvailable { get; }

    /// <summary>Opens a fresh connection; caller must dispose it.</summary>
    Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default);
}

public sealed class WiseRavenShareDb : IWiseRavenShareDb
{
    private readonly string? _connectionString;
    private readonly ILogger<WiseRavenShareDb> _logger;

    public WiseRavenShareDb(IConfiguration configuration, ILogger<WiseRavenShareDb> logger)
    {
        _logger = logger;
        _connectionString = Resolve(configuration);
    }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_connectionString);

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            throw new InvalidOperationException("WiseRavenShare connection string is not configured.");

        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    // ── resolution helpers ────────────────────────────────────────────────────

    private static string? Resolve(IConfiguration cfg)
    {
        static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

        var raw =
            NonEmpty(cfg["WiseRavenShare:ConnectionString"])
            ?? NonEmpty(Environment.GetEnvironmentVariable("WISERAVENSHARE_DATABASE_URL"))
            ?? NonEmpty(Environment.GetEnvironmentVariable("DATABASE_URL"));

        return raw is null ? null : Normalize(raw);
    }

    private static string Normalize(string s)
    {
        s = s.Trim('\'', '"').Trim();
        if (!s.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase)
            && !s.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
            return s;

        var uri = new Uri(s);
        var parts = uri.UserInfo.Split(':', 2);
        var user = Uri.UnescapeDataString(parts[0]);
        var pass = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
        var db   = uri.AbsolutePath.TrimStart('/');
        var ssl  = "Require";
        foreach (var kv in uri.Query.TrimStart('?').Split('&'))
        {
            var p2 = kv.Split('=', 2);
            if (p2.Length == 2 && p2[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
                ssl = p2[1].Equals("disable", StringComparison.OrdinalIgnoreCase) ? "Disable" : "Require";
        }
        return $"Host={uri.Host};Port={uri.Port};Database={db};Username={user};Password={pass};SSL Mode={ssl};Trust Server Certificate=true;";
    }
}
