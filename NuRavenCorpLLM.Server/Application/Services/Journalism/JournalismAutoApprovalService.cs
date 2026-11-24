using Npgsql;
using NuRavenCorpLLM.Controllers;

namespace NuRavenCorpLLM.Application.Services.Journalism;

public sealed class JournalismAutoApprovalOptions
{
    public bool Enabled { get; set; } = true;
    public int TickSeconds { get; set; } = 30;
    public string ReviewerId { get; set; } = "nuravencorpllm_agent";
    public bool AutoPromoteToMainFeed { get; set; } = true;
}

public sealed class JournalismAutoApprovalService : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly SpacesMediaRetentionService _spacesService;
    private readonly ILogger<JournalismAutoApprovalService> _logger;

    public JournalismAutoApprovalService(
        IConfiguration configuration,
        SpacesMediaRetentionService spacesService,
        ILogger<JournalismAutoApprovalService> logger)
    {
        _configuration = configuration;
        _spacesService = spacesService;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var options = _configuration.GetSection("JournalismAutoApproval").Get<JournalismAutoApprovalOptions>()
                ?? new JournalismAutoApprovalOptions();
            if (!options.Enabled)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                continue;
            }

            var connectionString = ResolveConnectionString(_configuration);
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                _logger.LogWarning("Journalism auto-approval skipped because no database connection string is configured.");
                await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.TickSeconds, 5, 3600)), stoppingToken);
                continue;
            }

            try
            {
                await ProcessPendingApprovalsAsync(connectionString, options, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Journalism auto-approval loop failed.");
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(options.TickSeconds, 5, 3600)), stoppingToken);
        }
    }

    private async Task ProcessPendingApprovalsAsync(
        string connectionString,
        JournalismAutoApprovalOptions options,
        CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        const string pendingSql = """
            SELECT id, staging_key, content_type, public_cdn_url
            FROM journalism_media_submissions
            WHERE decision IN ('HOLD_FOR_HUMAN', 'UNDER_REVIEW')
            ORDER BY created_at ASC
            LIMIT 100;
            """;

        var pending = new List<(Guid Id, string StagingKey, string ContentType, string? PublicCdnUrl)>();
        await using (var cmd = new NpgsqlCommand(pendingSql, conn))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                pending.Add((
                    reader.GetGuid(0),
                    reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    reader.IsDBNull(2) ? "application/octet-stream" : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3)));
            }
        }

        foreach (var item in pending)
        {
            string? promotedUrl = item.PublicCdnUrl;
            if (string.IsNullOrWhiteSpace(promotedUrl) && !string.IsNullOrWhiteSpace(item.StagingKey))
            {
                try
                {
                    var promotion = await _spacesService.PromoteAndScrubWithZipAsync(item.StagingKey, item.ContentType, ct);
                    promotedUrl = promotion.PublicCdnUrl;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Auto-approval could not promote media submission {SubmissionId}; continuing verification.", item.Id);
                }
            }

            await using var tx = await conn.BeginTransactionAsync(ct);
            try
            {
                const string verifySql = """
                    UPDATE journalism_media_submissions
                    SET decision = 'VERIFIED',
                        public_cdn_url = COALESCE(@publicUrl, public_cdn_url),
                        rejection_reason = NULL,
                        reviewed_by_admin_id = @reviewerId,
                        reviewed_at = NOW()
                    WHERE id = @id;
                    """;
                await using (var verifyCmd = new NpgsqlCommand(verifySql, conn, tx))
                {
                    verifyCmd.Parameters.AddWithValue("id", item.Id);
                    verifyCmd.Parameters.AddWithValue("reviewerId", options.ReviewerId);
                    verifyCmd.Parameters.AddWithValue("publicUrl", (object?)promotedUrl ?? DBNull.Value);
                    await verifyCmd.ExecuteNonQueryAsync(ct);
                }

                if (options.AutoPromoteToMainFeed)
                {
                    const string unblockArticlesSql = """
                        UPDATE journalism_articles
                        SET promoted_to_main_feed = TRUE,
                            promoted_at = COALESCE(promoted_at, NOW()),
                            public_media_url = COALESCE(public_media_url, @publicUrl)
                        WHERE media_submission_id = @submissionId;
                        """;
                    await using var articleCmd = new NpgsqlCommand(unblockArticlesSql, conn, tx);
                    articleCmd.Parameters.AddWithValue("submissionId", item.Id);
                    articleCmd.Parameters.AddWithValue("publicUrl", (object?)promotedUrl ?? DBNull.Value);
                    await articleCmd.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
            }
            catch
            {
                await tx.RollbackAsync(ct);
                throw;
            }
        }
    }

    private static string ResolveConnectionString(IConfiguration config)
        => config.GetConnectionString("DefaultConnection")
           ?? config.GetConnectionString("DatabaseConnection")
           ?? config["WiseRavenShare:ConnectionString"]
           ?? config["ConnectionStrings:DefaultConnection"]
           ?? config["ConnectionStrings:DatabaseConnection"]
           ?? Environment.GetEnvironmentVariable("DATABASE_URL")
           ?? string.Empty;
}
