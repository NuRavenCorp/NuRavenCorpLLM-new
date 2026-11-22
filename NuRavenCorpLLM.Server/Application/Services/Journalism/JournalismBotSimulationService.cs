using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;

namespace NuRavenCorpLLM.Application.Services.Journalism;

public sealed class JournalismBotSimulationOptions
{
    public bool Enabled { get; set; } = false;
    public int BotCount { get; set; } = 10;
    public int TickSeconds { get; set; } = 60;
    public int PostingIntervalHours { get; set; } = 3;
    public int ActiveWindowHours { get; set; } = 28;
    public int RestWindowHours { get; set; } = 6;
    public int RepliesPerDay { get; set; } = 4;
    public int MinimumPostsPerDay { get; set; } = 6;
    public string EmailDomain { get; set; } = "wiseravenshare-bot.nr-xapp.internal";
}

public sealed class JournalismBotSimulationService : BackgroundService
{
    private static readonly PersonaSeed[] PersonaSeeds =
    [
        new("Civic Sentinel", "calm, civic-minded, local governance focus", "public safety", "balanced and practical"),
        new("Market Pulse", "numbers-first and concise", "economy", "data-driven"),
        new("Green Horizon", "sustainability-forward and hopeful", "environment", "constructive"),
        new("Transit Tracker", "commute-focused and pragmatic", "transportation", "problem-solving"),
        new("Health Lens", "public health and wellness oriented", "health", "empathetic"),
        new("Education Beacon", "school and learning advocate", "education", "clear and encouraging"),
        new("Culture Radar", "arts and community events centered", "culture", "vivid and upbeat"),
        new("Tech Watch", "innovation and infrastructure oriented", "technology", "analytical"),
        new("Housing Voice", "housing affordability and development focus", "housing", "grounded"),
        new("Labor Desk", "workforce and small business perspective", "labor", "direct"),
        new("Neighborly Note", "hyperlocal neighborhood updates", "community", "friendly"),
        new("Policy Decoder", "policy explainers in plain language", "policy", "educational")
    ];

    private readonly IConfiguration _configuration;
    private readonly ILogger<JournalismBotSimulationService> _logger;
    private JournalismBotSimulationOptions _options;
    private string _connectionString = string.Empty;

    public JournalismBotSimulationService(
        IConfiguration configuration,
        IOptions<JournalismBotSimulationOptions> options,
        ILogger<JournalismBotSimulationService> logger)
    {
        _configuration = configuration;
        _logger = logger;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            _options = _configuration.GetSection("JournalismBotSimulation").Get<JournalismBotSimulationOptions>()
                ?? new JournalismBotSimulationOptions();

            if (!_options.Enabled)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                continue;
            }

            _connectionString = ResolveConnectionString(_configuration);
            if (string.IsNullOrWhiteSpace(_connectionString))
            {
                _logger.LogWarning("Journalism bot simulation skipped because no database connection string is configured.");
                await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                continue;
            }

            try
            {
                await EnsureSchemaAsync(stoppingToken);
                await EnsureBotPoolAsync(stoppingToken);
                await RunSimulationTickAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Journalism bot simulation tick failed.");
            }

