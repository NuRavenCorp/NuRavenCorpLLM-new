// Controllers/MediaAgentController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Application.Services.MediaAgent;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/media-agent")]
[Authorize]
public class MediaAgentController : ControllerBase
{
    private readonly IMediaAgentService _agent;
    private readonly IHubContext<MediaAgentHub> _hub;
    private readonly ILogger<MediaAgentController> _logger;

    public MediaAgentController(
        IMediaAgentService agent,
        IHubContext<MediaAgentHub> hub,
        ILogger<MediaAgentController> logger)
    {
        _agent = agent;
        _hub = hub;
        _logger = logger;
    }

    // POST /api/media-agent/sessions
    [HttpPost("sessions")]
    public async Task<IActionResult> StartSession([FromBody] StartSessionDto dto, CancellationToken ct)
    {
        if (!Enum.TryParse<MediaPlatform>(dto.Platform, true, out var platform))
        {
            return BadRequest(new { message = $"Unknown platform '{dto.Platform}'. Use: Podcast, Karaoke, GoLive." });
        }

        var userId = User.GetUserId();
        var extensionKey = string.IsNullOrWhiteSpace(dto.ExtensionKey) ? "wiseravenshare" : dto.ExtensionKey.Trim();
        var session = await _agent.StartSessionAsync(platform, userId, dto.ExternalRef?.Trim(), extensionKey, ct);

        return Ok(new
        {
            sessionId   = session.Id,
            platform    = session.Platform.ToString(),
            userId      = session.UserId,
            startedAt   = session.StartedAt,
            extensionKey = session.ExtensionKey,
            externalRef = session.ExternalSessionRef
        });
    }

    // POST /api/media-agent/sessions/{sessionId}/event
    [HttpPost("sessions/{sessionId}/event")]
    public async Task<IActionResult> SendEvent(string sessionId, [FromBody] AgentEventDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(dto.Input))
        {
            return BadRequest(new { message = "sessionId and input are required." });
        }

        var session = _agent.GetSession(sessionId);
        if (session is null)
        {
            return NotFound(new { message = "Session not found." });
        }

        try
        {
            var result = await _agent.RunTurnAsync(sessionId, dto.Input.Trim(), ct);

            // Push result to any connected SignalR clients subscribed to this session
            await _hub.Clients.Group(MediaAgentHub.SessionGroup(sessionId))
                .SendAsync("agentTurn", new
                {
                    sessionId     = result.SessionId,
                    text          = result.AssistantText,
                    toolResults   = result.ToolResults.Select(t => new
                    {
                        tool    = t.ToolName,
                        success = t.Success,
                        result  = t.ResultJson,
                        error   = t.ErrorMessage
                    }),
                    turnCount = result.TurnCount,
                    hasError  = result.HasError
                }, ct);

            return Ok(new
            {
                sessionId     = result.SessionId,
                text          = result.AssistantText,
                toolsExecuted = result.ToolResults.Count,
                turnCount     = result.TurnCount,
                hasError      = result.HasError,
                errorMessage  = result.ErrorMessage
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MediaAgent turn failed for session {SessionId}", sessionId);
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Agent temporarily unavailable. Please retry shortly." });
        }
    }

    // GET /api/media-agent/sessions/{sessionId}
    [HttpGet("sessions/{sessionId}")]
    public IActionResult GetSession(string sessionId)
    {
        var session = _agent.GetSession(sessionId);
        if (session is null) return NotFound(new { message = "Session not found." });

        return Ok(new
        {
            sessionId   = session.Id,
            platform    = session.Platform.ToString(),
            userId      = session.UserId,
            startedAt   = session.StartedAt,
            turnCount   = session.TurnCount,
            externalRef = session.ExternalSessionRef
        });
    }

    // DELETE /api/media-agent/sessions/{sessionId}
    [HttpDelete("sessions/{sessionId}")]
    public async Task<IActionResult> EndSession(string sessionId, CancellationToken ct)
    {
        var session = _agent.GetSession(sessionId);
        if (session is null) return NotFound(new { message = "Session not found." });

        await _agent.EndSessionAsync(sessionId, ct);
        return NoContent();
    }

    // GET /api/media-agent/tools/{platform}
    [HttpGet("tools/{platform}")]
    public IActionResult GetTools(string platform, [FromServices] IAgentToolRegistry registry)
    {
        if (!Enum.TryParse<MediaPlatform>(platform, true, out var p))
        {
            return BadRequest(new { message = $"Unknown platform '{platform}'. Use: Podcast, Karaoke, GoLive." });
        }

        var tools = registry.GetTools(p);
        return Ok(tools.Select(t => new
        {
            name        = t.Name,
            description = t.Description
        }));
    }

    public sealed record StartSessionDto(string Platform, string? ExternalRef, string? ExtensionKey);
    public sealed record AgentEventDto(string Input);
}
