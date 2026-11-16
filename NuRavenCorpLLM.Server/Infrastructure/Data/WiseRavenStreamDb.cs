using Npgsql;

namespace NuRavenCorpLLM.Infrastructure.Data;

/// <summary>
/// Read-only connector for WiseRavenStream PostgreSQL data.
///
/// Resolution order:
///   1. WiseRavenStream:ConnectionString
///   2. WISERAVENSTREAM_DATABASE_URL
/// </summary>
public interface IWiseRavenStreamDb
{
    bool IsAvailable { get; }
    Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default);
}

public sealed class WiseRavenStreamDb : IWiseRavenStreamDb
{
    private readonly string? _connectionString;

    public WiseRavenStreamDb(IConfiguration configuration)
    {
        _connectionString = Resolve(configuration);
    }

    public bool IsAvailable => !string.IsNullOrWhiteSpace(_connectionString);

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default)
    {
        if (!IsAvailable)
            throw new InvalidOperationException("WiseRavenStream connection string is not configured.");

        var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);
        return conn;
    }

    private static string? Resolve(IConfiguration cfg)
    {
        static string? NonEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

        var raw =
            NonEmpty(cfg["WiseRavenStream:ConnectionString"])
            ?? NonEmpty(Environment.GetEnvironmentVariable("WISERAVENSTREAM_DATABASE_URL"));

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

