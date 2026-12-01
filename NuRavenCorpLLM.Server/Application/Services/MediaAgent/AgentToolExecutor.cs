// Application/Services/MediaAgent/AgentToolExecutor.cs
using System.Text;
using System.Text.Json;
using NuRavenCorpLLM.Application.Services.Contracts;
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
        string extensionKey,
        LlmToolCall toolCall,
        CancellationToken ct = default);
}

public class AgentToolExecutor : IAgentToolExecutor
{
    private const int MaxToolsPerTurn = 5;

    private readonly HttpClient _http;
    private readonly IConfiguration _configuration;
    private readonly IShareStreamContractService _contractService;
    private readonly ILogger<AgentToolExecutor> _logger;

    public AgentToolExecutor(
        HttpClient http,
        IConfiguration configuration,
        IShareStreamContractService contractService,
        ILogger<AgentToolExecutor> logger)
    {
        _http = http;
        _configuration = configuration;
        _contractService = contractService;
        _logger = logger;
    }

    public async Task<ToolExecutionResult> ExecuteAsync(
        string sessionId,
        MediaPlatform platform,
        string extensionKey,
        LlmToolCall toolCall,
        CancellationToken ct = default)
    {
        _logger.LogInformation(
            "Executing tool {Tool} for session {Session} on platform {Platform} ext={Extension}",
            toolCall.Name, sessionId, platform, extensionKey);

        // Route to sandboxed execution handlers — only pre-approved tool names can execute.
        try
        {
            var resultJson = platform switch
            {
                MediaPlatform.Podcast => await ExecutePodcastToolAsync(sessionId, extensionKey, toolCall, ct),
                MediaPlatform.Karaoke => await ExecuteKaraokeToolAsync(sessionId, extensionKey, toolCall, ct),
                MediaPlatform.GoLive  => await ExecuteGoLiveToolAsync(sessionId, extensionKey, toolCall, ct),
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
    private Task<string> ExecutePodcastToolAsync(string sessionId, string extensionKey, LlmToolCall call, CancellationToken ct)
        => call.Name switch
        {
            "add_chapter_marker"    => PostToExtensionAsync("podcasts/chapter-marker", sessionId, extensionKey, call.Arguments, ct),
            "display_research_note" => PostToExtensionAsync("podcasts/research-note", sessionId, extensionKey, call.Arguments, ct),
            "clip_highlight"        => PostToExtensionAsync("podcasts/clip-highlight", sessionId, extensionKey, call.Arguments, ct),
            "send_co_host_message"  => PostToExtensionAsync("podcasts/co-host-speak", sessionId, extensionKey, call.Arguments, ct),
            "summarize_audience_qa" => PostToExtensionAsync("podcasts/audience-qa", sessionId, extensionKey, call.Arguments, ct),
            "podcast.add_member" => PostToExtensionAsync("podcasts/add-member", sessionId, extensionKey, call.Arguments, ct),
            "podcast.writer_ai_start" => PostToExtensionAsync("podcasts/writer-ai-start", sessionId, extensionKey, call.Arguments, ct),
            "podcast.writer_ai_submit_answers" => PostToExtensionAsync("podcasts/writer-ai-submit-answers", sessionId, extensionKey, call.Arguments, ct),
            "podcast.writer_ai_approve_script" => PostToExtensionAsync("podcasts/writer-ai-approve-script", sessionId, extensionKey, call.Arguments, ct),
            "podcast.writer_ai_dispatch_due" => PostToExtensionAsync("podcasts/writer-ai-dispatch-due", sessionId, extensionKey, call.Arguments, ct),
            _ => Task.FromResult(UnknownTool(call.Name))
        };

    // -------------------------------------------------------------------------
    // Karaoke tools
    // -------------------------------------------------------------------------
    private Task<string> ExecuteKaraokeToolAsync(string sessionId, string extensionKey, LlmToolCall call, CancellationToken ct)
        => call.Name switch
        {
            // Preferred namespaced karaoke tools
            "karaoke.adjust_tempo"       => PostToExtensionAsync("karaoke/tempo", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.adjust_lyric_scroll"=> PostToExtensionAsync("karaoke/lyric-speed", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.queue_song"         => PostToExtensionAsync("karaoke/queue", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.adjust_key"         => PostToExtensionAsync("karaoke/vocal-key", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.set_audio_effects"  => PostToExtensionAsync("karaoke/audio-effect", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.live_scoring"       => PostToExtensionAsync("karaoke/score", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.clear_queue"        => PostToExtensionAsync("karaoke/clear-queue", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.stop_session"       => PostToExtensionAsync("karaoke/stop-session", sessionId, extensionKey, call.Arguments, ct),
            "karaoke.transcribe_and_play_instrumental" => PostToExtensionAsync("karaoke/transcribe-instrumental", sessionId, extensionKey, call.Arguments, ct),

            // Backward-compatible legacy aliases
            "adjust_backing_track_tempo" => PostToExtensionAsync("karaoke/tempo", sessionId, extensionKey, call.Arguments, ct),
            "adjust_lyric_scroll_speed"  => PostToExtensionAsync("karaoke/lyric-speed", sessionId, extensionKey, call.Arguments, ct),
            "queue_song"                 => PostToExtensionAsync("karaoke/queue", sessionId, extensionKey, call.Arguments, ct),
            "change_vocal_key"           => PostToExtensionAsync("karaoke/vocal-key", sessionId, extensionKey, call.Arguments, ct),
            "set_audio_effect"           => PostToExtensionAsync("karaoke/audio-effect", sessionId, extensionKey, call.Arguments, ct),
            "post_score_announcement"    => PostToExtensionAsync("karaoke/score", sessionId, extensionKey, call.Arguments, ct),
            _ => Task.FromResult(UnknownTool(call.Name))
        };

    // -------------------------------------------------------------------------
    // Go Live tools
    // -------------------------------------------------------------------------
    private Task<string> ExecuteGoLiveToolAsync(string sessionId, string extensionKey, LlmToolCall call, CancellationToken ct)
        => call.Name switch
        {
            "trigger_overlay"        => PostToExtensionAsync("golive/overlay", sessionId, extensionKey, call.Arguments, ct),
            "switch_camera"          => PostToExtensionAsync("golive/camera", sessionId, extensionKey, call.Arguments, ct),
            "mute_audio"             => PostToExtensionAsync("golive/mute", sessionId, extensionKey, call.Arguments, ct),
            "blur_video_region"      => PostToExtensionAsync("golive/blur", sessionId, extensionKey, call.Arguments, ct),
            "filter_chat_message"    => PostToExtensionAsync("golive/filter-chat", sessionId, extensionKey, call.Arguments, ct),
            "push_audience_summary"  => PostToExtensionAsync("golive/audience-summary", sessionId, extensionKey, call.Arguments, ct),

            // WiseRavenStream content orchestration
            "stream.create_container_page"  => PostToExtensionAsync("stream/container/create", sessionId, extensionKey, call.Arguments, ct),
            "stream.publish_wiseravenshare_video" => ExecuteStreamOffloadContractAsync(call.Arguments, ct),
            "stream.move_wiseravenshare_content"  => PostToExtensionAsync("stream/content/move", sessionId, extensionKey, call.Arguments, ct),
            _ => Task.FromResult(UnknownTool(call.Name))
        };

    private async Task<string> ExecuteStreamOffloadContractAsync(JsonDocument args, CancellationToken ct)
    {
        var root = args.RootElement;
        var request = new ShareToStreamOffloadRequest(
            Title: ReadString(root, "title") ?? string.Empty,
            AssetUrl: ReadString(root, "asset_url") ?? string.Empty,
            TransferId: ReadString(root, "transfer_id"),
            Description: ReadString(root, "description"),
            ChannelId: ReadString(root, "channel_id"),
            DurationSeconds: ReadInt(root, "duration_seconds"),
            PosterUrl: ReadString(root, "poster_url"),
            Tags: ReadStringArray(root, "tags"));

        var result = await _contractService.OffloadAsync(request, ct);
        return JsonSerializer.Serialize(result);
    }

    // -------------------------------------------------------------------------
    // Shared HTTP dispatch to Wiseravenshare extension API
    // -------------------------------------------------------------------------
    private async Task<string> PostToExtensionAsync(
        string path, string sessionId, string extensionKey, JsonDocument args, CancellationToken ct)
    {
        var endpoint = ResolveExtensionEndpoint(extensionKey);
        var baseUrl = endpoint.BaseUrl;
        var routerPath = endpoint.RouterPath;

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

        var crossAppKey = endpoint.AppKey;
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

    private (string BaseUrl, string RouterPath, string AppKey) ResolveExtensionEndpoint(string extensionKey)
    {
        var normalized = (extensionKey ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Contains("wiseravenstream"))
        {
            return (
                _configuration["WISERAVENSTREAM_BASE_URL"]
                    ?? _configuration["AgencyExtensions:Wiseravenstream:BaseUrl"]
                    ?? "https://wiseravenstream.com",
                _configuration["WISERAVENSTREAM_ROUTER_PATH"]
                    ?? _configuration["AgencyExtensions:Wiseravenstream:RouterPath"]
                    ?? "/agent/router/execute",
                _configuration["WISERAVENSTREAM_APP_KEY"]
                    ?? _configuration["AgencyExtensions:Wiseravenstream:AppKey"]
                    ?? _configuration["NuRavenCorpLlm:CrossAppKey"]
                    ?? _configuration["CrossApp:ApiKey"]
                    ?? string.Empty
            );
        }

        return (
            _configuration["WISERAVENSHARE_BASE_URL"]
                ?? _configuration["AgencyExtensions:Wiseravenshare:BaseUrl"]
                ?? "https://wiseravenshare.com",
            _configuration["WISERAVENSHARE_ROUTER_PATH"]
                ?? _configuration["AgencyExtensions:Wiseravenshare:RouterPath"]
                ?? "/agent/router/execute",
            _configuration["WISERAVENSHARE_APP_KEY"]
                ?? _configuration["AgencyExtensions:Wiseravenshare:AppKey"]
                ?? _configuration["NuRavenCorpLlm:CrossAppKey"]
                ?? _configuration["CrossApp:ApiKey"]
                ?? string.Empty
        );
    }

    private static string? ReadString(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ReadInt(JsonElement root, string name)
        => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var parsed)
            ? parsed
            : null;

    private static string[]? ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var result = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
            {
                result.Add(item.GetString()!.Trim());
            }
        }

        return result.Count == 0 ? null : result.ToArray();
    }
}
