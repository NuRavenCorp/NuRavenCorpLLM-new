// Application/Services/CrossSiteHub/CrossSiteHubService.cs
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace NuRavenCorpLLM.Application.Services.CrossSiteHub;

/// <summary>
/// Production hub implementation.
///
/// D1 is used for event log and site registrations (edge-fast lookups).
/// Postgres (DO managed, Hyperdrive-accelerated when configured) is used for
/// all business data writes routed through the hub.
/// </summary>
public sealed class CrossSiteHubService(
    IConfiguration config,
    ILogger<CrossSiteHubService> logger,
    NpgsqlDataSource pgSource,
    HttpClient http) : ICrossSiteHubService
{
    private readonly string _d1BaseUrl =
        $"https://api.cloudflare.com/client/v4/accounts/{config["Cloudflare:AccountId"]}/d1/database/{config["Cloudflare:D1:NuRavenCorpLLMDbId"]}/query";
    private readonly string _d1Token = config["Cloudflare:ApiToken"] ?? string.Empty;
    private static readonly HashSet<string> MatrixEnabledSites = new(StringComparer.OrdinalIgnoreCase)
    {
        "wiseravenshare",
        "wiseravenstream",
        "voterallianceus"
    };

    private static readonly string HubVersion = "1.0.0";

    // ── Registration & authentication ──────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<string?> AuthenticateSiteAsync(string rawApiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(rawApiKey)) return null;

        // Load all active registrations (small table — cache in future)
        var rows = await D1QueryAsync(
            "SELECT site_key, api_key_hash FROM cross_site_registrations WHERE is_active=1", ct);

        foreach (var row in rows)
        {
            var siteKey = row["site_key"]?.ToString();
            var storedHash = row["api_key_hash"]?.ToString();
            if (string.IsNullOrEmpty(siteKey) || string.IsNullOrEmpty(storedHash)) continue;
            if (storedHash == "pending-setup") continue;

            if (VerifyApiKey(rawApiKey, storedHash))
            {
                // Bump last_seen_at async (don't await — non-critical)
                _ = D1ExecuteAsync(
                    $"UPDATE cross_site_registrations SET last_seen_at='{DateTime.UtcNow:o}',updated_at='{DateTime.UtcNow:o}' WHERE site_key='{siteKey}'", ct);
                return siteKey;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    public async Task<SiteStatus?> GetSiteStatusAsync(string siteKey, CancellationToken ct = default)
    {
        var rows = await D1QueryAsync(
            $"SELECT * FROM cross_site_registrations WHERE site_key='{siteKey}' LIMIT 1", ct);
        return rows.Select(MapSiteStatus).FirstOrDefault();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SiteStatus>> GetAllSitesAsync(CancellationToken ct = default)
    {
        var rows = await D1QueryAsync("SELECT * FROM cross_site_registrations", ct);
        return rows.Select(MapSiteStatus).ToList();
    }

    // ── Event handling ─────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<EventAck> ReceiveEventAsync(CrossSiteEvent evt, CancellationToken ct = default)
    {
        var eventId = Guid.NewGuid().ToString();
        var now = DateTime.UtcNow;

        // Persist to D1 event log
        await D1ExecuteAsync($"""
            INSERT INTO cross_site_events (id, source_site, event_type, payload, status, created_at)
            VALUES ('{eventId}', '{Esc(evt.SourceSite)}', '{Esc(evt.EventType)}',
                    '{Esc(evt.PayloadJson)}', 'received', '{now:o}')
            """, ct);

        // Dispatch to Postgres handler in background
        _ = Task.Run(() => DispatchEventToPostgresAsync(eventId, evt, ct), ct);

        logger.LogInformation("[Hub] Received {Type} from {Site} → {EventId}",
            evt.EventType, evt.SourceSite, eventId);

        return new EventAck(eventId, "received", now);
    }

    /// <inheritdoc/>
    public async Task<bool> PushEventToSiteAsync(
        string targetSiteKey, string eventType, object payload, CancellationToken ct = default)
    {
        var rows = await D1QueryAsync(
            $"SELECT base_url FROM cross_site_registrations WHERE site_key='{targetSiteKey}' AND is_active=1 LIMIT 1", ct);

        var baseUrl = rows.FirstOrDefault()?["base_url"]?.ToString();
        if (string.IsNullOrEmpty(baseUrl)) return false;

        try
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl.TrimEnd('/')}/api/hub/events")
            {
                Content = JsonContent.Create(new
                {
                    sourceSite = "nuravencorpllm",
                    eventType,
                    payload
                }),
                Headers = { { "X-NuRaven-Hub-Key", config["CrossApp:ApiKey"] ?? string.Empty } }
            };

            var resp = await http.SendAsync(req, ct);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "[Hub] Push to {Site} failed for event {Type}", targetSiteKey, eventType);
            return false;
        }
    }

    // ── Postgres bridge ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task<PostgresConnectionInfo> GetConnectionInfoAsync(CancellationToken ct = default)
    {
        var cs = config.GetConnectionString("DatabaseConnection") ?? string.Empty;
        var host = "db-pgsql-nyc1-15936-do-user-38566490-0.i.db.ondigitalocean.com";
        var hyperdriveId = config["Cloudflare:Hyperdrive:PostgresId"];

        return Task.FromResult(new PostgresConnectionInfo(
            Host: host,
            Port: 25060,
            Database: "defaultdb",
            SslMode: "require",
            IsHyperdriveEnabled: !string.IsNullOrEmpty(hyperdriveId),
            HyperdriveId: hyperdriveId));
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<Dictionary<string, object?>>> QueryAsync(
        string siteKey, string sql, Dictionary<string, object?>? parameters = null,
        CancellationToken ct = default)
    {
        // Safety: only SELECT allowed through hub query endpoint
        var trimmed = sql.TrimStart();
        if (!trimmed.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Only SELECT queries are allowed through the hub query endpoint.");

        var results = new List<Dictionary<string, object?>>();

        await using var cmd = pgSource.CreateCommand(sql);
        if (parameters != null)
            foreach (var (k, v) in parameters)
                cmd.Parameters.AddWithValue(k, v ?? DBNull.Value);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, object?>();
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            results.Add(row);
        }

        return results;
    }

    /// <inheritdoc/>
    public async Task<PythonMatrixResult> ExecutePythonMatrixAsync(
        string siteKey, string operation, string payloadJson, CancellationToken ct = default)
    {
        if (!MatrixEnabledSites.Contains(siteKey))
            throw new InvalidOperationException(
                $"Site '{siteKey}' is not enabled for Python matrix operations.");

        if (string.IsNullOrWhiteSpace(operation))
            throw new InvalidOperationException("Operation is required.");

        var fastApiBase = (config["FastApi:BaseUrl"] ?? "http://127.0.0.1:8000").TrimEnd('/');
        var matrixPath = config["FastApi:MatrixPath"] ?? "/api/matrix/execute";
        if (!matrixPath.StartsWith('/')) matrixPath = "/" + matrixPath;
        var url = $"{fastApiBase}{matrixPath}";
        var now = DateTime.UtcNow;

        object payloadObj;
        try
        {
            payloadObj = string.IsNullOrWhiteSpace(payloadJson)
                ? new { }
                : JsonSerializer.Deserialize<object>(payloadJson) ?? new { };
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("payloadJson must be valid JSON.");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new
            {
                siteKey,
                operation,
                payload = payloadObj,
                requestedAt = now
            })
        };

        HttpResponseMessage resp;
        try
        {
            resp = await http.SendAsync(req, ct);
        }
        catch (Exception ex)
        {
            await D1ExecuteAsync($"""
                INSERT INTO cross_site_events (id, source_site, event_type, payload, status, error, created_at)
                VALUES ('{Guid.NewGuid()}', '{Esc(siteKey)}', 'python.matrix.execute',
                        '{Esc(payloadJson)}', 'error', '{Esc(ex.Message)}', '{now:o}')
                """, ct);

            return new PythonMatrixResult(
                SiteKey: siteKey,
                Operation: operation,
                Success: false,
                StatusCode: 0,
                ResponseJson: "{}",
                Error: ex.Message,
                ProcessedAt: DateTime.UtcNow);
        }

        var body = await resp.Content.ReadAsStringAsync(ct);
        var success = resp.IsSuccessStatusCode;

        await D1ExecuteAsync($"""
            INSERT INTO cross_site_events (id, source_site, event_type, payload, status, error, created_at)
            VALUES ('{Guid.NewGuid()}', '{Esc(siteKey)}', 'python.matrix.execute',
                    '{Esc(payloadJson)}', '{(success ? "processed" : "error")}',
                    '{Esc(success ? string.Empty : $"HTTP {(int)resp.StatusCode}")}', '{DateTime.UtcNow:o}')
            """, ct);

        await using var cmd = pgSource.CreateCommand("""
            INSERT INTO cross_site_journal_log (source_site, event_type, payload_json, created_at)
            VALUES ($1, $2, $3, NOW())
            """);
        cmd.Parameters.AddWithValue(siteKey);
        cmd.Parameters.AddWithValue("python.matrix.execute");
        cmd.Parameters.AddWithValue(payloadJson);
        await cmd.ExecuteNonQueryAsync(ct);

        return new PythonMatrixResult(
            SiteKey: siteKey,
            Operation: operation,
            Success: success,
            StatusCode: (int)resp.StatusCode,
            ResponseJson: string.IsNullOrWhiteSpace(body) ? "{}" : body,
            Error: success ? null : $"HTTP {(int)resp.StatusCode}",
            ProcessedAt: DateTime.UtcNow);
    }

    // ── Health ─────────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<HubHealthResponse> GetHealthAsync(CancellationToken ct = default)
    {
        bool pgOk;
        try
        {
            await using var cmd = pgSource.CreateCommand("SELECT 1");
            await cmd.ExecuteScalarAsync(ct);
            pgOk = true;
        }
        catch { pgOk = false; }

        var allSites = await GetAllSitesAsync(ct);

        return new HubHealthResponse(
            Ok: pgOk,
            HubVersion: HubVersion,
            RegisteredSites: allSites.Count,
            ActiveSites: allSites.Count(s => s.IsActive),
            CheckedAt: DateTime.UtcNow);
    }

    // ── Event dispatch to Postgres ─────────────────────────────────────────────

    private async Task DispatchEventToPostgresAsync(string eventId, CrossSiteEvent evt, CancellationToken ct)
    {
        try
        {
            // Route event type to appropriate Postgres write
            await (evt.EventType switch
            {
                CrossSiteEventTypes.ArticlePublished   => HandleArticlePublishedAsync(evt, ct),
                CrossSiteEventTypes.StreamStarted      => HandleStreamStartedAsync(evt, ct),
                CrossSiteEventTypes.PasswordRotated    => HandlePasswordRotatedAsync(evt, ct),
                _                                      => HandleGenericEventAsync(evt, ct)
            });

            await D1ExecuteAsync(
                $"UPDATE cross_site_events SET status='processed', processed_at='{DateTime.UtcNow:o}' WHERE id='{eventId}'", ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "[Hub] Failed to dispatch event {EventId}", eventId);
            await D1ExecuteAsync(
                $"UPDATE cross_site_events SET status='error', error='{Esc(ex.Message)}' WHERE id='{eventId}'", ct);
        }
    }

    // ── Per-event-type Postgres handlers (expand per site's needs) ─────────────

    private async Task HandleArticlePublishedAsync(CrossSiteEvent evt, CancellationToken ct)
    {
        // Log journalism event to Postgres for cross-site search / AI training
        await using var cmd = pgSource.CreateCommand("""
            INSERT INTO cross_site_journal_log (source_site, event_type, payload_json, created_at)
            VALUES ($1, $2, $3, NOW())
            ON CONFLICT DO NOTHING
            """);
        cmd.Parameters.AddWithValue(evt.SourceSite);
        cmd.Parameters.AddWithValue(evt.EventType);
        cmd.Parameters.AddWithValue(evt.PayloadJson);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task HandleStreamStartedAsync(CrossSiteEvent evt, CancellationToken ct)
    {
        await using var cmd = pgSource.CreateCommand("""
            INSERT INTO cross_site_journal_log (source_site, event_type, payload_json, created_at)
            VALUES ($1, $2, $3, NOW())
            """);
        cmd.Parameters.AddWithValue(evt.SourceSite);
        cmd.Parameters.AddWithValue(evt.EventType);
        cmd.Parameters.AddWithValue(evt.PayloadJson);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task HandlePasswordRotatedAsync(CrossSiteEvent evt, CancellationToken ct)
    {
        // Password rotated — PEA already handles Postgres update; just log the cross-site signal
        logger.LogInformation("[Hub] PEA event {Type} from {Site}", evt.EventType, evt.SourceSite);
        await Task.CompletedTask;
    }

    private async Task HandleGenericEventAsync(CrossSiteEvent evt, CancellationToken ct)
    {
        // Generic fallback — persist payload to Postgres journal
        await using var cmd = pgSource.CreateCommand("""
            INSERT INTO cross_site_journal_log (source_site, event_type, payload_json, created_at)
            VALUES ($1, $2, $3, NOW())
            """);
        cmd.Parameters.AddWithValue(evt.SourceSite);
        cmd.Parameters.AddWithValue(evt.EventType);
        cmd.Parameters.AddWithValue(evt.PayloadJson);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ── D1 helpers ─────────────────────────────────────────────────────────────

    private async Task D1ExecuteAsync(string sql, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, _d1BaseUrl)
        {
            Content = JsonContent.Create(new { sql }),
            Headers = { { "Authorization", $"Bearer {_d1Token}" } }
        };
        (await http.SendAsync(req, ct)).EnsureSuccessStatusCode();
    }

    private async Task<IReadOnlyList<Dictionary<string, object?>>> D1QueryAsync(string sql, CancellationToken ct)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, _d1BaseUrl)
        {
            Content = JsonContent.Create(new { sql }),
            Headers = { { "Authorization", $"Bearer {_d1Token}" } }
        };
        var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadFromJsonAsync<D1Resp>(cancellationToken: ct);
        return body?.Result?.FirstOrDefault()?.Results?
            .Select(r => r as Dictionary<string, object?> ?? new Dictionary<string, object?>())
            .ToList() ?? [];
    }

    private sealed record D1Resp(bool Success, D1Result[]? Result);
    private sealed record D1Result(object[]? Results);

    // ── Static helpers ─────────────────────────────────────────────────────────

    private static SiteStatus MapSiteStatus(Dictionary<string, object?> r) => new(
        SiteKey: r["site_key"]?.ToString() ?? "",
        DisplayName: r["display_name"]?.ToString() ?? "",
        BaseUrl: r["base_url"]?.ToString() ?? "",
        IsActive: Convert.ToInt32(r.GetValueOrDefault("is_active", 1)) == 1,
        LastSeenAt: r.GetValueOrDefault("last_seen_at") is string s && !string.IsNullOrEmpty(s)
            ? DateTime.TryParse(s, out var d) ? d.ToUniversalTime() : null : null,
        Capabilities: r.GetValueOrDefault("capabilities") is string caps
            ? JsonSerializer.Deserialize<List<string>>(caps) ?? []
            : []);

    private static bool VerifyApiKey(string raw, string storedHash)
    {
        // Simple SHA256 hash comparison — upgrade to PBKDF2 in production
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLower();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(hash),
            Encoding.UTF8.GetBytes(storedHash.ToLower()));
    }

    private static string Esc(string? s) => (s ?? string.Empty).Replace("'", "''");
}
