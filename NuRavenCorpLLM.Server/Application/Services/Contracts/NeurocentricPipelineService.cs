using System.Text;
using System.Text.Json;

namespace NuRavenCorpLLM.Application.Services.Contracts;

public sealed class NeurocentricPipelineOptions
{
    public string BaseUrl { get; set; } = "http://neurocentricai-server:5100";
    public string FeedPath { get; set; } = "/api/pipeline/feed";
    public string HealthPath { get; set; } = "/api/pipeline/health";
    public string ApiKey { get; set; } = string.Empty;
    public string SourceAppName { get; set; } = "nuravencorpllm";
    public int RequestTimeoutSeconds { get; set; } = 20;
}

public sealed record NeurocentricFeedRequest(
    string Topic,
    string Content,
    string? SessionId,
    string? CorrelationId,
    JsonElement? Metadata);

public sealed record NeurocentricFeedResult
{
    public bool Accepted { get; init; }
    public int StatusCode { get; init; }
    public string? Body { get; init; }
    public string SessionId { get; init; } = string.Empty;
    public string Endpoint { get; init; } = string.Empty;
}

public sealed record NeurocentricHealthResult
{
    public bool Healthy { get; init; }
    public int StatusCode { get; init; }
    public string? Body { get; init; }
    public string Endpoint { get; init; } = string.Empty;
}

public interface INeurocentricPipelineService
{
    Task<NeurocentricFeedResult> FeedAsync(
        NeurocentricFeedRequest request,
        string? inboundAppKey,
        string? inboundSession,
        CancellationToken ct = default);

    Task<NeurocentricHealthResult> CheckHealthAsync(
        string? inboundAppKey,
        CancellationToken ct = default);
}

public sealed class NeurocentricPipelineService : INeurocentricPipelineService
{
    private readonly HttpClient _httpClient;
    private readonly NeurocentricPipelineOptions _options;
    private readonly ILogger<NeurocentricPipelineService> _logger;

    public NeurocentricPipelineService(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<NeurocentricPipelineService> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
        _options = configuration.GetSection("NeurocentricPipeline").Get<NeurocentricPipelineOptions>()
            ?? new NeurocentricPipelineOptions();

        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            _options.ApiKey = configuration["NuRavenCorpLlm:CrossAppKey"]
                ?? configuration["CrossApp:ApiKey"]
                ?? string.Empty;
        }
    }

    public async Task<NeurocentricFeedResult> FeedAsync(
        NeurocentricFeedRequest request,
        string? inboundAppKey,
        string? inboundSession,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Topic))
        {
            throw new InvalidOperationException("Topic is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Content))
        {
            throw new InvalidOperationException("Content is required.");
        }

        var session = ResolveSessionId(request.SessionId, inboundSession);
        var endpoint = BuildUrl(_options.BaseUrl, _options.FeedPath);

        var metadata = TryDeserializeMetadata(request.Metadata);
        var payload = new
        {
            topic = request.Topic.Trim(),
            content = request.Content,
            correlationId = string.IsNullOrWhiteSpace(request.CorrelationId) ? null : request.CorrelationId.Trim(),
            source = _options.SourceAppName,
            session,
            timestampUtc = DateTime.UtcNow,
            metadata
        };

        var bodyJson = JsonSerializer.Serialize(payload);
        using var httpRequest = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
        };

        ApplyHeaders(httpRequest, inboundAppKey, session);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 3, 120)));

        using var response = await _httpClient.SendAsync(httpRequest, timeoutCts.Token);
        var responseBody = await response.Content.ReadAsStringAsync(timeoutCts.Token);

        if (!response.IsSuccessStatusCode)
        {
            _logger.LogWarning(
                "Neurocentric feed call returned {StatusCode} for topic {Topic}. Body={Body}",
                (int)response.StatusCode,
                request.Topic,
                responseBody);
        }

        return new NeurocentricFeedResult
        {
            Accepted = response.IsSuccessStatusCode,
            StatusCode = (int)response.StatusCode,
            Body = responseBody,
            SessionId = session,
            Endpoint = endpoint
        };
    }

    public async Task<NeurocentricHealthResult> CheckHealthAsync(
        string? inboundAppKey,
        CancellationToken ct = default)
    {
        var endpoint = BuildUrl(_options.BaseUrl, _options.HealthPath);

        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        var session = $"health-{Guid.NewGuid():N}";
        ApplyHeaders(request, inboundAppKey, session);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.RequestTimeoutSeconds, 3, 120)));

        using var response = await _httpClient.SendAsync(request, timeoutCts.Token);
        var body = await response.Content.ReadAsStringAsync(timeoutCts.Token);

        return new NeurocentricHealthResult
        {
            Healthy = response.IsSuccessStatusCode,
            StatusCode = (int)response.StatusCode,
            Body = body,
            Endpoint = endpoint
        };
    }

    private void ApplyHeaders(HttpRequestMessage request, string? inboundAppKey, string session)
    {
        request.Headers.TryAddWithoutValidation("X-Agent-Session", session);

        var key = !string.IsNullOrWhiteSpace(inboundAppKey)
            ? inboundAppKey!.Trim()
            : _options.ApiKey.Trim();

        if (!string.IsNullOrWhiteSpace(key))
        {
            request.Headers.TryAddWithoutValidation("X-NR-App-Key", key);
        }

        request.Headers.TryAddWithoutValidation("X-Source-App", _options.SourceAppName);
    }

    private static object? TryDeserializeMetadata(JsonElement? metadata)
    {
        if (!metadata.HasValue)
        {
            return null;
        }

        if (metadata.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return null;
        }

        return JsonSerializer.Deserialize<object>(metadata.Value.GetRawText());
    }

    private static string ResolveSessionId(string? requestSession, string? inboundSession)
    {
        if (!string.IsNullOrWhiteSpace(requestSession))
        {
            return requestSession.Trim();
        }

        if (!string.IsNullOrWhiteSpace(inboundSession))
        {
            return inboundSession.Trim();
        }

        return $"agent-{Guid.NewGuid():N}";
    }

    private static string BuildUrl(string baseUrl, string path)
        => $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
}
