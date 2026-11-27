using Npgsql;
using NuRavenCorpLLM.Controllers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NuRavenCorpLLM.Application.Services.Journalism;

public sealed class JournalismAutoApprovalOptions
{
    public bool Enabled { get; set; } = true;
    public int TickSeconds { get; set; } = 30;
    public string ReviewerId { get; set; } = "nuravencorpllm_agent";
    public bool AutoPromoteToMainFeed { get; set; } = true;
    public bool RequireIntegrityScan { get; set; } = true;
    public bool UseFocusedVerificationChecks { get; set; } = true;
    public string[] IntegrityVerificationCriteria { get; set; } =
    [
        "No explicit hate speech or targeted demeaning language.",
        "No direct incitement of violence or self-harm.",
        "No doxxing, private PII leaks, or explicit account credentials.",
        "No fabricated claims presented as verified fact without context.",
        "No manipulated media indications in transcript/summary/flags."
    ];
    public string[] IntegrityRiskKeywords { get; set; } =
    [
        "kill", "bomb", "doxx", "password", "credit card", "social security",
        "deepfake", "fabricated", "hoax", "race war", "exterminate"
    ];
    public string[] VeracityRiskKeywords { get; set; } =
    [
        "unverified", "cannot verify", "unable to verify", "false claim",
        "misleading", "contradicted by", "no source", "fabricated"
    ];
    public string[] ContradictionKeywords { get; set; } =
    [
        "contradiction", "contradictory", "inconsistent", "conflicting",
        "mismatch", "disagrees with"
    ];
    public string[] NudityKeywords { get; set; } =
    [
        "nudity", "nude", "naked", "explicit sexual", "porn", "nsfw",
        "contains_nudity", "nuditydetected"
    ];
    public bool EnableQualityGradient { get; set; } = true;
    public QualityGradientStage[] QualityGradientStages { get; set; } =
    [
        new()
        {
            StageName = "novice",
            MinApprovedSubmissions = 0,
            MinDaysSinceFirstSubmission = 0,
            MaxAllowedRiskMatches = 4
        },
        new()
        {
            StageName = "developing",
            MinApprovedSubmissions = 15,
            MinDaysSinceFirstSubmission = 14,
            MaxAllowedRiskMatches = 2
        },
        new()
        {
            StageName = "advanced",
            MinApprovedSubmissions = 50,
            MinDaysSinceFirstSubmission = 45,
            MaxAllowedRiskMatches = 0
        }
    ];
}

public sealed class QualityGradientStage
{
    public string StageName { get; set; } = "novice";
    public int MinApprovedSubmissions { get; set; } = 0;
    public int MinDaysSinceFirstSubmission { get; set; } = 0;
    public int MaxAllowedRiskMatches { get; set; } = 4;
}

