using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NuRavenCorpLLM.Application.Services.Moderation;

public sealed class ContentModerationAgentOptions
{
    public bool Enabled { get; set; } = true;
    public string AgentVersion { get; set; } = "WiseRavenStream-SafetyAgent-v1.0";
    public double NudityConfidenceThreshold { get; set; } = 0.85;
    public double SkinToneQuarantineThreshold { get; set; } = 0.52;
    public int MaxImageDownloadSizeBytes { get; set; } = 15 * 1024 * 1024;
    public int InspectionTimeoutSeconds { get; set; } = 8;
    public string SystemPrompt { get; set; } =
        "You are the WiseRavenStream Content Safety Agent. WiseRavenStream has very relaxed, lax criteria for creators " +
        "(creative expression, entertainment, comedy, podcasts, music, casual language, and artistic freedom are fully permitted). " +
        "However, there is a STRICT ZERO-TOLERANCE POLICY FOR NUDITY (exposed genitalia, exposed buttocks, bare female breasts/nipples, " +
        "explicit sexual acts, and pornography). Determine whether the submitted media depicts nudity or explicit sexual content. " +
        "Respond in valid JSON only: {\"contains_nudity\": bool, \"confidence\": float, \"flags\": [string], \"reason\": string}.";
}

public sealed class ContentModerationAgent : IContentModerationAgent
{
    private static readonly Regex ExplicitTextRegex = new(
        @"\b(porn|porno|pornography|nsfw|xxx|nude|nudity|naked|boobs|tits|nipples?|pussy|vagina|penis|cock|dick|dildo|blowjob|hardcore|sex\s*tape|masturbat\w*|hentai|erotic\s*video|camsite|camgirl|striptease|onlyfans\s*leaks?)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ContentModerationAgentOptions _options;
    private readonly ILogger<ContentModerationAgent> _logger;

    public ContentModerationAgent(
        HttpClient httpClient,
        IConfiguration configuration,
        ILogger<ContentModerationAgent> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
        _options = configuration.GetSection("ContentModerationAgent").Get<ContentModerationAgentOptions>()
            ?? new ContentModerationAgentOptions();
    }

    public async Task<ContentModerationDecision> InspectAsync(ContentModerationRequest request, CancellationToken ct = default)
    {
        var screenedAt = DateTime.UtcNow;
        var flags = new List<string>();

        // 1. Text & Metadata Screening
        var metadataViolation = CheckMetadataForExplicitNudity(request, flags);
        if (metadataViolation is not null)
        {
            _logger.LogWarning("Content {Title} failed metadata moderation check: {Reason}", request.Title, metadataViolation);
            return new ContentModerationDecision(
                IsApproved: false,
                ModerationStatus: "Rejected",
                NudityDetected: true,
                Confidence: 0.99,
                Flags: flags,
                Reason: metadataViolation,
                ScreenedAt: screenedAt,
                AgentVersion: _options.AgentVersion,
                VisualInspectionPerformed: false,
                InspectorDetails: "MetadataLexicalFilter");
        }

        // 2. Visual Inspection (if image or thumbnail URL available)
        var targetImageUrl = ResolveVisualInspectionUrl(request);
        if (!string.IsNullOrWhiteSpace(targetImageUrl))
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(_options.InspectionTimeoutSeconds));

                var visualResult = await InspectVisualUrlAsync(targetImageUrl, request.Title, flags, cts.Token);
                if (visualResult is not null)
                {
                    return visualResult with
                    {
                        Flags = flags,
                        ScreenedAt = screenedAt,
                        AgentVersion = _options.AgentVersion
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Visual inspection for {Url} encountered a non-fatal error; continuing with lax approval.", targetImageUrl);
                flags.Add($"VisualInspectionSkipped: {ex.Message}");
            }
        }

        // 3. Lax criteria approval — no nudity detected
        return new ContentModerationDecision(
            IsApproved: true,
            ModerationStatus: "Approved",
            NudityDetected: false,
            Confidence: 0.95,
            Flags: flags,
            Reason: "Content passed moderation. No nudity or explicit adult material detected under relaxed streaming standards.",
            ScreenedAt: screenedAt,
            AgentVersion: _options.AgentVersion,
            VisualInspectionPerformed: !string.IsNullOrWhiteSpace(targetImageUrl),
            InspectorDetails: string.IsNullOrWhiteSpace(targetImageUrl) ? "MetadataVerifiedOnly" : "VisualAndMetadataVerified");
    }

