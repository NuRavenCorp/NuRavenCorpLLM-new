// Infrastructure/External/OpenAiClient.cs
using Microsoft.Extensions.Options;
using NuRavenCorpLLM.Services;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using NuRavenCorpLLM.Application.Services.Assistant;

namespace NuRavenCorpLLM.Infrastructure.External;

public class OpenAiOptions
{
    public string ApiKey { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = "https://api.openai.com/v1/";
    public string ChatModel { get; set; } = "gpt-4o-mini";
    public string EmbeddingModel { get; set; } = "text-embedding-3-small";
    public string ImageModel { get; set; } = "gpt-image-1";
    public int RequestTimeoutSeconds { get; set; } = 45;
}

public record GeneratedImage(string? Url, string? Base64Json, string? RevisedPrompt);

public class OpenAiClient
    : ILlmGateway
{
    private readonly HttpClient _http;
    private readonly OpenAiOptions _opts;
    private readonly ILogger<OpenAiClient> _logger;

    public OpenAiClient(HttpClient http, IOptions<OpenAiOptions> opts, ILogger<OpenAiClient> logger)
    {
        _http = http;
        _opts = opts.Value;
        _logger = logger;
        var baseUrl = _opts.BaseUrl.EndsWith("/", StringComparison.Ordinal) ? _opts.BaseUrl : $"{_opts.BaseUrl}/";
        _http.BaseAddress = new Uri(baseUrl);

        var apiKey = _opts.ApiKey?.Trim();
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        else
        {
            _logger.LogWarning("OpenAI API key is empty. Requests will run without Authorization header.");
        }
    }

    public async Task<LlmResponse> ChatAsync(LlmRequest req, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = req.Model ?? _opts.ChatModel,
            ["temperature"] = req.Temperature,
            ["max_tokens"] = req.MaxTokens,
            ["messages"] = BuildMessages(req.Messages)
        };
        if (req.JsonMode) body["response_format"] = new { type = "json_object" };
        if (req.Tools is { Count: > 0 })
        {
            body["tools"] = req.Tools.Select(BuildToolDefinition).ToArray();
            body["tool_choice"] = "auto";
        }

        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var timeoutCts = BuildTimeoutToken(ct);
        using var response = await _http.PostAsync("chat/completions", content, timeoutCts.Token);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);
        var root = doc.RootElement;

        var message = root.GetProperty("choices")[0].GetProperty("message");
        var msgContent = message.TryGetProperty("content", out var contentElement)
            && contentElement.ValueKind != JsonValueKind.Null
            ? contentElement.GetString() ?? string.Empty
            : string.Empty;
        var toolCalls = ParseToolCalls(message);
        var usage = root.TryGetProperty("usage", out var u) ? u : default;

