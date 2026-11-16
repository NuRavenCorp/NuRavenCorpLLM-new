using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.WiseravenshareControl;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Authorize]
[Route("api/wiseravenstream/control")]
public sealed class WiseravenstreamControlController : ControllerBase
{
    private readonly IWiseravenshareInputLayer _inputLayer;
    private readonly IWiseravenshareReasoningLayer _reasoningLayer;
    private readonly IWiseravenshareExecutionLayer _executionLayer;

    public WiseravenstreamControlController(
        IWiseravenshareInputLayer inputLayer,
        IWiseravenshareReasoningLayer reasoningLayer,
        IWiseravenshareExecutionLayer executionLayer)
    {
        _inputLayer = inputLayer;
        _reasoningLayer = reasoningLayer;
        _executionLayer = executionLayer;
    }

    [HttpPost("command")]
    public async Task<IActionResult> Command([FromBody] CommandRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        try
        {
            var input = await _inputLayer.CaptureTextAsync(request.Input, ct);
            var decision = await _reasoningLayer.DecideAsync(
                userId,
                request.Platform,
                input.Text,
                request.SessionId,
                request.ExternalRef,
                // force wiseravenstream extension by default
                string.IsNullOrWhiteSpace(request.ExtensionKey) ? "wiseravenstream" : request.ExtensionKey,
                ct);

            var result = await _executionLayer.ExecuteAsync(decision, ct);
            return Ok(new
            {
                sessionId = decision.SessionId,
                platform = decision.Platform.ToString(),
                layers = new
                {
                    input = new
                    {
                        source = input.Source,
                        text = input.Text,
                        language = input.Language,
                        confidence = input.Confidence,
                        durationMs = input.DurationMs
                    },
                    reasoning = new
                    {
                        engine = decision.ReasoningEngine,
                        command = decision.CommandText
                    },
                    execution = new
                    {
                        assistantText = result.AssistantText,
                        turnCount = result.TurnCount,
                        hasError = result.HasError,
                        errorMessage = result.ErrorMessage,
                        tools = result.ToolResults.Select(t => new
                        {
                            tool = t.ToolName,
                            success = t.Success,
                            result = t.ResultJson,
                            error = t.ErrorMessage
                        })
                    }
                }
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(StatusCodes.Status403Forbidden, new { message = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    public sealed record CommandRequest(
        string Platform,
        string Input,
        string? SessionId,
        string? ExternalRef,
        string? ExtensionKey);
}