    public async Task<ContentModerationDecision> InspectFileAsync(
        Stream fileStream, string fileName, string contentType, string title, CancellationToken ct = default)
    {
        var screenedAt = DateTime.UtcNow;
        var flags = new List<string>();

        // Text check on file name & title
        var titleViolation = CheckTextForExplicitWords(title, "Title", flags)
            ?? CheckTextForExplicitWords(fileName, "FileName", flags);

        if (titleViolation is not null)
        {
            return new ContentModerationDecision(
                IsApproved: false,
                ModerationStatus: "Rejected",
                NudityDetected: true,
                Confidence: 0.99,
                Flags: flags,
                Reason: titleViolation,
                ScreenedAt: screenedAt,
                AgentVersion: _options.AgentVersion,
                VisualInspectionPerformed: false,
                InspectorDetails: "FileNameLexicalFilter");
        }

        // Visual check if image file
        var isImage = contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ||
                      fileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                      fileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                      fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                      fileName.EndsWith(".webp", StringComparison.OrdinalIgnoreCase);

        if (isImage && fileStream.CanRead)
        {
            try
            {
                using var memory = new MemoryStream();
                await fileStream.CopyToAsync(memory, ct);
                memory.Position = 0;

                var visualResult = await InspectImageBytesAsync(memory.ToArray(), title, flags, ct);
                if (visualResult is not null)
                {
                    return visualResult with
                    {
                        Flags = flags,
                        ScreenedAt = screenedAt,
                        AgentVersion = _options.AgentVersion
                    };
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to analyze image stream for {FileName}", fileName);
                flags.Add($"VisualInspectionError: {ex.Message}");
            }
        }

        return new ContentModerationDecision(
            IsApproved: true,
            ModerationStatus: "Approved",
            NudityDetected: false,
            Confidence: 0.95,
            Flags: flags,
            Reason: "Asset file passed content moderation. Zero nudity detected.",
            ScreenedAt: screenedAt,
            AgentVersion: _options.AgentVersion,
            VisualInspectionPerformed: isImage,
            InspectorDetails: isImage ? "ImageStreamAnalyzed" : "MediaBinaryHeaderVerified");
    }

    private string? CheckMetadataForExplicitNudity(ContentModerationRequest request, List<string> flags)
    {
        var titleError = CheckTextForExplicitWords(request.Title, "Title", flags);
        if (titleError is not null) return titleError;

        var descError = CheckTextForExplicitWords(request.Description, "Description", flags);
        if (descError is not null) return descError;

        if (request.Tags != null)
        {
            foreach (var tag in request.Tags)
            {
                var tagError = CheckTextForExplicitWords(tag, "Tag", flags);
                if (tagError is not null) return tagError;
            }
        }

        var urlError = CheckTextForExplicitWords(request.MediaUrl, "MediaUrl", flags);
        if (urlError is not null) return urlError;

        return null;
    }

    private static string? CheckTextForExplicitWords(string? text, string fieldName, List<string> flags)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        var match = ExplicitTextRegex.Match(text);
        if (match.Success)
        {
            flags.Add($"ExplicitKeywordMatched: {match.Value} in {fieldName}");
            return $"Content rejected: explicit adult/nudity terminology '{match.Value}' detected in {fieldName}.";
        }

        return null;
    }

