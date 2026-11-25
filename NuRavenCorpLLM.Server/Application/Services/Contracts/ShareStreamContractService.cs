using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NuRavenCorpLLM.Application.Services.Moderation;

namespace NuRavenCorpLLM.Application.Services.Contracts;

public sealed class ShareStreamContractOptions
{
    public string WiseRavenShareBaseUrl { get; set; } = "https://wiseravenshare.com";
    public string WiseRavenStreamBaseUrl { get; set; } = "https://wiseravenstream.com";
    public string WiseRavenStreamServiceKey { get; set; } = string.Empty;
    public string WiseRavenStreamServiceSecret { get; set; } = string.Empty;
    public string WiseRavenShareCallbackApiKey { get; set; } = string.Empty;
}

public sealed record ShareToStreamOffloadRequest(
    string Title,
    string AssetUrl,
    string? TransferId,
    string? Description,
    string? ChannelId,
    int? DurationSeconds,
    string? PosterUrl,
    string[]? Tags);

public sealed record ShareToStreamOffloadResult
{
    public bool AcceptedByStream { get; init; }
    public int StreamStatusCode { get; init; }
    public string? StreamBody { get; init; }
    public bool ShareStatusCallbackSent { get; init; }
    public int? ShareStatusCode { get; init; }
    public string? ShareBody { get; init; }
}

public interface IShareStreamContractService
{
    Task<ShareToStreamOffloadResult> OffloadAsync(ShareToStreamOffloadRequest request, CancellationToken ct = default);
}

public sealed class ShareStreamContractService : IShareStreamContractService
{
    private readonly HttpClient _httpClient;
    private readonly ShareStreamContractOptions _options;
    private readonly IContentModerationAgent _moderationAgent;
    private readonly ILogger<ShareStreamContractService> _logger;

    public ShareStreamContractService(
        HttpClient httpClient,
        IConfiguration configuration,
        IContentModerationAgent moderationAgent,
        ILogger<ShareStreamContractService> logger)
    {
        _httpClient = httpClient;
        _moderationAgent = moderationAgent;
        _logger = logger;
        _options = configuration.GetSection("ShareStreamContract").Get<ShareStreamContractOptions>()
            ?? new ShareStreamContractOptions();
    }

