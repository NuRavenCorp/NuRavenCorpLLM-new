using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.MediaAgent;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[AllowAnonymous]
[Route("agent/router")]
public sealed class AgentGatewayController : ControllerBase
{
    private static readonly IReadOnlyDictionary<string, RoutedTool> RoutedTools =
        new Dictionary<string, RoutedTool>(StringComparer.OrdinalIgnoreCase)
        {
            ["podcasts/chapter-marker"] = new(MediaPlatform.Podcast, "add_chapter_marker"),
            ["podcasts/research-note"] = new(MediaPlatform.Podcast, "display_research_note"),
            ["podcasts/clip-highlight"] = new(MediaPlatform.Podcast, "clip_highlight"),
            ["podcasts/co-host-speak"] = new(MediaPlatform.Podcast, "send_co_host_message"),
            ["podcasts/audience-qa"] = new(MediaPlatform.Podcast, "summarize_audience_qa"),
            ["podcasts/add-member"] = new(MediaPlatform.Podcast, "podcast.add_member"),
            ["podcasts/writer-ai-start"] = new(MediaPlatform.Podcast, "podcast.writer_ai_start"),
            ["podcasts/writer-ai-submit-answers"] = new(MediaPlatform.Podcast, "podcast.writer_ai_submit_answers"),
            ["podcasts/writer-ai-approve-script"] = new(MediaPlatform.Podcast, "podcast.writer_ai_approve_script"),
            ["podcasts/writer-ai-dispatch-due"] = new(MediaPlatform.Podcast, "podcast.writer_ai_dispatch_due"),

            ["karaoke/tempo"] = new(MediaPlatform.Karaoke, "karaoke.adjust_tempo"),
            ["karaoke/lyric-speed"] = new(MediaPlatform.Karaoke, "karaoke.adjust_lyric_scroll"),
            ["karaoke/queue"] = new(MediaPlatform.Karaoke, "karaoke.queue_song"),
            ["karaoke/vocal-key"] = new(MediaPlatform.Karaoke, "karaoke.adjust_key"),
            ["karaoke/audio-effect"] = new(MediaPlatform.Karaoke, "karaoke.set_audio_effects"),
            ["karaoke/score"] = new(MediaPlatform.Karaoke, "karaoke.live_scoring"),
            ["karaoke/clear-queue"] = new(MediaPlatform.Karaoke, "karaoke.clear_queue"),
            ["karaoke/stop-session"] = new(MediaPlatform.Karaoke, "karaoke.stop_session"),
            ["karaoke/transcribe-instrumental"] = new(MediaPlatform.Karaoke, "karaoke.transcribe_and_play_instrumental"),

            ["golive/overlay"] = new(MediaPlatform.GoLive, "trigger_overlay"),
            ["golive/camera"] = new(MediaPlatform.GoLive, "switch_camera"),
            ["golive/mute"] = new(MediaPlatform.GoLive, "mute_audio"),
            ["golive/blur"] = new(MediaPlatform.GoLive, "blur_video_region"),
            ["golive/filter-chat"] = new(MediaPlatform.GoLive, "filter_chat_message"),
            ["golive/audience-summary"] = new(MediaPlatform.GoLive, "push_audience_summary"),
        };

    private readonly IAgentToolRegistry _toolRegistry;
    private readonly IConfiguration _configuration;

    public AgentGatewayController(
        IAgentToolRegistry toolRegistry,
        IConfiguration configuration)
    {
        _toolRegistry = toolRegistry;
        _configuration = configuration;
    }

    [HttpGet("schemas")]
    [Produces("application/json")]
    public IActionResult GetSchemas()
    {
        var payload = Enum.GetValues<MediaPlatform>()
            .Select(platform => new
            {
                platform = PlatformName(platform),
                tools = _toolRegistry.GetTools(platform).Select(t => new
                {
                    name = t.Name,
                    description = t.Description,
                    parameters = JsonDocument.Parse(t.Parameters.RootElement.GetRawText()).RootElement
                })
            });

        return Ok(new
        {
            ok = true,
            version = "1.0",
            endpoint = "/agent/router/execute",
            schemas = payload
        });
    }

    [HttpGet("/agent/tools/schema")]
    [Produces("application/json")]
    public IActionResult GetToolsSchema() => GetSchemas();

