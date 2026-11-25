using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.Moderation;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/moderation")]
[AllowAnonymous]
public sealed class ContentModerationController : ControllerBase
{
    private readonly IContentModerationAgent _moderationAgent;
    private readonly IConfiguration _configuration;
    private readonly ILogger<ContentModerationController> _logger;

    public ContentModerationController(
        IContentModerationAgent moderationAgent,
        IConfiguration configuration,
        ILogger<ContentModerationController> logger)
    {
        _moderationAgent = moderationAgent;
        _configuration = configuration;
        _logger = logger;
    }

    [HttpPost("inspect")]
    public async Task<IActionResult> Inspect([FromBody] ContentModerationRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
        {
            return Unauthorized(new { message = "Unauthorized moderation request. Provide a valid cross-app key or authorization token." });
        }

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return BadRequest(new { message = "Title is required for content inspection." });
        }

        try
        {
            var decision = await _moderationAgent.InspectAsync(request, ct);
            return Ok(decision);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inspecting content '{Title}'", request.Title);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Moderation agent encountered an internal error." });
        }
    }

    [HttpPost("inspect-upload")]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<IActionResult> InspectUpload([FromForm] IFormFile file, [FromForm] string? title, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
        {
            return Unauthorized(new { message = "Unauthorized moderation request." });
        }

        if (file is null || file.Length == 0)
        {
            return BadRequest(new { message = "File must be provided." });
        }

        try
        {
            await using var stream = file.OpenReadStream();
            var fileName = file.FileName;
            var contentType = file.ContentType;
            var effectiveTitle = string.IsNullOrWhiteSpace(title) ? fileName : title.Trim();

            var decision = await _moderationAgent.InspectFileAsync(stream, fileName, contentType, effectiveTitle, ct);
            return Ok(decision);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error inspecting uploaded file '{FileName}'", file.FileName);
            return StatusCode(StatusCodes.Status500InternalServerError, new { message = "Moderation inspection failed." });
        }
    }

    [HttpGet("policy")]
    public IActionResult GetPolicy()
    {
        return Ok(new
        {
            platform = "WiseRavenStream",
            standards = "Lax / Creator-Friendly",
            coreRule = "Zero tolerance for nudity and sexually explicit content.",
            allowed = new[]
            {
                "Creative arts and entertainment",
                "Podcasts, interviews, and discussion",
                "Music videos, comedy, gaming, and performances",
                "Beachwear, fitness attire, and standard casual clothing",
                "Mild adult humor and casual profanity"
            },
            strictlyProhibited = new[]
            {
                "Exposed female breasts/nipples",
                "Exposed human genitalia or buttocks",
                "Explicit sexual acts, intercourse, or masturbation",
                "Pornography, hentai, and explicit adult webcam streams"
            }
        });
    }

    private bool IsAuthorizedRequest()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return true;
        }

        var configured = (
            _configuration["NuRavenCorpLlm:CrossAppKey"]
            ?? _configuration["CrossApp:ApiKey"]
            ?? _configuration["WISERAVENSHARE_APP_KEY"]
            ?? _configuration["WISERAVENSTREAM_APP_KEY"])
            ?.Trim();

        // If no key is configured in dev environment, allow local development calls
        if (string.IsNullOrWhiteSpace(configured))
        {
            return true;
        }

        if (Request.Headers.TryGetValue("X-NR-App-Key", out var headerVal))
        {
            var provided = headerVal.ToString().Trim();
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(provided),
                Encoding.UTF8.GetBytes(configured));
        }

        return false;
    }
}