    public async Task<ShareToStreamOffloadResult> OffloadAsync(ShareToStreamOffloadRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Title) || string.IsNullOrWhiteSpace(request.AssetUrl))
        {
            throw new InvalidOperationException("Title and AssetUrl are required.");
        }

        // Automatic content moderation before allowing content into WiseRavenStream
        var moderationDecision = await _moderationAgent.InspectAsync(new ContentModerationRequest(
            ContentId: request.TransferId,
            Title: request.Title,
            Description: request.Description,
            MediaUrl: request.AssetUrl,
            ThumbnailUrl: request.PosterUrl,
            SourceApp: "WiseRavenShare",
            ContentType: "video",
            Tags: request.Tags), ct);

        if (!moderationDecision.IsApproved)
        {
            _logger.LogWarning("WiseRaven Content Moderation Agent rejected offload for '{Title}': {Reason}",
                request.Title, moderationDecision.Reason);

            return new ShareToStreamOffloadResult
            {
                AcceptedByStream = false,
                StreamStatusCode = 422,
                StreamBody = JsonSerializer.Serialize(new
                {
                    error = "Content moderation rejected by WiseRaven Safety Agent.",
                    reason = moderationDecision.Reason,
                    flags = moderationDecision.Flags,
                    nudityDetected = moderationDecision.NudityDetected
                })
            };
        }

        EnsureStreamSigningConfigured();

        var streamPath = "/v1/library/videos";
        var streamUrl = $"{_options.WiseRavenStreamBaseUrl.TrimEnd('/')}{streamPath}";

        var payload = new
        {
            title = request.Title.Trim(),
            asset_url = request.AssetUrl.Trim(),
            transfer_id = string.IsNullOrWhiteSpace(request.TransferId) ? null : request.TransferId.Trim(),
            description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            channel_id = string.IsNullOrWhiteSpace(request.ChannelId) ? null : request.ChannelId.Trim(),
            duration_seconds = request.DurationSeconds,
            poster_url = string.IsNullOrWhiteSpace(request.PosterUrl) ? null : request.PosterUrl.Trim(),
            tags = request.Tags ?? Array.Empty<string>()
        };

        var bodyJson = JsonSerializer.Serialize(payload);
        var bodyBytes = Encoding.UTF8.GetBytes(bodyJson);
        using var streamRequest = new HttpRequestMessage(HttpMethod.Post, streamUrl)
        {
            Content = new StringContent(bodyJson, Encoding.UTF8, "application/json")
        };
        ApplyWiseravenstreamSignature(streamRequest, "POST", streamPath, bodyBytes);

        using var streamResponse = await _httpClient.SendAsync(streamRequest, ct);
        var streamBody = await streamResponse.Content.ReadAsStringAsync(ct);
        var acceptedByStream = streamResponse.IsSuccessStatusCode;

        var result = new ShareToStreamOffloadResult
        {
            AcceptedByStream = acceptedByStream,
            StreamStatusCode = (int)streamResponse.StatusCode,
            StreamBody = streamBody
        };

        if (!acceptedByStream || string.IsNullOrWhiteSpace(request.TransferId))
        {
            return result;
        }

        if (string.IsNullOrWhiteSpace(_options.WiseRavenShareCallbackApiKey))
        {
            _logger.LogWarning("ShareStreamContract callback key missing. Skipping WiseRavenShare status callback for transfer {TransferId}.", request.TransferId);
            return result;
        }

        var streamVideoUid = TryReadCaseInsensitiveString(streamBody, "video_id");
        var callbackPath = $"/api/stream-transfer/{request.TransferId.Trim()}/stream-status";
        var callbackUrl = $"{_options.WiseRavenShareBaseUrl.TrimEnd('/')}{callbackPath}";
        using var callbackRequest = new HttpRequestMessage(HttpMethod.Put, callbackUrl)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    status = "Ready",
                    streamVideoUid = string.IsNullOrWhiteSpace(streamVideoUid) ? request.TransferId.Trim() : streamVideoUid
                }),
                Encoding.UTF8,
                "application/json")
        };
        callbackRequest.Headers.TryAddWithoutValidation("X-Stream-Api-Key", _options.WiseRavenShareCallbackApiKey.Trim());

        using var callbackResponse = await _httpClient.SendAsync(callbackRequest, ct);
        var callbackBody = await callbackResponse.Content.ReadAsStringAsync(ct);

        return result with
        {
            ShareStatusCallbackSent = callbackResponse.IsSuccessStatusCode,
            ShareStatusCode = (int)callbackResponse.StatusCode,
            ShareBody = callbackBody
        };
    }

    private void EnsureStreamSigningConfigured()
    {
        if (string.IsNullOrWhiteSpace(_options.WiseRavenStreamServiceKey) ||
            string.IsNullOrWhiteSpace(_options.WiseRavenStreamServiceSecret))
        {
            throw new InvalidOperationException(
                "ShareStreamContract requires WiseRavenStreamServiceKey and WiseRavenStreamServiceSecret.");
        }
    }

    private void ApplyWiseravenstreamSignature(HttpRequestMessage request, string method, string pathAndQuery, byte[] bodyBytes)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var bodyHashHex = Convert.ToHexString(SHA256.HashData(bodyBytes)).ToLowerInvariant();
        var message = $"{timestamp}.{method.ToUpperInvariant()}.{pathAndQuery}.{bodyHashHex}";
        var signatureHex = Convert.ToHexString(
                HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(_options.WiseRavenStreamServiceSecret.Trim()),
                    Encoding.UTF8.GetBytes(message)))
            .ToLowerInvariant();

        request.Headers.TryAddWithoutValidation("X-WRS-Service", _options.WiseRavenStreamServiceKey.Trim());
        request.Headers.TryAddWithoutValidation("X-WRS-Timestamp", timestamp);
        request.Headers.TryAddWithoutValidation("X-WRS-Signature", signatureHex);
    }

    private static string? TryReadCaseInsensitiveString(string json, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(propertyName))
        {
            return null;
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        foreach (var property in doc.RootElement.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.ToString(),
                    _ => null
                };
            }
        }

        return null;
    }
}
