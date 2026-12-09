using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.AgentNetwork;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/agent-network")]
public sealed class AgentNetworkController : ControllerBase
{
    private readonly IAgentNetworkService _service;
    private readonly IConfiguration _configuration;

    public AgentNetworkController(IAgentNetworkService service, IConfiguration configuration)
    {
        _service = service;
        _configuration = configuration;
    }

    [HttpGet("sites")]
    [Authorize]
    public async Task<IActionResult> Sites(CancellationToken ct)
        => Ok(await _service.GetSitesAsync(ct));

    [HttpGet("health")]
    [Authorize]
    public async Task<IActionResult> Health(CancellationToken ct)
        => Ok(await _service.CheckHealthAsync(ct));

    [HttpPost("execute")]
    [HttpPost("/agent/router/execute")]
    [AllowAnonymous]
    public async Task<IActionResult> Execute([FromBody] AgentExecutionRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedForExecution())
        {
            return Unauthorized(new { message = "Cross-app authorization required." });
        }

        var bearer = ReadBearerToken();
        var result = await _service.ExecuteAsync(request, bearer, ct);
        return StatusCode(result.StatusCode == 0 ? 502 : result.StatusCode, result);
    }

    private bool IsAuthorizedForExecution()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        var provided =
            Request.Headers["X-API-Key"].FirstOrDefault()
            ?? ReadBearerToken();

        var expected =
            _configuration["AgentNetwork:CrossAppApiKey"]
            ?? _configuration["CrossApp:ApiKey"]
            ?? _configuration["NuRavenCorpLlm:CrossAppKey"]
            ?? string.Empty;

        return !string.IsNullOrWhiteSpace(expected) &&
               string.Equals(provided, expected, StringComparison.Ordinal);
    }

    private string? ReadBearerToken()
    {
        var auth = Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return auth.Substring("Bearer ".Length).Trim();
        }

        return null;
    }
}
