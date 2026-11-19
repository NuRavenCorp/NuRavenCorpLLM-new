// Controllers/HealthController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using NuRavenCorpLLM.Infrastructure.External;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/health")]
[AllowAnonymous]
public class HealthController : ControllerBase
{
    private readonly OpenAiOptions _llmOpts;
    private readonly ILogger<HealthController> _logger;

    public HealthController(IOptions<OpenAiOptions> llmOpts, ILogger<HealthController> logger)
    {
        _llmOpts = llmOpts.Value;
        _logger = logger;
    }

    /// <summary>Liveness probe used by Digital Ocean and other orchestrators.</summary>
    [HttpGet]
    public IActionResult Get() => Ok(new { status = "ok" });

    /// <summary>Readiness probe — also checks LLM backend reachability.</summary>
    [HttpGet("ready")]
    public async Task<IActionResult> Ready(CancellationToken ct)
    {
        var llmStatus = await ProbeLlmAsync(ct);
        var payload = new
        {
            status = llmStatus.reachable ? "ready" : "degraded",
            llm = new
            {
                baseUrl = RedactKey(_llmOpts.BaseUrl),
                chatModel = _llmOpts.ChatModel,
                embeddingModel = _llmOpts.EmbeddingModel,
                hasApiKey = !string.IsNullOrWhiteSpace(_llmOpts.ApiKey),
                reachable = llmStatus.reachable,
                detail = llmStatus.detail,
            }
        };

        return llmStatus.reachable ? Ok(payload) : StatusCode(503, payload);
    }

    private async Task<(bool reachable, string detail)> ProbeLlmAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_llmOpts.ApiKey))
            return (false, "LLM API key is not configured (OpenAI__ApiKey env var missing).");

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _llmOpts.ApiKey);

            var base_ = _llmOpts.BaseUrl.TrimEnd('/');
            var resp = await http.GetAsync($"{base_}/models", ct);

            return resp.IsSuccessStatusCode
                ? (true, $"HTTP {(int)resp.StatusCode}")
                : (false, $"HTTP {(int)resp.StatusCode} from LLM backend");
        }
        catch (Exception ex)
        {
            _logger.LogWarning("LLM health probe failed: {Message}", ex.Message);
            return (false, ex.Message);
        }
    }

    private static string RedactKey(string url)
    {
        // Never expose API keys embedded in URLs
        try { return new Uri(url).GetLeftPart(UriPartial.Authority) + "/…"; }
        catch { return "invalid-url"; }
    }
}