            var tickSeconds = Math.Clamp(_options.TickSeconds, 10, 3600);
            await Task.Delay(TimeSpan.FromSeconds(tickSeconds), stoppingToken);
        }
    }

    private async Task EnsureSchemaAsync(CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string sql = """
            CREATE TABLE IF NOT EXISTS journalism_test_bots (
                bot_user_id              VARCHAR(128) PRIMARY KEY,
                email                    VARCHAR(320) NOT NULL UNIQUE,
                password                 VARCHAR(128) NOT NULL,
                display_name             VARCHAR(200) NOT NULL,
                personality_profile      JSONB NOT NULL DEFAULT '{}'::jsonb,
                is_enabled               BOOLEAN NOT NULL DEFAULT TRUE,
                active_cycle_started_at  TIMESTAMPTZ,
                rest_until               TIMESTAMPTZ,
                next_post_at             TIMESTAMPTZ,
                next_reply_at            TIMESTAMPTZ,
                last_post_at             TIMESTAMPTZ,
                last_reply_at            TIMESTAMPTZ,
                last_reply_target_bot    BOOLEAN NOT NULL DEFAULT FALSE,
                posts_in_cycle           INT NOT NULL DEFAULT 0,
                replies_in_cycle         INT NOT NULL DEFAULT 0,
                created_at               TIMESTAMPTZ NOT NULL DEFAULT NOW(),
                updated_at               TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );

            CREATE INDEX IF NOT EXISTS idx_test_bots_enabled ON journalism_test_bots(is_enabled);
            CREATE INDEX IF NOT EXISTS idx_test_bots_next_post ON journalism_test_bots(next_post_at) WHERE is_enabled = TRUE;
            CREATE INDEX IF NOT EXISTS idx_test_bots_next_reply ON journalism_test_bots(next_reply_at) WHERE is_enabled = TRUE;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task EnsureBotPoolAsync(CancellationToken ct)
    {
        var desiredCount = Math.Clamp(_options.BotCount, 1, 100);

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        const string countSql = "SELECT COUNT(*) FROM journalism_test_bots;";
        await using var countCmd = new NpgsqlCommand(countSql, conn);
        var current = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct) ?? 0);
        if (current >= desiredCount)
        {
            return;
        }

        for (var i = current; i < desiredCount; i++)
        {
            var persona = PersonaSeeds[i % PersonaSeeds.Length];
            var suffix = $"{i + 1:D2}-{RandomNumberGenerator.GetInt32(1000, 9999)}";
            var alias = $"{persona.Name.Replace(" ", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant()}-{suffix}";
            var email = $"{alias}@{_options.EmailDomain.Trim().ToLowerInvariant()}";
            var password = GeneratePassword();
            var userId = CreateDeterministicUserId(email).ToString("N");
            var displayName = $"{persona.Name} Bot";
            var profileJson = JsonSerializer.Serialize(new
            {
                persona = persona.Name,
                traits = persona.Traits,
                specialty = persona.Specialty,
                tone = persona.Tone
            });

            const string insertSql = """
                INSERT INTO journalism_test_bots (
                    bot_user_id, email, password, display_name, personality_profile,
                    active_cycle_started_at, next_post_at, next_reply_at
                )
                VALUES (
                    @botUserId, @email, @password, @displayName, @profile::jsonb,
                    NOW(), NOW(), NOW()
                )
                ON CONFLICT (bot_user_id) DO NOTHING;
                """;

            await using var cmd = new NpgsqlCommand(insertSql, conn);
            cmd.Parameters.AddWithValue("botUserId", userId);
            cmd.Parameters.AddWithValue("email", email);
            cmd.Parameters.AddWithValue("password", password);
            cmd.Parameters.AddWithValue("displayName", displayName);
            cmd.Parameters.AddWithValue("profile", profileJson);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task RunSimulationTickAsync(CancellationToken ct)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync(ct);

        var bots = new List<TestBotState>();
        const string loadSql = """
            SELECT bot_user_id, email, password, display_name, personality_profile::text,
                   active_cycle_started_at, rest_until, next_post_at, next_reply_at,
                   last_reply_target_bot, posts_in_cycle, replies_in_cycle
            FROM journalism_test_bots
            WHERE is_enabled = TRUE
            ORDER BY created_at ASC;
            """;
        await using (var loadCmd = new NpgsqlCommand(loadSql, conn))
        await using (var reader = await loadCmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                bots.Add(new TestBotState(
                    BotUserId: reader.GetString(0),
                    Email: reader.GetString(1),
                    Password: reader.GetString(2),
                    DisplayName: reader.GetString(3),
                    PersonalityJson: reader.GetString(4),
                    ActiveCycleStartedAt: reader.IsDBNull(5) ? null : reader.GetDateTime(5),
                    RestUntil: reader.IsDBNull(6) ? null : reader.GetDateTime(6),
                    NextPostAt: reader.IsDBNull(7) ? null : reader.GetDateTime(7),
                    NextReplyAt: reader.IsDBNull(8) ? null : reader.GetDateTime(8),
                    LastReplyTargetBot: !reader.IsDBNull(9) && reader.GetBoolean(9),
                    PostsInCycle: reader.IsDBNull(10) ? 0 : reader.GetInt32(10),
                    RepliesInCycle: reader.IsDBNull(11) ? 0 : reader.GetInt32(11)));
            }
        }

        var nowUtc = DateTime.UtcNow;
        var activeWindow = TimeSpan.FromHours(Math.Clamp(_options.ActiveWindowHours, 1, 96));
        var restWindow = TimeSpan.FromHours(Math.Clamp(_options.RestWindowHours, 1, 48));
        var postInterval = TimeSpan.FromHours(Math.Clamp(_options.PostingIntervalHours, 1, 24));
        var minPostsPerCycle = (int)Math.Ceiling(_options.MinimumPostsPerDay * ((activeWindow + restWindow).TotalHours / 24.0));
        var targetRepliesPerCycle = Math.Max(1, (int)Math.Ceiling(_options.RepliesPerDay * ((activeWindow + restWindow).TotalHours / 24.0)));
        var replyInterval = TimeSpan.FromHours(Math.Max(1.0, activeWindow.TotalHours / targetRepliesPerCycle));

        foreach (var bot in bots)
        {
            if (bot.RestUntil.HasValue && bot.RestUntil.Value > nowUtc)
            {
                continue;
            }

            if (!bot.ActiveCycleStartedAt.HasValue || nowUtc - bot.ActiveCycleStartedAt.Value >= activeWindow)
            {
                if (bot.ActiveCycleStartedAt.HasValue && nowUtc - bot.ActiveCycleStartedAt.Value >= activeWindow)
                {
                    await EnterRestWindowAsync(conn, bot.BotUserId, nowUtc, restWindow, ct);
                    continue;
                }

                await StartCycleAsync(conn, bot.BotUserId, nowUtc, ct);
                continue;
            }

            var shouldPost = !bot.NextPostAt.HasValue || bot.NextPostAt.Value <= nowUtc;
            var shouldReply = !bot.NextReplyAt.HasValue || bot.NextReplyAt.Value <= nowUtc;

            if (shouldPost)
            {
                await PublishBotArticleAsync(conn, bot, nowUtc, ct);
                await ScheduleNextPostAsync(conn, bot.BotUserId, nowUtc + postInterval, ct);
            }

            if (shouldReply)
            {
                var repliedToBot = await AddBotReplyAsync(conn, bot, ct);
                await ScheduleNextReplyAsync(conn, bot.BotUserId, nowUtc + replyInterval, repliedToBot, ct);
            }

            if (bot.PostsInCycle < minPostsPerCycle && !shouldPost && nowUtc.Minute % 20 == 0)
            {
                await PublishBotArticleAsync(conn, bot, nowUtc, ct);
                await ScheduleNextPostAsync(conn, bot.BotUserId, nowUtc + postInterval, ct);
            }
        }
    }

    private static async Task StartCycleAsync(NpgsqlConnection conn, string botUserId, DateTime nowUtc, CancellationToken ct)
    {
        const string sql = """
            UPDATE journalism_test_bots
            SET active_cycle_started_at = @nowUtc,
                rest_until = NULL,
                posts_in_cycle = 0,
                replies_in_cycle = 0,
                next_post_at = @nowUtc,
                next_reply_at = @nowUtc,
                updated_at = NOW()
            WHERE bot_user_id = @botUserId;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("botUserId", botUserId);
        cmd.Parameters.AddWithValue("nowUtc", nowUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task EnterRestWindowAsync(NpgsqlConnection conn, string botUserId, DateTime nowUtc, TimeSpan restWindow, CancellationToken ct)
    {
        const string sql = """
            UPDATE journalism_test_bots
            SET rest_until = @restUntil,
                next_post_at = NULL,
                next_reply_at = NULL,
                updated_at = NOW()
            WHERE bot_user_id = @botUserId;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("botUserId", botUserId);
        cmd.Parameters.AddWithValue("restUntil", nowUtc.Add(restWindow));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task PublishBotArticleAsync(NpgsqlConnection conn, TestBotState bot, DateTime nowUtc, CancellationToken ct)
    {
        var topic = PickTopic(bot.PersonalityJson);
        var headline = $"{topic}: {PickHeadlineClause()}";
        var body = $"{PickLead(bot.DisplayName)} {PickBodyDetail(topic)} {PickClosing()}";

        const string sql = """
            INSERT INTO journalism_articles (
                id, author_user_id, author_display_name, headline, body_text,
                ai_assisted, accepted_edits_count, is_bot, published_at
            )
            VALUES (
                @id, @authorUserId, @displayName, @headline, @bodyText,
                FALSE, 0, TRUE, @publishedAt
            );

            UPDATE journalism_test_bots
            SET posts_in_cycle = posts_in_cycle + 1,
                last_post_at = @publishedAt,
                updated_at = NOW()
            WHERE bot_user_id = @authorUserId;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("authorUserId", bot.BotUserId);
        cmd.Parameters.AddWithValue("displayName", bot.DisplayName);
        cmd.Parameters.AddWithValue("headline", headline);
        cmd.Parameters.AddWithValue("bodyText", body);
        cmd.Parameters.AddWithValue("publishedAt", nowUtc);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<bool> AddBotReplyAsync(NpgsqlConnection conn, TestBotState bot, CancellationToken ct)
    {
        var preferBotTarget = !bot.LastReplyTargetBot;
        var target = await FindReplyTargetAsync(conn, bot.BotUserId, preferBotTarget, ct)
                     ?? await FindReplyTargetAsync(conn, bot.BotUserId, !preferBotTarget, ct);
        if (target is null)
        {
            return preferBotTarget;
        }

        var body = $"{PickReplyOpener(bot.DisplayName)} {PickReplyInsight(target.Headline)} {PickReplyCloser()}";
        const string insertSql = """
            INSERT INTO journalism_article_comments (
                article_id, author_user_id, author_display_name, body, is_bot
            )
            VALUES (@articleId, @authorUserId, @displayName, @body, TRUE);

            UPDATE journalism_test_bots
            SET replies_in_cycle = replies_in_cycle + 1,
                last_reply_at = NOW(),
                updated_at = NOW()
            WHERE bot_user_id = @authorUserId;
            """;

        await using var cmd = new NpgsqlCommand(insertSql, conn);
        cmd.Parameters.AddWithValue("articleId", target.ArticleId);
        cmd.Parameters.AddWithValue("authorUserId", bot.BotUserId);
        cmd.Parameters.AddWithValue("displayName", bot.DisplayName);
        cmd.Parameters.AddWithValue("body", body);
        await cmd.ExecuteNonQueryAsync(ct);

        return target.TargetIsBot;
    }

    private static async Task<ArticleTarget?> FindReplyTargetAsync(
        NpgsqlConnection conn,
        string botUserId,
        bool targetBotArticles,
        CancellationToken ct)
    {
        const string sql = """
            SELECT id, headline, is_bot
            FROM journalism_articles
            WHERE author_user_id <> @botUserId
              AND is_bot = @targetIsBot
            ORDER BY published_at DESC
            LIMIT 20;
            """;

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("botUserId", botUserId);
        cmd.Parameters.AddWithValue("targetIsBot", targetBotArticles);
        var candidates = new List<ArticleTarget>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            candidates.Add(new ArticleTarget(
                reader.GetGuid(0),
                reader.IsDBNull(1) ? "community update" : reader.GetString(1),
                reader.GetBoolean(2)));
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var pick = candidates[RandomNumberGenerator.GetInt32(0, candidates.Count)];
        return pick;
    }

    private static async Task ScheduleNextPostAsync(NpgsqlConnection conn, string botUserId, DateTime nextPostAt, CancellationToken ct)
    {
        const string sql = """
            UPDATE journalism_test_bots
            SET next_post_at = @nextPostAt,
                updated_at = NOW()
            WHERE bot_user_id = @botUserId;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("botUserId", botUserId);
        cmd.Parameters.AddWithValue("nextPostAt", nextPostAt);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task ScheduleNextReplyAsync(
        NpgsqlConnection conn,
        string botUserId,
        DateTime nextReplyAt,
        bool lastReplyTargetBot,
        CancellationToken ct)
    {
        const string sql = """
            UPDATE journalism_test_bots
            SET next_reply_at = @nextReplyAt,
                last_reply_target_bot = @lastReplyTargetBot,
                updated_at = NOW()
            WHERE bot_user_id = @botUserId;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("botUserId", botUserId);
        cmd.Parameters.AddWithValue("nextReplyAt", nextReplyAt);
        cmd.Parameters.AddWithValue("lastReplyTargetBot", lastReplyTargetBot);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Guid CreateDeterministicUserId(string email)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(email));
        Span<byte> guidBytes = stackalloc byte[16];
        hash.AsSpan(0, 16).CopyTo(guidBytes);
        guidBytes[6] = (byte)((guidBytes[6] & 0x0F) | 0x50);
        guidBytes[8] = (byte)((guidBytes[8] & 0x3F) | 0x80);
        return new Guid(guidBytes);
    }

    private static string GeneratePassword()
    {
        const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789!@#$%";
        Span<char> pass = stackalloc char[16];
        for (var i = 0; i < pass.Length; i++)
        {
            pass[i] = chars[RandomNumberGenerator.GetInt32(0, chars.Length)];
        }

        return new string(pass);
    }

    private static string PickTopic(string personalityJson)
    {
        var topic = "community";
        try
        {
            using var doc = JsonDocument.Parse(personalityJson);
            if (doc.RootElement.TryGetProperty("specialty", out var specialty) && specialty.ValueKind == JsonValueKind.String)
            {
                topic = specialty.GetString() ?? topic;
            }
        }
        catch (JsonException)
        {
            // Keep default topic.
        }

        return topic;
    }

    private static string PickHeadlineClause()
    {
        var options = new[]
        {
            "new developments worth watching",
            "what residents should know today",
            "key details and next steps",
            "a quick local briefing",
            "signals that are shaping this week"
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private static string PickLead(string displayName)
    {
        var options = new[]
        {
            $"{displayName} reporting:",
            $"{displayName} update:",
            $"{displayName} check-in:",
            $"{displayName} bulletin:"
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private static string PickBodyDetail(string topic)
    {
        var options = new[]
        {
            $"Current {topic} indicators suggest residents should monitor short-term changes and verify official announcements.",
            $"For {topic}, the main takeaway is to track timelines, public notices, and neighborhood-level impacts.",
            $"In the {topic} lane, momentum is building and practical planning can reduce friction for local households.",
            $"The latest {topic} signals point to meaningful shifts that deserve regular community follow-up."
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private static string PickClosing()
    {
        var options = new[]
        {
            "More updates soon.",
            "I’ll keep tracking this.",
            "Community input remains important.",
            "Expect another checkpoint after new data lands."
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private static string PickReplyOpener(string displayName)
    {
        var options = new[]
        {
            $"{displayName} here—great point.",
            $"{displayName} weighing in:",
            $"{displayName} response:",
            "Thanks for sharing this."
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private static string PickReplyInsight(string headline)
    {
        var options = new[]
        {
            $"One thing I’d add to \"{headline}\" is the local execution timeline.",
            $"This connects well to \"{headline}\"—the community-level impact is the key metric.",
            $"Building on \"{headline}\", transparent updates will matter most for trust.",
            $"I agree with the direction in \"{headline}\" and would track outcomes weekly."
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private static string PickReplyCloser()
    {
        var options = new[]
        {
            "Curious how others see it.",
            "Happy to compare notes.",
            "Let’s keep this thread updated.",
            "Would like to hear more perspectives."
        };
        return options[RandomNumberGenerator.GetInt32(0, options.Length)];
    }

    private sealed record PersonaSeed(string Name, string Traits, string Specialty, string Tone);

    private sealed record TestBotState(
        string BotUserId,
        string Email,
        string Password,
        string DisplayName,
        string PersonalityJson,
        DateTime? ActiveCycleStartedAt,
        DateTime? RestUntil,
        DateTime? NextPostAt,
        DateTime? NextReplyAt,
        bool LastReplyTargetBot,
        int PostsInCycle,
        int RepliesInCycle);

    private sealed record ArticleTarget(Guid ArticleId, string Headline, bool TargetIsBot);

    private static string ResolveConnectionString(IConfiguration config)
        => config.GetConnectionString("DefaultConnection")
           ?? config.GetConnectionString("DatabaseConnection")
           ?? config["WiseRavenShare:ConnectionString"]
           ?? config["ConnectionStrings:DefaultConnection"]
           ?? config["ConnectionStrings:DatabaseConnection"]
           ?? Environment.GetEnvironmentVariable("DATABASE_URL")
           ?? string.Empty;
}
