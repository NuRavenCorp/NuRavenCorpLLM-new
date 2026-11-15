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

    // POST /api/media-agent/sessions/{sessionId}/bootstrap/wiseravenshare-karaoke
    [HttpPost("sessions/{sessionId}/bootstrap/wiseravenshare-karaoke")]
    public async Task<IActionResult> BootstrapWiseravenshareKaraoke(
        string sessionId,
        [FromServices] IAgentToolRegistry registry,
        CancellationToken ct)
    {
        var session = _agent.GetSession(sessionId);
        if (session is null) return NotFound(new { message = "Session not found." });

        var requestingUserId = User.GetUserId();
        if (session.UserId != requestingUserId && !User.IsInRole("Admin"))
        {
            return Forbid();
        }

        if (session.Platform != MediaPlatform.Karaoke)
        {
            return BadRequest(new { message = "This bootstrap endpoint only applies to Karaoke sessions." });
        }

        var bootstrap = BuildWiseravenshareKaraokeBootstrap();
        var directiveApplied = await _agent.AddSessionDirectiveAsync(sessionId, bootstrap.Message, ct);
        if (!directiveApplied)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable,
                new { message = "Failed to apply bootstrap directive to the session." });
        }

        var toolCatalog = registry.GetTools(MediaPlatform.Karaoke).Select(t => t.Name).ToArray();
        return Ok(new
        {
            sessionId,
            platform = session.Platform.ToString(),
            bootstrap,
            kickoffEvent = new
            {
                input = "Load your Karaoke tool catalog, acknowledge each available tool by name, and confirm you will use tool calls for all state-changing actions."
            },
            testCommand = new
            {
                input = "Queue 'Bohemian Rhapsody', set key down by 1 semitone, increase lyric scroll speed by 8%, and report execution results."
            },
            tools = toolCatalog
        });
    }

    private static WiseravenshareKaraokeBootstrapDto BuildWiseravenshareKaraokeBootstrap()
        => new(
            Type: "system.bootstrap",
            Platform: "Karaoke",
            Message: "You are NuravenCorpLLM operating Wiseravenshare Karaoke. Tool use is enabled. For any request that changes state, call a registered Karaoke tool instead of describing steps. If no suitable tool exists, say so explicitly.",
            Policy: new(
                Mode: "assist_then_execute",
                RequiresToolForStateChange: true,
                ConfirmBeforeHighImpact: true,
                MaxToolCallsPerTurn: 5,
                Retry: new(TransientFailures: 1),
                ArgumentValidation: "strict_schema",
                Safety: new(DenyUnknownTools: true, DenyOutOfSchemaArgs: true, DenySilentFailures: true)
            ),
            ExecutionStyle: new(
                Order: new[] { "intent", "tool_selection", "arguments", "execution", "result", "next_state" },
                ResponseContract: "concise"
            ),
            ToolBehavior: new(
                LowRiskAutoExecute: new[]
                {
                    "karaoke.queue_song",
                    "karaoke.adjust_lyric_scroll",
                    "karaoke.set_audio_effects",
                    "karaoke.adjust_tempo",
                    "karaoke.adjust_key"
                },
                HighImpactRequireConfirmation: new[]
                {
                    "karaoke.live_scoring",
                    "karaoke.clear_queue",
                    "karaoke.stop_session"
                }
            )
        );

    public sealed record StartSessionDto(string Platform, string? ExternalRef, string? ExtensionKey);
    public sealed record AgentEventDto(string Input);
    public sealed record WiseravenshareKaraokeBootstrapDto(
        string Type,
        string Platform,
        string Message,
        BootstrapPolicyDto Policy,
        BootstrapExecutionStyleDto ExecutionStyle,
        BootstrapToolBehaviorDto ToolBehavior);
    public sealed record BootstrapPolicyDto(
        string Mode,
        bool RequiresToolForStateChange,
        bool ConfirmBeforeHighImpact,
        int MaxToolCallsPerTurn,
        BootstrapRetryDto Retry,
        string ArgumentValidation,
        BootstrapSafetyDto Safety);
    public sealed record BootstrapRetryDto(int TransientFailures);
    public sealed record BootstrapSafetyDto(bool DenyUnknownTools, bool DenyOutOfSchemaArgs, bool DenySilentFailures);
    public sealed record BootstrapExecutionStyleDto(string[] Order, string ResponseContract);
    public sealed record BootstrapToolBehaviorDto(string[] LowRiskAutoExecute, string[] HighImpactRequireConfirmation);
}
