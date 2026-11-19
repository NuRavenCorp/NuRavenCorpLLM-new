using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Application.Services.Contracts;
using NuRavenCorpLLM.Hubs;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[AllowAnonymous]
[Route("api/neurocentric/pipeline")]
[Route("agent/neurocentric/pipeline")]
public sealed class NeurocentricPipelineController : ControllerBase
{
    private readonly INeurocentricPipelineService _pipelineService;
    private readonly IConfiguration _configuration;
    private readonly ILogger<NeurocentricPipelineController> _logger;
    private readonly IHubContext<NotificationHub> _notificationHub;

    public NeurocentricPipelineController(
        INeurocentricPipelineService pipelineService,
        IConfiguration configuration,
        ILogger<NeurocentricPipelineController> logger,
        IHubContext<NotificationHub> notificationHub)
    {
        _pipelineService = pipelineService;
        _configuration = configuration;
        _logger = logger;
        _notificationHub = notificationHub;
    }

    [HttpGet("health")]
    public async Task<IActionResult> Health(CancellationToken ct)
    {
        var keyError = ValidateCrossAppKey();
        if (keyError is not null)
        {
            return keyError;
        }

        var inboundKey = Request.Headers["X-NR-App-Key"].ToString();
        var result = await _pipelineService.CheckHealthAsync(inboundKey, ct);
        return StatusCode(result.StatusCode, new
        {
            ok = result.Healthy,
            result.StatusCode,
            result.Endpoint,
            result.Body
        });
    }

    // NuRaven -> Neurocentric (outbound feed)
    [HttpPost("feed")]
    public async Task<IActionResult> Feed([FromBody] FeedDto? dto, CancellationToken ct)
    {
        if (dto is null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        var keyError = ValidateCrossAppKey();
        if (keyError is not null)
        {
            return keyError;
        }

        if (string.IsNullOrWhiteSpace(dto.Topic) || string.IsNullOrWhiteSpace(dto.Content))
        {
            return BadRequest(new { message = "Topic and content are required." });
        }

        var inboundKey = Request.Headers["X-NR-App-Key"].ToString();
        var inboundSession = Request.Headers["X-Agent-Session"].ToString();

        try
        {
            var result = await _pipelineService.FeedAsync(
                new NeurocentricFeedRequest(
                    dto.Topic.Trim(),
                    dto.Content,
                    dto.SessionId,
                    dto.CorrelationId,
                    dto.Metadata),
                inboundKey,
                inboundSession,
                ct);

            return StatusCode(result.StatusCode, new
            {
                ok = result.Accepted,
                result.StatusCode,
                result.SessionId,
                result.Endpoint,
                result.Body
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to feed Neurocentric pipeline for topic {Topic}", dto.Topic);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                ok = false,
                message = "Neurocentric pipeline call failed.",
                error = ex.Message
            });
        }
    }

    // Neurocentric -> NuRaven (inbound callback)
    [HttpPost("ingest")]
    public async Task<IActionResult> Ingest([FromBody] IngestDto? dto, CancellationToken ct)
    {
        if (dto is null)
        {
            return BadRequest(new { message = "Request body is required." });
        }

        var keyError = ValidateCrossAppKey();
        if (keyError is not null)
        {
            return keyError;
        }

        if (string.IsNullOrWhiteSpace(dto.Topic) || string.IsNullOrWhiteSpace(dto.Content))
        {
            return BadRequest(new { message = "Topic and content are required." });
        }

        var session = !string.IsNullOrWhiteSpace(dto.SessionId)
            ? dto.SessionId.Trim()
            : (!string.IsNullOrWhiteSpace(Request.Headers["X-Agent-Session"]) ? Request.Headers["X-Agent-Session"].ToString().Trim() : $"agent-{Guid.NewGuid():N}");

        var message = new
        {
            topic = dto.Topic.Trim(),
            content = dto.Content,
            correlationId = dto.CorrelationId,
            sessionId = session,
            metadata = dto.Metadata,
            receivedAtUtc = DateTime.UtcNow,
            source = "neurocentricai"
        };

        await _notificationHub.Clients.All.SendAsync("neurocentricPipelineMessage", message, ct);

        return Ok(new
        {
            ok = true,
            status = "accepted",
            sessionId = session,
            channel = "neurocentricPipelineMessage"
        });
    }

    private IActionResult? ValidateCrossAppKey()
    {
        var configured = (
            _configuration["NeurocentricPipeline:ApiKey"]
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

    public sealed record FeedDto(
        string Topic,
        string Content,
        string? SessionId,
        string? CorrelationId,
        System.Text.Json.JsonElement? Metadata);

    public sealed record IngestDto(
        string Topic,
        string Content,
        string? SessionId,
        string? CorrelationId,
        System.Text.Json.JsonElement? Metadata);
}
