using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.WiseRaven;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Authorize]
[Route("api/ai")]
public sealed class AiCommandController : ControllerBase
{
    private readonly ILlmGateway _llm;
    private readonly WiseRavenTools _tools;
    private readonly ILogger<AiCommandController> _logger;

    public AiCommandController(
        ILlmGateway llm,
        WiseRavenTools tools,
        ILogger<AiCommandController> logger)
    {
        _llm = llm;
        _tools = tools;
        _logger = logger;
    }

    [HttpPost("command")]
    public async Task<IActionResult> Command([FromBody] CommandRequest request, CancellationToken ct)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            return BadRequest(new { message = "Prompt is required." });
        }

        var toolCall = await InferToolCallAsync(request.Prompt.Trim(), ct);
        if (toolCall is null)
        {
            return Ok(new { reply = "I could not determine a valid media action from that request." });
        }

        var reply = await ExecuteToolCallAsync(toolCall, ct);
        return Ok(new
        {
            reply,
            tool = toolCall.Name,
            arguments = toolCall.Arguments
        });
    }

    private async Task<ToolCallEnvelope?> InferToolCallAsync(string prompt, CancellationToken ct)
    {
        var systemPrompt = """
        You route media control commands for WiseRavenShare.
        Return strict JSON with this exact shape:
        {
          "name": "QueueKaraokeSong|ControlPodcast|ControlLiveStream",
          "arguments": { ... }
        }

        Valid tool signatures:
        1) QueueKaraokeSong
           arguments: { "query": "<song title or artist>" }
        2) ControlPodcast
           arguments: { "action": "START|STOP|CHAPTER", "title": "<optional chapter title>" }
        3) ControlLiveStream
           arguments: { "action": "GO_LIVE|END_LIVE|MUTE|UNMUTE|SCENE", "value": "<optional scene>" }

        Rules:
        - Pick exactly one tool.
        - Use uppercase for action values.
        - If user asks for chapter marker, set action=CHAPTER.
        - Do not include markdown or explanation.
        """;

        var response = await _llm.CompleteAsync(new LlmRequest
        {
            JsonMode = true,
            Temperature = 0.1,
            MaxTokens = 280,
            Messages =
            [
                new LlmMessage("system", systemPrompt),
                new LlmMessage("user", prompt)
            ]
        }, ct);

        if (string.IsNullOrWhiteSpace(response.Content))
        {
            return null;
        }

        var json = ExtractJsonObject(response.Content);
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<ToolCallEnvelope>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
            return parsed;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed parsing tool call JSON from LLM response: {Payload}", response.Content);
            return null;
        }
    }

    private async Task<string> ExecuteToolCallAsync(ToolCallEnvelope toolCall, CancellationToken ct)
    {
        var name = toolCall.Name?.Trim();
        var args = toolCall.Arguments ?? new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);

        if (string.Equals(name, "QueueKaraokeSong", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryGetString(args, "query", out var query) || string.IsNullOrWhiteSpace(query))
            {
                return "Missing required argument: query.";
            }

            return await _tools.QueueKaraokeSongAsync(query, ct);
        }

        if (string.Equals(name, "ControlPodcast", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryGetString(args, "action", out var action) || string.IsNullOrWhiteSpace(action))
            {
                return "Missing required argument: action.";
            }

            TryGetString(args, "title", out var title);
            return await _tools.ControlPodcastAsync(action, title, ct);
        }

        if (string.Equals(name, "ControlLiveStream", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryGetString(args, "action", out var action) || string.IsNullOrWhiteSpace(action))
            {
                return "Missing required argument: action.";
            }

            TryGetString(args, "value", out var value);
            return await _tools.ControlLiveStreamAsync(action, value, ct);
        }

        return $"Unsupported tool name '{name}'.";
    }

    private static bool TryGetString(
        IReadOnlyDictionary<string, JsonElement> args,
        string key,
        out string? value)
    {
        value = null;
        if (!args.TryGetValue(key, out var element))
        {
            return false;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            value = element.GetString();
            return true;
        }

        if (element.ValueKind == JsonValueKind.Number ||
            element.ValueKind == JsonValueKind.True ||
            element.ValueKind == JsonValueKind.False)
        {
            value = element.ToString();
            return true;
        }

        return false;
    }

    private static string? ExtractJsonObject(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            return trimmed;
        }

        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return trimmed.Substring(start, end - start + 1);
        }

        return null;
    }

    public sealed record CommandRequest(string Prompt);

    public sealed record ToolCallEnvelope(
        string Name,
        Dictionary<string, JsonElement> Arguments);
}
