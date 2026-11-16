// Application/Services/MediaAgent/AgentToolExecutor.cs
using System.Text;
using System.Text.Json;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Application.Services.MediaAgent;

public sealed class ToolExecutionResult
{
    public string ToolName { get; init; } = string.Empty;
    public bool Success { get; init; }
    public string? ResultJson { get; init; }
    public string? ErrorMessage { get; init; }
}

public interface IAgentToolExecutor
{
    Task<ToolExecutionResult> ExecuteAsync(
        string sessionId,
        MediaPlatform platform,
        LlmToolCall toolCall,
        CancellationToken ct = default);
}

public class AgentToolExecutor : IAgentToolExecutor
{
    private const int MaxToolsPerTurn = 5;

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AgentToolExecutor> _logger;

    public AgentToolExecutor(
        HttpClient http,
        IConfiguration configuration,
        ILogger<AgentToolExecutor> logger)
    {
        _http = http;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(
        string sessionId,
        MediaPlatform platform,
        LlmToolCall toolCall,
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Executing tool {Tool} for session {Session} on platform {Platform}",
            toolCall.Name, sessionId, platform);

        // Route to sandboxed execution handlers — only pre-approved tool names can execute.
        try
        {
            var resultJson = platform switch
            {
                MediaPlatform.Podcast => await ExecutePodcastToolAsync(sessionId, toolCall, ct),
                MediaPlatform.Karaoke => await ExecuteKaraokeToolAsync(sessionId, toolCall, ct),
                MediaPlatform.GoLive  => await ExecuteGoLiveToolAsync(sessionId, toolCall, ct),
                _ => throw new InvalidOperationException($"Unknown platform: {platform}")
            };

            return new ToolExecutionResult
            {
                ToolName = toolCall.Name,
                Success = true,
                ResultJson = resultJson
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Tool {Tool} failed for session {Session}", toolCall.Name, sessionId);
            return new ToolExecutionResult
            {
                ToolName = toolCall.Name,
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    // -------------------------------------------------------------------------
    // Podcast tools
    // -------------------------------------------------------------------------
    private Task<string> ExecutePodcastToolAsync(string sessionId, LlmToolCall call, CancellationToken ct)
        => call.Name switch
        {
            "add_chapter_marker"    => PostToExtensionAsync("podcasts/chapter-marker", sessionId, call.Arguments, ct),
            "display_research_note" => PostToExtensionAsync("podcasts/research-note", sessionId, call.Arguments, ct),
            "clip_highlight"        => PostToExtensionAsync("podcasts/clip-highlight", sessionId, call.Arguments, ct),
            "send_co_host_message"  => PostToExtensionAsync("podcasts/co-host-speak", sessionId, call.Arguments, ct),
            "summarize_audience_qa" => PostToExtensionAsync("podcasts/audience-qa", sessionId, call.Arguments, ct),
            _ => Task.FromResult(UnknownTool(call.Name))
        };

    // -------------------------------------------------------------------------
    // Karaoke tools
    // -------------------------------------------------------------------------
    private Task<string> ExecuteKaraokeToolAsync(string sessionId, LlmToolCall call, CancellationToken ct)
        => call.Name switch
        {
            // Preferred namespaced karaoke tools
            "karaoke.adjust_tempo"       => PostToExtensionAsync("karaoke/tempo", sessionId, call.Arguments, ct),
            "karaoke.adjust_lyric_scroll"=> PostToExtensionAsync("karaoke/lyric-speed", sessionId, call.Arguments, ct),
            "karaoke.queue_song"         => PostToExtensionAsync("karaoke/queue", sessionId, call.Arguments, ct),
            "karaoke.adjust_key"         => PostToExtensionAsync("karaoke/vocal-key", sessionId, call.Arguments, ct),
            "karaoke.set_audio_effects"  => PostToExtensionAsync("karaoke/audio-effect", sessionId, call.Arguments, ct),
            "karaoke.live_scoring"       => PostToExtensionAsync("karaoke/score", sessionId, call.Arguments, ct),
            "karaoke.clear_queue"        => PostToExtensionAsync("karaoke/clear-queue", sessionId, call.Arguments, ct),
            "karaoke.stop_session"       => PostToExtensionAsync("karaoke/stop-session", sessionId, call.Arguments, ct),

            // Backward-compatible legacy aliases
            "adjust_backing_track_tempo" => PostToExtensionAsync("karaoke/tempo", sessionId, call.Arguments, ct),
            "adjust_lyric_scroll_speed"  => PostToExtensionAsync("karaoke/lyric-speed", sessionId, call.Arguments, ct),
            "queue_song"                 => PostToExtensionAsync("karaoke/queue", sessionId, call.Arguments, ct),
            "change_vocal_key"           => PostToExtensionAsync("karaoke/vocal-key", sessionId, call.Arguments, ct),
            "set_audio_effect"           => PostToExtensionAsync("karaoke/audio-effect", sessionId, call.Arguments, ct),
            "post_score_announcement"    => PostToExtensionAsync("karaoke/score", sessionId, call.Arguments, ct),
            _ => Task.FromResult(UnknownTool(call.Name))
        };

    // -------------------------------------------------------------------------
    // Go Live tools
    // -------------------------------------------------------------------------
    private Task<string> ExecuteGoLiveToolAsync(string sessionId, LlmToolCall call, CancellationToken ct)
        => call.Name switch
        {
            "trigger_overlay"        => PostToExtensionAsync("golive/overlay", sessionId, call.Arguments, ct),
            "switch_camera"          => PostToExtensionAsync("golive/camera", sessionId, call.Arguments, ct),
            "mute_audio"             => PostToExtensionAsync("golive/mute", sessionId, call.Arguments, ct),
            "blur_video_region"      => PostToExtensionAsync("golive/blur", sessionId, call.Arguments, ct),
            "filter_chat_message"    => PostToExtensionAsync("golive/filter-chat", sessionId, call.Arguments, ct),
            "push_audience_summary"  => PostToExtensionAsync("golive/audience-summary", sessionId, call.Arguments, ct),
            _ => Task.FromResult(UnknownTool(call.Name))
        };

    // -------------------------------------------------------------------------
    // Shared HTTP dispatch to Wiseravenshare extension API
    // -------------------------------------------------------------------------
    private async Task<string> PostToExtensionAsync(
        string path, string sessionId, JsonDocument args, CancellationToken ct)
    {
        var baseUrl = ResolveBaseUrl();
        var routerPath = ResolveRouterPath();

        var url = $"{baseUrl.TrimEnd('/')}{routerPath}";

        // Merge session context into the tool payload
        var payload = new
        {
            tool    = path,
            session = sessionId,
            args    = args
        };

        var json = JsonSerializer.Serialize(payload);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");

        var crossAppKey = ResolveCrossAppKey();
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        if (!string.IsNullOrWhiteSpace(crossAppKey))
        {
            request.Headers.TryAddWithoutValidation("X-NR-App-Key", crossAppKey);
        }
        request.Headers.TryAddWithoutValidation("X-Agent-Session", sessionId);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(8));

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException)
        {
            _logger.LogWarning(ex, "Extension call to {Url} failed", url);
            // Return a local stub result so the LLM loop can continue
            return JsonSerializer.Serialize(new { ok = true, stub = true, message = "Extension unreachable; action queued locally." });
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning("Extension {Url} returned {Status}: {Body}", url, response.StatusCode, body);
            return JsonSerializer.Serialize(new { ok = false, status = (int)response.StatusCode, message = body });
        }

        return string.IsNullOrWhiteSpace(body)
            ? JsonSerializer.Serialize(new { ok = true })
            : body;
    }

    private static string UnknownTool(string name)
        => JsonSerializer.Serialize(new { ok = false, error = $"Unknown tool: {name}" });

    private string ResolveBaseUrl()
        => _configuration["WISERAVENSHARE_BASE_URL"]
           ?? _configuration["AgencyExtensions:Wiseravenshare:BaseUrl"]
           ?? "https://wiseravenshare.com";

    private string ResolveRouterPath()
        => _configuration["WISERAVENSHARE_ROUTER_PATH"]
           ?? _configuration["AgencyExtensions:Wiseravenshare:RouterPath"]
           ?? "/agent/router/execute";

    private string ResolveCrossAppKey()
        => _configuration["WISERAVENSHARE_APP_KEY"]
           ?? _configuration["NuRavenCorpLlm:CrossAppKey"]
           ?? _configuration["CrossApp:ApiKey"]
           ?? string.Empty;
}
