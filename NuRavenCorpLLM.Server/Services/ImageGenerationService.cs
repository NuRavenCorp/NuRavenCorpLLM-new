using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using NuRavenCorpLLM.Infrastructure.External;

namespace NuRavenCorpLLM.Services;

public interface IImageGenerationService
{
    Task<IReadOnlyList<ImageGenerationResult>> GenerateAsync(
        ImageGenerationRequest request,
        CancellationToken ct = default);
}

public sealed record ImageGenerationRequest(
    string Prompt,
    int Count = 1,
    string Size = "1024x1024",
    string? Quality = null,
    string? Style = null);

public sealed record ImageGenerationResult(
    string? Url,
    string? DataUri,
    string? RevisedPrompt,
    string Provider);

public sealed class ImageGenerationOptions
{
    // auto | openai-compatible | local-svg
    public string Provider { get; set; } = "auto";
    public bool LocalFallbackEnabled { get; set; } = true;
}

public sealed class ImageGenerationService(
    OpenAiClient openAiClient,
    IOptions<ImageGenerationOptions> options,
    ILogger<ImageGenerationService> logger) : IImageGenerationService
{
    private readonly OpenAiClient _openAiClient = openAiClient;
    private readonly ImageGenerationOptions _options = options.Value;
    private readonly ILogger<ImageGenerationService> _logger = logger;

    public async Task<IReadOnlyList<ImageGenerationResult>> GenerateAsync(
        ImageGenerationRequest request,
        CancellationToken ct = default)
    {
        var provider = (_options.Provider ?? "auto").Trim().ToLowerInvariant();
        return provider switch
        {
            "local-svg" => GenerateLocalSvg(request),
            "openai-compatible" => await GenerateOpenAiCompatibleAsync(request, allowFallback: _options.LocalFallbackEnabled, ct),
            _ => await GenerateOpenAiCompatibleAsync(request, allowFallback: true, ct)
        };
    }

    private async Task<IReadOnlyList<ImageGenerationResult>> GenerateOpenAiCompatibleAsync(
        ImageGenerationRequest request,
        bool allowFallback,
        CancellationToken ct)
    {
        try
        {
            var generated = await _openAiClient.GenerateImageAsync(
                request.Prompt,
                request.Count,
                request.Size,
                request.Quality,
                request.Style,
                ct);

            return generated.Select(img => new ImageGenerationResult(
                Url: img.Url,
                DataUri: string.IsNullOrWhiteSpace(img.Base64Json) ? null : $"data:image/png;base64,{img.Base64Json}",
                RevisedPrompt: img.RevisedPrompt,
                Provider: "openai-compatible")).ToArray();
        }
        catch (Exception ex) when (allowFallback)
        {
            _logger.LogWarning(ex, "OpenAI-compatible image generation failed. Falling back to local SVG provider.");
            return GenerateLocalSvg(request);
        }
    }

    private static IReadOnlyList<ImageGenerationResult> GenerateLocalSvg(ImageGenerationRequest request)
    {
        var count = Math.Clamp(request.Count, 1, 4);
        var results = new List<ImageGenerationResult>(count);
        for (var i = 0; i < count; i++)
        {
            var svg = BuildPromptCardSvg(request.Prompt, i + 1);
            var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
            results.Add(new ImageGenerationResult(
                Url: null,
                DataUri: $"data:image/svg+xml;base64,{b64}",
                RevisedPrompt: request.Prompt,
                Provider: "local-svg"));
        }

        return results;
    }

    private static string BuildPromptCardSvg(string prompt, int index)
    {
        var clean = (prompt ?? string.Empty).Trim();
        if (clean.Length > 260)
        {
            clean = clean[..260] + "...";
        }

        // Deterministic accent color by prompt hash.
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(clean));
        var color = $"#{hash[0]:X2}{hash[1]:X2}{hash[2]:X2}";
        var escaped = System.Security.SecurityElement.Escape(clean) ?? string.Empty;

        return $$"""
                 <svg xmlns="http://www.w3.org/2000/svg" width="1024" height="1024" viewBox="0 0 1024 1024">
                   <rect width="1024" height="1024" fill="#0F172A"/>
                   <rect x="56" y="56" width="912" height="912" rx="24" fill="#111827" stroke="{{color}}" stroke-width="4"/>
                   <text x="96" y="150" fill="{{color}}" font-size="36" font-family="Segoe UI, Arial" font-weight="700">Gideon Local Image • {{index}}</text>
                   <text x="96" y="220" fill="#CBD5E1" font-size="24" font-family="Segoe UI, Arial">Provider: local-svg fallback</text>
                   <foreignObject x="96" y="270" width="832" height="620">
                     <div xmlns="http://www.w3.org/1999/xhtml" style="font-family:Segoe UI, Arial; color:#E5E7EB; font-size:30px; line-height:1.35; white-space:pre-wrap;">
                       {{escaped}}
                     </div>
                   </foreignObject>
                 </svg>
                 """;
    }
}
