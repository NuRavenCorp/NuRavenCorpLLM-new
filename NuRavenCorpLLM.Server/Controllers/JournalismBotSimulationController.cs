using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/admin/journalism/bot-simulation")]
[Authorize(Roles = "Admin,Moderator")]
public sealed class JournalismBotSimulationController : ControllerBase
{
    private readonly IConfiguration _configuration;

    public JournalismBotSimulationController(IConfiguration configuration)
    {
        _configuration = configuration;
    }

    [HttpGet("status")]
    public async Task<IActionResult> Status(CancellationToken ct)
    {
        var connectionString = ResolveConnectionString(_configuration);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Database connection is not configured." });
        }

        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);

        var bots = new List<object>();
        const string sql = """
            SELECT bot_user_id, email, password, display_name, personality_profile::text,
                   active_cycle_started_at, rest_until, next_post_at, next_reply_at,
                   posts_in_cycle, replies_in_cycle, created_at
            FROM journalism_test_bots
            ORDER BY created_at ASC;
            """;
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            bots.Add(new
            {
                botUserId = reader.GetString(0),
                email = reader.GetString(1),
                password = reader.GetString(2),
                displayName = reader.GetString(3),
                personalityProfile = reader.GetString(4),
                activeCycleStartedAt = reader.IsDBNull(5) ? (DateTime?)null : reader.GetDateTime(5),
                restUntil = reader.IsDBNull(6) ? (DateTime?)null : reader.GetDateTime(6),
                nextPostAt = reader.IsDBNull(7) ? (DateTime?)null : reader.GetDateTime(7),
                nextReplyAt = reader.IsDBNull(8) ? (DateTime?)null : reader.GetDateTime(8),
                postsInCycle = reader.IsDBNull(9) ? 0 : reader.GetInt32(9),
                repliesInCycle = reader.IsDBNull(10) ? 0 : reader.GetInt32(10),
                createdAt = reader.GetDateTime(11)
            });
        }

        var options = _configuration.GetSection("JournalismBotSimulation");
        return Ok(new
        {
            enabled = options.GetValue<bool>("Enabled"),
            botCount = options.GetValue<int>("BotCount"),
            postingIntervalHours = options.GetValue<int>("PostingIntervalHours"),
            activeWindowHours = options.GetValue<int>("ActiveWindowHours"),
            restWindowHours = options.GetValue<int>("RestWindowHours"),
            repliesPerDay = options.GetValue<int>("RepliesPerDay"),
            minimumPostsPerDay = options.GetValue<int>("MinimumPostsPerDay"),
            bots
        });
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
