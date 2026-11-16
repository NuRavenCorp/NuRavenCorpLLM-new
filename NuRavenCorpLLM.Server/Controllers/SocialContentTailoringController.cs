using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Controllers;

/// <summary>
/// LLM orchestration layer for social content.
/// Takes raw creator content and returns platform-tailored copy ready for the
/// WiseRavenShare social bridge to post directly.
/// Protected by X-NR-App-Key cross-app header (same scheme as karaoke/golive agents).
/// </summary>
[ApiController]
[Route("api/social")]
[AllowAnonymous] // Auth via cross-app key below
public sealed class SocialContentTailoringController : ControllerBase
{
    private readonly ILlmGateway _llm;
    private readonly IConfiguration _configuration;
    private readonly ILogger<SocialContentTailoringController> _logger;

    private static readonly string[] KnownPlatforms =
        ["facebook", "instagram", "tiktok", "youtube"];

    public SocialContentTailoringController(
        ILlmGateway llm,
        IConfiguration configuration,
        ILogger<SocialContentTailoringController> logger)
    {
        _llm = llm;
        _configuration = configuration;
        _logger = logger;
    }

    /// <summary>
    /// Tailor raw content for one or more social platforms via LLM.
    /// Returns platform-specific copy; falls back to raw content if LLM is unavailable.
    /// </summary>
    [HttpPost("tailor")]
    public async Task<IActionResult> Tailor(
        [FromBody] SocialTailorRequest request,
        CancellationToken ct)
    {
        if (!IsCrossAppAuthorized())
            return Unauthorized(new { error = "Missing or invalid cross-app key." });

        if (string.IsNullOrWhiteSpace(request.RawContent))
            return BadRequest(new { error = "rawContent is required." });

        var platforms = (request.Platforms ?? KnownPlatforms)
            .Select(p => p.Trim().ToLowerInvariant())
            .Where(p => KnownPlatforms.Contains(p))
            .Distinct()
            .ToList();

        if (platforms.Count == 0)
            platforms = KnownPlatforms.ToList();

        try
        {
            var tailored = await TailorWithLlmAsync(request, platforms, ct);
            return Ok(tailored);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "LLM social tailoring failed; returning raw content fallback.");
            return Ok(BuildFallback(request.RawContent, platforms));
        }
    }

    private async Task<SocialTailorResponse> TailorWithLlmAsync(
        SocialTailorRequest request, List<string> platforms, CancellationToken ct)
    {
        var platformList = string.Join(", ", platforms.Select(p => $"\"{p}\""));
        var contextHint = string.IsNullOrWhiteSpace(request.Context)
            ? string.Empty
            : $"\nAdditional context: {request.Context.Trim()}";
        var mediaHint = string.IsNullOrWhiteSpace(request.MediaType)
            ? string.Empty
            : $"\nContent includes {request.MediaType} media.";

        var systemPrompt =
            "You are a social media content specialist for WiseRavenShare — a creator media platform. " +
            "Given raw creator content, produce platform-tailored versions. " +
            "Rules per platform:\n" +
            "- facebook: Conversational, up to 400 chars, include 1-2 relevant emojis, link-friendly.\n" +
            "- instagram: Visual-first hook in first line, 150-220 chars main copy, end with 5-8 relevant hashtags on a new line.\n" +
            "- tiktok: Punchy hook ≤8 words then 1-2 short sentences. Max 150 chars. Trendy, action-driven.\n" +
            "- youtube_title: SEO title, 55-70 chars, sentence case, no clickbait.\n" +
            "- youtube_description: First 150 chars form the preview. Include timestamps placeholder, 3-5 hashtags, and a call-to-action.\n" +
            "Return ONLY valid JSON with keys matching the requested platforms " +
            "(youtube splits into youtube_title and youtube_description). No markdown fences.";

        var userPrompt =
            $"Raw content:\n{request.RawContent.Trim()}" +
            mediaHint + contextHint +
            $"\n\nPlatforms to tailor for: [{platformList}]\n\n" +
            "Return JSON object. Example keys: facebook, instagram, tiktok, youtube_title, youtube_description.";

        var llmRequest = new LlmRequest
        {
            Messages =
            [
                new LlmMessage("system", systemPrompt),
                new LlmMessage("user", userPrompt)
            ],
            Temperature = 0.4,
            MaxTokens = 1200
        };

        var response = await _llm.CompleteAsync(llmRequest, ct);
        var raw = response.Content?.Trim() ?? string.Empty;

        // Strip markdown fences if the model added them
        if (raw.StartsWith("```"))
        {
            var start = raw.IndexOf('\n') + 1;
            var end = raw.LastIndexOf("```");
            if (end > start) raw = raw[start..end].Trim();
        }

        try
        {
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;

            return new SocialTailorResponse
            {
                Facebook = GetString(root, "facebook") ?? request.RawContent,
                Instagram = GetString(root, "instagram") ?? request.RawContent,
                TikTok = GetString(root, "tiktok") ?? request.RawContent,
                YouTubeTitle = GetString(root, "youtube_title") ?? request.PostTitle ?? TruncateTitle(request.RawContent),
                YouTubeDescription = GetString(root, "youtube_description") ?? request.RawContent,
                RawContent = request.RawContent,
                TailoredByLlm = true
            };
        }
        catch (JsonException)
        {
            // LLM returned non-JSON — use raw as fallback
            _logger.LogWarning("LLM tailor response was not valid JSON; using fallback.");
            return BuildFallback(request.RawContent, platforms, request.PostTitle);
        }
    }

    private static SocialTailorResponse BuildFallback(
        string rawContent, List<string> platforms, string? postTitle = null) =>
        new()
        {
            Facebook = rawContent,
            Instagram = rawContent,
            TikTok = TruncateForTikTok(rawContent),
            YouTubeTitle = postTitle ?? TruncateTitle(rawContent),
            YouTubeDescription = rawContent,
            RawContent = rawContent,
            TailoredByLlm = false
        };

    private static string? GetString(JsonElement root, string key) =>
        root.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString()
            : null;

    private static string TruncateTitle(string s)
    {
        s = s.Trim();
        return s.Length <= 70 ? s : s[..67] + "...";
    }

    private static string TruncateForTikTok(string s)
    {
        s = s.Trim();
        return s.Length <= 150 ? s : s[..147] + "...";
    }

    private bool IsCrossAppAuthorized()
    {
        var expected = _configuration["WISERAVENSHARE_APP_KEY"]
                       ?? _configuration["CrossApp:ApiKey"]
                       ?? _configuration["NuRavenCorpLlm:CrossAppKey"]
                       ?? string.Empty;

        // If not configured, allow (dev fallback)
        if (string.IsNullOrWhiteSpace(expected)) return true;

        var supplied = Request.Headers["X-NR-App-Key"].FirstOrDefault()
                       ?? Request.Headers["X-Cross-App-Key"].FirstOrDefault();

        return !string.IsNullOrWhiteSpace(supplied)
               && string.Equals(supplied.Trim(), expected.Trim(), StringComparison.Ordinal);
    }
}

public sealed class SocialTailorRequest
{
    /// <summary>Raw creator content to tailor.</summary>
    public string RawContent { get; set; } = string.Empty;

    /// <summary>Optional platform list. Defaults to all: facebook, instagram, tiktok, youtube.</summary>
    public string[]? Platforms { get; set; }

    /// <summary>Media type hint: text, photo, video, music. Influences LLM guidance.</summary>
    public string? MediaType { get; set; }

    /// <summary>Optional existing title (used as YouTube title seed).</summary>
    public string? PostTitle { get; set; }

    /// <summary>Optional extra context (e.g., target audience, campaign name).</summary>
    public string? Context { get; set; }
}

public sealed class SocialTailorResponse
{
    public string Facebook { get; set; } = string.Empty;
    public string Instagram { get; set; } = string.Empty;
    public string TikTok { get; set; } = string.Empty;
    public string YouTubeTitle { get; set; } = string.Empty;
    public string YouTubeDescription { get; set; } = string.Empty;
    public string RawContent { get; set; } = string.Empty;
    public bool TailoredByLlm { get; set; }
}