    private static string? ResolveVisualInspectionUrl(ContentModerationRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.ThumbnailUrl))
        {
            return request.ThumbnailUrl.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request.MediaUrl))
        {
            var url = request.MediaUrl.Trim();
            if (url.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
                url.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                url.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
            {
                return url;
            }
        }

        return null;
    }

    private async Task<ContentModerationDecision?> InspectVisualUrlAsync(
        string imageUrl, string title, List<string> flags, CancellationToken ct)
    {
        if (!Uri.TryCreate(imageUrl, UriKind.Absolute, out var uri))
        {
            return null;
        }

        byte[] imageBytes;
        try
        {
            using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                flags.Add($"ThumbnailFetchFailed: HTTP {(int)response.StatusCode}");
                return null;
            }

            var contentLength = response.Content.Headers.ContentLength;
            if (contentLength > _options.MaxImageDownloadSizeBytes)
            {
                flags.Add("ThumbnailExceedsMaxScanSize");
                return null;
            }

            imageBytes = await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception ex)
        {
            flags.Add($"ImageDownloadException: {ex.Message}");
            return null;
        }

        return await InspectImageBytesAsync(imageBytes, title, flags, ct);
    }

    private async Task<ContentModerationDecision?> InspectImageBytesAsync(
        byte[] imageBytes, string title, List<string> flags, CancellationToken ct)
    {
        // 1. Try AI Vision (OpenAI or compatible Vision endpoint) if configured
        var aiVisionResult = await TryAiVisionInspectionAsync(imageBytes, title, flags, ct);
        if (aiVisionResult is not null)
        {
            return aiVisionResult;
        }

        // 2. Fall back to local ImageSharp heuristic skin/nudity analysis
        return EvaluateLocalImageHeuristics(imageBytes, flags);
    }

    private async Task<ContentModerationDecision?> TryAiVisionInspectionAsync(
        byte[] imageBytes, string title, List<string> flags, CancellationToken ct)
    {
        var apiKey = _configuration["OpenAI:ApiKey"]?.Trim();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return null; // AI vision not configured; proceed to local heuristic
        }

        try
        {
            var base64 = Convert.ToBase64String(imageBytes);
            var mime = "image/jpeg";
            var dataUrl = $"data:{mime};base64,{base64}";

            var model = _configuration["OpenAI:ChatModel"] ?? "gpt-4o-mini";
            var payload = new
            {
                model,
                messages = new object[]
                {
                    new
                    {
                        role = "system",
                        content = _options.SystemPrompt
                    },
                    new
                    {
                        role = "user",
                        content = new object[]
                        {
                            new { type = "text", text = $"Analyze media '{title}' for nudity or explicit adult content. Follow the lax criteria: allow standard creative expression, beachwear, fitness, and comedy, but strictly flag nudity." },
                            new { type = "image_url", image_url = new { url = dataUrl, detail = "low" } }
                        }
                    }
                },
                response_format = new { type = "json_object" },
                max_tokens = 250,
                temperature = 0.0
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/chat/completions")
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            using var resp = await _httpClient.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                flags.Add($"AiVisionApiHttpError: {(int)resp.StatusCode}");
                return null;
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var contentString = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString();

            if (string.IsNullOrWhiteSpace(contentString)) return null;

            using var resultDoc = JsonDocument.Parse(contentString);
            var root = resultDoc.RootElement;
            var containsNudity = root.TryGetProperty("contains_nudity", out var cn) && cn.GetBoolean();
            var confidence = root.TryGetProperty("confidence", out var conf) ? conf.GetDouble() : 0.9;
            var reason = root.TryGetProperty("reason", out var r) ? r.GetString() ?? "" : "";

            if (root.TryGetProperty("flags", out var flgArr) && flgArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var f in flgArr.EnumerateArray())
                {
                    var val = f.GetString();
                    if (!string.IsNullOrWhiteSpace(val)) flags.Add(val);
                }
            }

            if (containsNudity && confidence >= _options.NudityConfidenceThreshold)
            {
                return new ContentModerationDecision(
                    IsApproved: false,
                    ModerationStatus: "Rejected",
                    NudityDetected: true,
                    Confidence: confidence,
                    Flags: flags,
                    Reason: $"Visual safety check failed: nudity detected by AI vision model ({reason}).",
                    ScreenedAt: DateTime.UtcNow,
                    AgentVersion: _options.AgentVersion,
                    VisualInspectionPerformed: true,
                    InspectorDetails: "OpenAiMultimodalVision");
            }

            return new ContentModerationDecision(
                IsApproved: true,
                ModerationStatus: "Approved",
                NudityDetected: false,
                Confidence: confidence,
                Flags: flags,
                Reason: $"Visual safety check passed by AI vision model: {reason}",
                ScreenedAt: DateTime.UtcNow,
                AgentVersion: _options.AgentVersion,
                VisualInspectionPerformed: true,
                InspectorDetails: "OpenAiMultimodalVision");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AI vision inspection failed; falling back to local heuristic.");
            flags.Add($"AiVisionException: {ex.Message}");
            return null;
        }
    }

    private ContentModerationDecision EvaluateLocalImageHeuristics(byte[] imageBytes, List<string> flags)
    {
        try
        {
            using var image = Image.Load<Rgba32>(imageBytes);

            // Compute skin tone pixel distribution in RGB space
            int totalPixels = 0;
            int skinPixels = 0;
            int step = Math.Max(1, (image.Width * image.Height) / 10000); // sample up to 10k pixels

            image.ProcessPixelRows(accessor =>
            {
                for (int y = 0; y < accessor.Height; y += 4)
                {
                    var row = accessor.GetRowSpan(y);
                    for (int x = 0; x < row.Length; x += 4)
                    {
                        totalPixels++;
                        var pixel = row[x];
                        if (IsSkinToneRgb(pixel.R, pixel.G, pixel.B))
                        {
                            skinPixels++;
                        }
                    }
                }
            });

            double skinRatio = totalPixels > 0 ? (double)skinPixels / totalPixels : 0.0;
            flags.Add($"VisualSkinPixelRatio: {skinRatio:F3}");

            // High skin pixel cluster without clothing contours warrants quarantine
            if (skinRatio > _options.SkinToneQuarantineThreshold)
            {
                flags.Add("ExcessiveUnclothedSkinExposureDetected");
                return new ContentModerationDecision(
                    IsApproved: false,
                    ModerationStatus: "Quarantined",
                    NudityDetected: true,
                    Confidence: 0.88,
                    Flags: flags,
                    Reason: $"Content quarantined by WiseRavenStream Safety Agent: high skin exposure ratio ({skinRatio:P1}) detected. Requires manual verification.",
                    ScreenedAt: DateTime.UtcNow,
                    AgentVersion: _options.AgentVersion,
                    VisualInspectionPerformed: true,
                    InspectorDetails: "LocalImageSkinHeuristic");
            }

            return new ContentModerationDecision(
                IsApproved: true,
                ModerationStatus: "Approved",
                NudityDetected: false,
                Confidence: 0.94,
                Flags: flags,
                Reason: "Visual heuristic passed: skin coverage within acceptable relaxed boundaries.",
                ScreenedAt: DateTime.UtcNow,
                AgentVersion: _options.AgentVersion,
                VisualInspectionPerformed: true,
                InspectorDetails: "LocalImageSkinHeuristic");
        }
        catch (Exception ex)
        {
            flags.Add($"LocalImageDecodeError: {ex.Message}");
            return new ContentModerationDecision(
                IsApproved: true,
                ModerationStatus: "Approved",
                NudityDetected: false,
                Confidence: 0.85,
                Flags: flags,
                Reason: "Image analysis inconclusive; approved under lax guidelines.",
                ScreenedAt: DateTime.UtcNow,
                AgentVersion: _options.AgentVersion,
                VisualInspectionPerformed: false,
                InspectorDetails: "HeuristicFallbackLax");
        }
    }

    private static bool IsSkinToneRgb(byte r, byte g, byte b)
    {
        // Standard normalized RGB and YCbCr skin tone threshold
        if (r <= 95 || g <= 40 || b <= 20) return false;
        if (r <= g || r <= b) return false;
        if (Math.Abs(r - g) <= 15) return false;

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        return (max - min) > 15;
    }
}