    [HttpPost("execute")]
    [Produces("application/json")]
    public IActionResult Execute([FromBody] RouterExecuteRequest? request)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Tool))
        {
            return BadRequest(new { ok = false, message = "Field 'tool' is required." });
        }

        var keyError = ValidateCrossAppKey();
        if (keyError is not null)
        {
            return keyError;
        }

        if (request.Args is { ValueKind: not JsonValueKind.Object and not JsonValueKind.Undefined and not JsonValueKind.Null })
        {
            return BadRequest(new { ok = false, message = "Field 'args' must be a JSON object." });
        }

        if (!TryResolveTool(request.Tool, out var routed))
        {
            return NotFound(new
            {
                ok = false,
                message = $"Unknown tool '{request.Tool}'.",
                hint = "Call GET /agent/tools/schema to discover supported tools."
            });
        }

        var session = string.IsNullOrWhiteSpace(request.Session)
            ? $"agent-{Guid.NewGuid():N}"
            : request.Session.Trim();

        return Ok(new
        {
            ok = true,
            status = "accepted",
            executed = false,
            queued = true,
            message = "Tool request accepted by gateway.",
            executionId = Guid.NewGuid().ToString("N"),
            session,
            tool = new
            {
                requested = request.Tool,
                canonical = routed.CanonicalName,
                platform = PlatformName(routed.Platform)
            },
            args = request.Args is { ValueKind: JsonValueKind.Object } args ? args : JsonDocument.Parse("{}").RootElement
        });
    }

    [HttpGet("/agent/podcast/schemas")]
    [Produces("application/json")]
    public IActionResult GetPodcastSchemas() => Ok(BuildPlatformSchema(MediaPlatform.Podcast));

    [HttpGet("/agent/karaoke/schemas")]
    [Produces("application/json")]
    public IActionResult GetKaraokeSchemas() => Ok(BuildPlatformSchema(MediaPlatform.Karaoke));

    [HttpGet("/agent/golive/schemas")]
    [Produces("application/json")]
    public IActionResult GetGoLiveSchemas() => Ok(BuildPlatformSchema(MediaPlatform.GoLive));

    [HttpPost("/agent/podcast/execute")]
    [Produces("application/json")]
    public IActionResult ExecutePodcast([FromBody] RouterExecuteRequest? request)
        => ExecutePlatform(request, MediaPlatform.Podcast);

    [HttpPost("/agent/karaoke/execute")]
    [Produces("application/json")]
    public IActionResult ExecuteKaraoke([FromBody] RouterExecuteRequest? request)
        => ExecutePlatform(request, MediaPlatform.Karaoke);

    [HttpPost("/agent/golive/execute")]
    [Produces("application/json")]
    public IActionResult ExecuteGoLive([FromBody] RouterExecuteRequest? request)
        => ExecutePlatform(request, MediaPlatform.GoLive);

    private IActionResult ExecutePlatform(RouterExecuteRequest? request, MediaPlatform expectedPlatform)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Tool))
        {
            return BadRequest(new { ok = false, message = "Field 'tool' is required." });
        }

        if (!TryResolveTool(request.Tool, out var routed) || routed.Platform != expectedPlatform)
        {
            return NotFound(new
            {
                ok = false,
                message = $"Unknown {PlatformName(expectedPlatform)} tool '{request.Tool}'.",
                hint = $"Call GET /agent/{PlatformName(expectedPlatform).ToLowerInvariant()}/schemas."
            });
        }

        return Execute(request);
    }

    private object BuildPlatformSchema(MediaPlatform platform) => new
    {
        ok = true,
        platform = PlatformName(platform),
        endpoint = $"/agent/{PlatformName(platform).ToLowerInvariant()}/execute",
        tools = _toolRegistry.GetTools(platform).Select(t => new
        {
            name = t.Name,
            description = t.Description,
            parameters = JsonDocument.Parse(t.Parameters.RootElement.GetRawText()).RootElement
        })
    };

    private bool TryResolveTool(string requestedTool, out RoutedTool routedTool)
    {
        if (RoutedTools.TryGetValue(requestedTool.Trim(), out routedTool))
        {
            return true;
        }

        foreach (var platform in Enum.GetValues<MediaPlatform>())
        {
            var match = _toolRegistry.GetTools(platform)
                .FirstOrDefault(t => string.Equals(t.Name, requestedTool.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match is not null)
            {
                routedTool = new RoutedTool(platform, match.Name);
                return true;
            }
        }

        routedTool = default;
        return false;
    }

    private IActionResult? ValidateCrossAppKey()
    {
        var configured = (
            _configuration["WISERAVENSHARE_APP_KEY"]
            ?? _configuration["NuRavenCorpLlm:CrossAppKey"]
            ?? _configuration["CrossApp:ApiKey"]
        )?.Trim();
        if (string.IsNullOrWhiteSpace(configured))
        {
            return null;
        }

        if (!Request.Headers.TryGetValue("X-NR-App-Key", out var providedValues))
        {
            return Unauthorized(new { ok = false, message = "Missing X-NR-App-Key header." });
        }

        var provided = providedValues.ToString().Trim();
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        var configuredBytes = Encoding.UTF8.GetBytes(configured);

        if (!CryptographicOperations.FixedTimeEquals(providedBytes, configuredBytes))
        {
            return Unauthorized(new { ok = false, message = "Invalid X-NR-App-Key." });
        }

        return null;
    }

    private static string PlatformName(MediaPlatform platform) => platform switch
    {
        MediaPlatform.GoLive => "golive",
        MediaPlatform.Karaoke => "karaoke",
        MediaPlatform.Podcast => "podcast",
        _ => "unknown"
    };

    public sealed record RouterExecuteRequest(string? Tool, string? Session, JsonElement? Args);

    private readonly record struct RoutedTool(MediaPlatform Platform, string CanonicalName);
}