        return new LlmResponse
        {
            Content = msgContent,
            Model = root.GetProperty("model").GetString() ?? "",
            PromptTokens = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("prompt_tokens", out var prompt)
                ? prompt.GetInt32()
                : 0,
            CompletionTokens = usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty("completion_tokens", out var completion)
                ? completion.GetInt32()
                : 0,
            ToolCalls = toolCalls
        };
    }

    public async IAsyncEnumerable<LlmStreamChunk> ChatStreamAsync(
        LlmRequest req,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = req.Model ?? _opts.ChatModel,
            ["temperature"] = req.Temperature,
            ["max_tokens"] = req.MaxTokens,
            ["messages"] = BuildMessages(req.Messages),
            ["stream"] = true,
            ["stream_options"] = new { include_usage = true }
        };
        if (req.Tools is { Count: > 0 })
        {
            body["tools"] = req.Tools.Select(BuildToolDefinition).ToArray();
            body["tool_choice"] = "auto";
        }

        var json = JsonSerializer.Serialize(body);
        using var request = new HttpRequestMessage(HttpMethod.Post, "chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        using var timeoutCts = BuildTimeoutToken(ct);
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        int promptTokens = 0, completionTokens = 0;
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync();
            if (line is null)
                break;
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (!line.StartsWith("data: ")) continue;

            var payload = line[6..].Trim();
            if (payload == "[DONE]") yield break;

            using var chunk = JsonDocument.Parse(payload);
            var root = chunk.RootElement;
            var choices = root.GetProperty("choices");
            if (choices.GetArrayLength() > 0)
            {
                var delta = choices[0].TryGetProperty("delta", out var d) &&
                            d.TryGetProperty("content", out var c)
                    ? c.GetString()
                    : null;
                if (!string.IsNullOrEmpty(delta))
                    yield return new LlmStreamChunk(delta, false);
            }

            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                promptTokens = usage.TryGetProperty("prompt_tokens", out var pt) ? pt.GetInt32() : 0;
                completionTokens = usage.TryGetProperty("completion_tokens", out var ctok) ? ctok.GetInt32() : 0;
            }
        }

        yield return new LlmStreamChunk(null, true, promptTokens, completionTokens);
    }

    public async Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = _opts.EmbeddingModel,
            ["input"] = text
        };
        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var timeoutCts = BuildTimeoutToken(ct);
        using var response = await _http.PostAsync("embeddings", content, timeoutCts.Token);
        response.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(timeoutCts.Token), cancellationToken: timeoutCts.Token);
        var arr = doc.RootElement.GetProperty("data")[0].GetProperty("embedding");
        var result = new float[arr.GetArrayLength()];
        int i = 0;
        foreach (var v in arr.EnumerateArray()) result[i++] = v.GetSingle();
        return result;
    }

    public async Task<IReadOnlyList<GeneratedImage>> GenerateImageAsync(
        string prompt,
        int n = 1,
        string size = "1024x1024",
        string? quality = null,
        string? style = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            throw new ArgumentException("Prompt is required.", nameof(prompt));
        }

        var imageCount = Math.Clamp(n, 1, 4);
        var body = new Dictionary<string, object?>
        {
            ["model"] = _opts.ImageModel,
            ["prompt"] = prompt.Trim(),
            ["n"] = imageCount,
            ["size"] = string.IsNullOrWhiteSpace(size) ? "1024x1024" : size
        };
        if (!string.IsNullOrWhiteSpace(quality))
        {
            body["quality"] = quality;
        }
        if (!string.IsNullOrWhiteSpace(style))
        {
            body["style"] = style;
        }

        var json = JsonSerializer.Serialize(body);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var timeoutCts = BuildTimeoutToken(ct);
        using var response = await _http.PostAsync("images/generations", content, timeoutCts.Token);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);

        if (!doc.RootElement.TryGetProperty("data", out var dataElement) || dataElement.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<GeneratedImage>();
        }

        var images = new List<GeneratedImage>();
        foreach (var item in dataElement.EnumerateArray())
        {
            var url = item.TryGetProperty("url", out var urlElement) ? urlElement.GetString() : null;
            var b64 = item.TryGetProperty("b64_json", out var b64Element) ? b64Element.GetString() : null;
            var revised = item.TryGetProperty("revised_prompt", out var revisedElement) ? revisedElement.GetString() : null;
            images.Add(new GeneratedImage(url, b64, revised));
        }
        return images;
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct = default)
        => ChatAsync(request, ct);

    public async IAsyncEnumerable<LlmStreamChunk> StreamAsync(
        LlmRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var chunk in ChatStreamAsync(request, ct))
            yield return chunk;
    }

    private CancellationTokenSource BuildTimeoutToken(CancellationToken outerToken)
    {
        var timeoutSeconds = Math.Clamp(_opts.RequestTimeoutSeconds, 5, 300);
        var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(outerToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        return timeoutCts;
    }

    private static object[] BuildMessages(IReadOnlyList<LlmMessage> messages)
    {
        var result = new List<object>(messages.Count);
        foreach (var message in messages)
        {
            if (string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(message.ToolCallId))
                {
                    throw new InvalidOperationException("Tool messages must include tool_call_id.");
                }

                result.Add(new
                {
                    role = "tool",
                    tool_call_id = message.ToolCallId,
                    content = message.Content
                });
                continue;
            }

            if (string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase) &&
                message.ToolCalls is { Count: > 0 })
            {
                result.Add(new
                {
                    role = "assistant",
                    content = message.Content,
                    tool_calls = message.ToolCalls.Select(toolCall => new
                    {
                        id = toolCall.Id,
                        type = "function",
                        function = new
                        {
                            name = toolCall.Name,
                            arguments = toolCall.Arguments.RootElement.GetRawText()
                        }
                    }).ToArray()
                });
                continue;
            }

            result.Add(new
            {
                role = message.Role,
                content = message.Content
            });
        }

        return result.ToArray();
    }

    private static object BuildToolDefinition(LlmTool tool)
    {
        var parameters = JsonSerializer.Deserialize<JsonElement>(tool.Parameters.RootElement.GetRawText());
        return new
        {
            type = "function",
            function = new
            {
                name = tool.Name,
                description = tool.Description,
                parameters
            }
        };
    }

    private static List<LlmToolCall>? ParseToolCalls(JsonElement message)
    {
        if (!message.TryGetProperty("tool_calls", out var toolCallsElement) ||
            toolCallsElement.ValueKind != JsonValueKind.Array ||
            toolCallsElement.GetArrayLength() == 0)
        {
            return null;
        }

        var toolCalls = new List<LlmToolCall>();
        foreach (var toolCallElement in toolCallsElement.EnumerateArray())
        {
            var id = toolCallElement.TryGetProperty("id", out var idElement)
                ? idElement.GetString() ?? Guid.NewGuid().ToString("N")
                : Guid.NewGuid().ToString("N");
            if (!toolCallElement.TryGetProperty("function", out var functionElement) ||
                functionElement.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var name = functionElement.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString() ?? string.Empty
                : string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var argumentsRaw = functionElement.TryGetProperty("arguments", out var argumentsElement)
                ? argumentsElement.GetString()
                : null;
            var arguments = ParseArguments(argumentsRaw);
            toolCalls.Add(new LlmToolCall(id, name, arguments));
        }

        return toolCalls.Count > 0 ? toolCalls : null;
    }

    private static JsonDocument ParseArguments(string? rawArguments)
    {
        if (string.IsNullOrWhiteSpace(rawArguments))
        {
            return JsonDocument.Parse("{}");
        }

        try
        {
            return JsonDocument.Parse(rawArguments);
        }
        catch (JsonException)
        {
            return JsonDocument.Parse("{}");
        }
    }
}