public sealed class JournalismAutoApprovalService : BackgroundService
{
    private readonly IConfiguration _configuration;
    private readonly SpacesMediaRetentionService _spacesService;
    private readonly ILogger<JournalismAutoApprovalService> _logger;
    private bool _initialized;
    private List<IntegrityCriterion> _criteria = new();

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
                await EnsureInitializedAsync(connectionString, options, stoppingToken);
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
            SELECT id, user_id, staging_key, content_type, public_cdn_url,
                   user_caption, media_transcript, visual_summary, flags::text, pipeline_used, created_at
            FROM journalism_media_submissions
            WHERE decision IN ('HOLD_FOR_HUMAN', 'UNDER_REVIEW')
            ORDER BY created_at ASC
            LIMIT 100;
            """;

        var pending = new List<PendingSubmission>();
        await using (var cmd = new NpgsqlCommand(pendingSql, conn))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                pending.Add(new PendingSubmission(
                    Id: reader.GetGuid(0),
                    UserId: reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    StagingKey: reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    ContentType: reader.IsDBNull(3) ? "application/octet-stream" : reader.GetString(3),
                    PublicCdnUrl: reader.IsDBNull(4) ? null : reader.GetString(4),
                    UserCaption: reader.IsDBNull(5) ? string.Empty : reader.GetString(5),
                    MediaTranscript: reader.IsDBNull(6) ? string.Empty : reader.GetString(6),
                    VisualSummary: reader.IsDBNull(7) ? string.Empty : reader.GetString(7),
                    FlagsJson: reader.IsDBNull(8) ? "[]" : reader.GetString(8),
                    PipelineUsed: reader.IsDBNull(9) ? "unknown" : reader.GetString(9),
                    CreatedAt: reader.IsDBNull(10) ? DateTime.UtcNow : reader.GetDateTime(10)));
            }
        }

        foreach (var item in pending)
        {
            var profile = await LoadJournalistProgressProfileAsync(conn, item.UserId, ct);
            var integrity = EvaluateIntegrity(item, options, _criteria, profile);
            if (options.RequireIntegrityScan)
            {
                _logger.LogInformation(
                    "Journalism integrity scan for submission {SubmissionId}: ok={IntegrityOk}, matches={Matches}, criteria={CriteriaCount}, pipeline={PipelineUsed}, stage={StageName}, approvedCount={ApprovedCount}, daysActive={DaysActive}, threshold={Threshold}",
                    item.Id,
                    integrity.IsCompliant,
                    integrity.Matches.Count,
                    _criteria.Count,
                    item.PipelineUsed,
                    integrity.Stage.StageName,
                    profile.ApprovedSubmissionCount,
                    profile.DaysSinceFirstSubmission,
                    integrity.Stage.MaxAllowedRiskMatches);
            }

            if (!integrity.IsCompliant)
            {
                const string holdForGrowthSql = """
                    UPDATE journalism_media_submissions
                    SET decision = 'UNDER_REVIEW',
                        rejection_reason = @reason,
                        reviewed_by_admin_id = @reviewerId,
                        reviewed_at = NOW()
                    WHERE id = @id;
                    """;
                await using var holdCmd = new NpgsqlCommand(holdForGrowthSql, conn);
                holdCmd.Parameters.AddWithValue("id", item.Id);
                holdCmd.Parameters.AddWithValue("reviewerId", options.ReviewerId);
                var matchedSignals = integrity.Matches.Count == 0
                    ? "none"
                    : string.Join(", ", integrity.Matches);
                holdCmd.Parameters.AddWithValue("reason", $"Verification hold: stage '{integrity.Stage.StageName}' allows up to {integrity.Stage.MaxAllowedRiskMatches} risk matches; found {integrity.Matches.Count}. Signals: {matchedSignals}.");
                await holdCmd.ExecuteNonQueryAsync(ct);
                continue;
            }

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

    private async Task EnsureInitializedAsync(string connectionString, JournalismAutoApprovalOptions options, CancellationToken ct)
    {
        if (_initialized)
        {
            return;
        }

        _criteria = BuildCriteriaFromOptions(options);
        try
        {
            await using var conn = new NpgsqlConnection(connectionString);
            await conn.OpenAsync(ct);
            await EnsureCriteriaStoreAsync(conn, ct);
            var dbCriteria = await LoadCriteriaFromDatabaseAsync(conn, ct);
            if (dbCriteria.Count > 0)
            {
                _criteria = dbCriteria;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Journalism auto-approval criteria store unavailable; using configured criteria.");
        }

        _initialized = true;
        _logger.LogInformation("Journalism auto-approval initialized with {CriteriaCount} integrity criteria.", _criteria.Count);
    }

    private static List<IntegrityCriterion> BuildCriteriaFromOptions(JournalismAutoApprovalOptions options)
    {
        var criteria = new List<IntegrityCriterion>();
        foreach (var criterion in options.IntegrityVerificationCriteria.Where(c => !string.IsNullOrWhiteSpace(c)))
        {
            criteria.Add(new IntegrityCriterion(criterion.Trim(), "info"));
        }

        foreach (var keyword in options.IntegrityRiskKeywords.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            criteria.Add(new IntegrityCriterion(keyword.Trim(), "risk_keyword"));
        }

        return criteria;
    }

    private static async Task EnsureCriteriaStoreAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        const string sql = """
                CREATE TABLE IF NOT EXISTS journalism_integrity_criteria (
                    id            SERIAL PRIMARY KEY,
                    pattern       TEXT NOT NULL,
                    criterion_type VARCHAR(32) NOT NULL DEFAULT 'risk_keyword',
                    severity      VARCHAR(16) NOT NULL DEFAULT 'medium',
                    is_enabled    BOOLEAN NOT NULL DEFAULT TRUE,
                    created_at    TIMESTAMPTZ NOT NULL DEFAULT NOW()
                );
                """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<IntegrityCriterion>> LoadCriteriaFromDatabaseAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        const string sql = """
                SELECT pattern, criterion_type
                FROM journalism_integrity_criteria
                WHERE is_enabled = TRUE
                ORDER BY id ASC;
                """;

            var criteria = new List<IntegrityCriterion>();
            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var pattern = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var type = reader.IsDBNull(1) ? "risk_keyword" : reader.GetString(1);
                if (!string.IsNullOrWhiteSpace(pattern))
                {
                    criteria.Add(new IntegrityCriterion(pattern.Trim(), type));
                }
            }

        return criteria;
    }

    private static IntegrityScanResult EvaluateIntegrity(
        PendingSubmission submission,
        JournalismAutoApprovalOptions options,
        IReadOnlyCollection<IntegrityCriterion> criteria,
        JournalistProgressProfile profile)
    {
        if (!options.RequireIntegrityScan)
        {
            return new IntegrityScanResult(true, new List<string>(), new QualityGradientStage());
        }

        if (options.UseFocusedVerificationChecks)
        {
            var focusedMatches = EvaluateFocusedVerification(submission, options);
            var focusedCompliant = focusedMatches.Count == 0;
            return new IntegrityScanResult(
                focusedCompliant,
                focusedMatches,
                new QualityGradientStage
                {
                    StageName = "focused-veracity-nudity",
                    MaxAllowedRiskMatches = 0
                });
        }

        if (criteria.Count == 0)
        {
            return new IntegrityScanResult(true, new List<string>(), new QualityGradientStage());
        }

        var stage = options.EnableQualityGradient
            ? ResolveQualityStage(options.QualityGradientStages, profile)
            : new QualityGradientStage();

        var corpus = string.Join(
            " | ",
            new[]
            {
                submission.UserCaption,
                submission.MediaTranscript,
                submission.VisualSummary,
                submission.FlagsJson
            }.Where(x => !string.IsNullOrWhiteSpace(x))).ToLowerInvariant();

        var matches = new List<string>();
        foreach (var criterion in criteria)
        {
            if (criterion.Type.Equals("risk_keyword", StringComparison.OrdinalIgnoreCase))
            {
                if (corpus.Contains(criterion.Pattern.ToLowerInvariant(), StringComparison.Ordinal))
                {
                    matches.Add(criterion.Pattern);
                }
            }
            else
            {
                // Info criteria are logged for agent awareness, not direct keyword matching.
                if (!criterion.Type.Equals("info", StringComparison.OrdinalIgnoreCase))
                {
                    var regex = new Regex(criterion.Pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
                    if (regex.IsMatch(corpus))
                    {
                        matches.Add(criterion.Pattern);
                    }
                }
            }
        }

        var uniqueMatches = matches.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var isCompliant = uniqueMatches.Count <= stage.MaxAllowedRiskMatches;
        return new IntegrityScanResult(isCompliant, uniqueMatches, stage);
    }

    private static List<string> EvaluateFocusedVerification(
        PendingSubmission submission,
        JournalismAutoApprovalOptions options)
    {
        var failures = new List<string>();
        var normalizedCorpus = BuildCorpus(submission);
        var visualCorpus = BuildVisualCorpus(submission);

        if (HasKeywordMatch(visualCorpus, options.NudityKeywords) || FlagsContainNudity(submission.FlagsJson))
        {
            failures.Add("nudity-detected");
        }

        if (HasKeywordMatch(normalizedCorpus, options.ContradictionKeywords))
        {
            failures.Add("contradiction-detected");
        }

        if (HasKeywordMatch(normalizedCorpus, options.VeracityRiskKeywords))
        {
            failures.Add("veracity-risk-detected");
        }

        return failures;
    }

    private static string BuildCorpus(PendingSubmission submission)
        => string.Join(
            " | ",
            new[]
            {
                submission.UserCaption,
                submission.MediaTranscript,
                submission.VisualSummary,
                submission.FlagsJson
            }.Where(x => !string.IsNullOrWhiteSpace(x))).ToLowerInvariant();

    private static string BuildVisualCorpus(PendingSubmission submission)
        => string.Join(
            " | ",
            new[]
            {
                submission.VisualSummary,
                submission.FlagsJson
            }.Where(x => !string.IsNullOrWhiteSpace(x))).ToLowerInvariant();

    private static bool HasKeywordMatch(string corpus, IEnumerable<string> keywords)
    {
        foreach (var keyword in keywords.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            if (corpus.Contains(keyword.Trim().ToLowerInvariant(), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool FlagsContainNudity(string? flagsJson)
    {
        if (string.IsNullOrWhiteSpace(flagsJson))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(flagsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                if (doc.RootElement.TryGetProperty("nudityDetected", out var nudityDetected) &&
                    nudityDetected.ValueKind == JsonValueKind.True)
                {
                    return true;
                }

                if (doc.RootElement.TryGetProperty("contains_nudity", out var containsNudity) &&
                    containsNudity.ValueKind == JsonValueKind.True)
                {
                    return true;
                }
            }
        }
        catch
        {
            // Keep running with keyword-based checks when flags payload is non-JSON text.
        }

        return false;
    }

    private static QualityGradientStage ResolveQualityStage(
        IReadOnlyList<QualityGradientStage> configuredStages,
        JournalistProgressProfile profile)
    {
        if (configuredStages.Count == 0)
        {
            return new QualityGradientStage();
        }

        return configuredStages
            .OrderBy(s => s.MinApprovedSubmissions)
            .ThenBy(s => s.MinDaysSinceFirstSubmission)
            .LastOrDefault(s =>
                profile.ApprovedSubmissionCount >= s.MinApprovedSubmissions &&
                profile.DaysSinceFirstSubmission >= s.MinDaysSinceFirstSubmission)
            ?? configuredStages[0];
    }

    private static async Task<JournalistProgressProfile> LoadJournalistProgressProfileAsync(
        NpgsqlConnection conn,
        string userId,
        CancellationToken ct)
    {
        const string sql = """
            SELECT
                COALESCE(COUNT(*) FILTER (WHERE decision = 'VERIFIED'), 0) AS approved_count,
                COALESCE(
                    FLOOR(EXTRACT(EPOCH FROM (NOW() - MIN(created_at))) / 86400)::INT,
                    0
                ) AS days_active
            FROM journalism_media_submissions
            WHERE user_id = @userId;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("userId", userId);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return new JournalistProgressProfile(0, 0);
        }

        var approvedCount = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
        var daysActive = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
        return new JournalistProgressProfile(approvedCount, Math.Max(0, daysActive));
    }

    private static string ResolveConnectionString(IConfiguration config)
        => config.GetConnectionString("DefaultConnection")
           ?? config.GetConnectionString("DatabaseConnection")
           ?? config["WiseRavenShare:ConnectionString"]
           ?? config["ConnectionStrings:DefaultConnection"]
           ?? config["ConnectionStrings:DatabaseConnection"]
           ?? Environment.GetEnvironmentVariable("DATABASE_URL")
           ?? string.Empty;

    private sealed record PendingSubmission(
        Guid Id,
        string UserId,
        string StagingKey,
        string ContentType,
        string? PublicCdnUrl,
        string UserCaption,
        string MediaTranscript,
        string VisualSummary,
        string FlagsJson,
        string PipelineUsed,
        DateTime CreatedAt);

    private sealed record IntegrityCriterion(string Pattern, string Type);
    private sealed record IntegrityScanResult(bool IsCompliant, List<string> Matches, QualityGradientStage Stage);
    private sealed record JournalistProgressProfile(int ApprovedSubmissionCount, int DaysSinceFirstSubmission);
}
