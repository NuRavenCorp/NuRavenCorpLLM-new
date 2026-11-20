// Controllers/GenerateController.cs
// Stateless single-shot generate endpoint consumed by cross-app servers
// (e.g. Voter Alliance CivicAssistantController) that need server-to-server
// LLM calls without a user session.
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("v1")]
[AllowAnonymous]
public class GenerateController : ControllerBase
{
    private readonly ILlmGateway _llm;
    private readonly ILogger<GenerateController> _logger;

    public GenerateController(ILlmGateway llm, ILogger<GenerateController> logger)
    {
        _llm = llm;
        _logger = logger;
    }

    /// <summary>
    /// Stateless prompt → text completion.
    /// Request:  { "prompt": "...", "max_new_tokens": 600, "temperature": 0.2 }
    /// Response: { "text": "..." }
    /// </summary>
    [HttpPost("generate")]
    [HttpPost("/api/generate")]
    [HttpPost("/api/generate/")]
    public async Task<IActionResult> Generate([FromBody] GenerateRequest dto, CancellationToken ct)
    {
        var prompt = dto.EffectivePrompt;
        if (string.IsNullOrWhiteSpace(prompt))
            return BadRequest(new { message = "prompt is required." });

        var maxTokens = Math.Clamp(dto.MaxNewTokens ?? 600, 50, 4000);
        var temperature = Math.Clamp(dto.Temperature ?? 0.3, 0.0, 2.0);

        var req = new LlmRequest
        {
            Messages = [new LlmMessage("user", prompt.Trim())],
            MaxTokens = maxTokens,
            Temperature = temperature,
        };

        try
        {
            var result = await _llm.CompleteAsync(req, ct);
            return Ok(new { text = result.Content });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GenerateController: LLM call failed.");
            return StatusCode(StatusCodes.Status502BadGateway,
                new { message = "LLM call failed. Check the configured OpenAI key and quota." });
        }
    }

    public sealed record GenerateRequest(
        string? Prompt,
        int? MaxNewTokens,
        double? Temperature,
        string? ResponseFormat,
        string? Message)
    {
        public string? EffectivePrompt =>
            !string.IsNullOrWhiteSpace(Prompt) ? Prompt : Message;
    }
}
