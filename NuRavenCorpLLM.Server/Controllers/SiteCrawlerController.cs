using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.Contracts;
using NuRavenCorpLLM.Application.Services.Diagnostics;
using System.Text.Json;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/neurocentric/crawler")]
[Route("agent/neurocentric/crawler")]
[Authorize]
public sealed class SiteCrawlerController : ControllerBase
{
    private readonly SiteCrawlerService _crawler;
    private readonly INeurocentricPipelineService _pipeline;
    private readonly ILogger<SiteCrawlerController> _logger;

    public SiteCrawlerController(
        SiteCrawlerService crawler,
        INeurocentricPipelineService pipeline,
        ILogger<SiteCrawlerController> logger)
    {
        _crawler = crawler;
        _pipeline = pipeline;
        _logger = logger;
    }

    /// <summary>
    /// Crawl a target URL and return a route map with any discovered issues.
    /// </summary>
    [HttpPost("scan")]
    public async Task<IActionResult> Scan([FromBody] ScanRequestDto? dto, CancellationToken ct)
    {
        if (dto is null || string.IsNullOrWhiteSpace(dto.TargetUrl))
            return BadRequest(new { message = "targetUrl is required." });

        var request = new CrawlRequest(
            dto.TargetUrl.Trim(),
            MaxDepth: dto.MaxDepth is > 0 and <= 5 ? dto.MaxDepth : 2,
            MaxPages: dto.MaxPages is > 0 and <= 100 ? dto.MaxPages : 60,
            SameDomainOnly: dto.SameDomainOnly ?? true,
            TimeoutSeconds: dto.TimeoutSeconds is > 0 and <= 30 ? dto.TimeoutSeconds : 10);

        _logger.LogInformation(
            "Site crawl started for {Url} (depth={Depth}, maxPages={MaxPages})",
            request.TargetUrl, request.MaxDepth, request.MaxPages);

        var result = await _crawler.CrawlAsync(request, ct);

        return Ok(new
        {
            baseUrl = result.BaseUrl,
            startedAt = result.StartedAt,
            finishedAt = result.FinishedAt,
            durationMs = (result.FinishedAt - result.StartedAt).TotalMilliseconds,
            totalPagesVisited = result.Pages.Count,
            totalLinksDiscovered = result.TotalLinksDiscovered,
            issueCount = result.Issues.Count,
            pages = result.Pages.Select(p => new
            {
                p.Url,
                p.StatusCode,
                p.RedirectTo,
                p.LatencyMs,
                p.Error,
                outboundLinkCount = p.OutboundLinks.Count
            }),
            issues = result.Issues,
            routeMap = BuildRouteMap(result)
        });
    }

    /// <summary>
    /// Crawl a site and immediately forward the issue summary to the Neurocentric pipeline
    /// for deep-reasoning repair guidance.
    /// </summary>
    [HttpPost("diagnose")]
    public async Task<IActionResult> Diagnose([FromBody] DiagnoseRequestDto? dto, CancellationToken ct)
    {
        if (dto is null || string.IsNullOrWhiteSpace(dto.TargetUrl))
            return BadRequest(new { message = "targetUrl is required." });

        var request = new CrawlRequest(
            dto.TargetUrl.Trim(),
            MaxDepth: dto.MaxDepth is > 0 and <= 5 ? dto.MaxDepth : 2,
            MaxPages: dto.MaxPages is > 0 and <= 100 ? dto.MaxPages : 40,
            SameDomainOnly: dto.SameDomainOnly ?? true,
            TimeoutSeconds: 10);

        var result = await _crawler.CrawlAsync(request, ct);

        var issueSummary = result.Issues.Count == 0
            ? "No issues detected."
            : string.Join("\n", result.Issues.Select(i =>
                $"[{i.Kind.ToUpperInvariant()}] {i.Url} (HTTP {i.StatusCode ?? 0}) — {i.Detail}"));

        var routeSummary = string.Join("\n", result.Pages
            .OrderBy(p => p.Url)
            .Select(p => $"{p.StatusCode,3}  {p.Url}  ({p.LatencyMs:F0}ms)"));

        var content = $"""
            Neurocentric deep reasoning request: website repair diagnostic from automated crawler.

            Base URL: {result.BaseUrl}
            Pages crawled: {result.Pages.Count}
            Total links discovered: {result.TotalLinksDiscovered}
            Issues found: {result.Issues.Count}
            Duration: {(result.FinishedAt - result.StartedAt).TotalSeconds:F1}s

            === ROUTE MAP ===
            {routeSummary}

            === ISSUES ===
            {issueSummary}

            === INSTRUCTIONS ===
            Analyse these routing/response issues. For each issue:
            1. Identify the root cause.
            2. Provide a minimal code or configuration fix.
            3. Suggest a verification check to confirm the fix.

            Prioritise server errors (5xx) and broken links (404) first.
            """;

        var feedRequest = new NeurocentricFeedRequest(
            Topic: "website_crawler_diagnostic",
            Content: content,
            SessionId: dto.SessionId,
            CorrelationId: $"crawl-{Guid.NewGuid():N}",
            Metadata: JsonSerializer.SerializeToElement(new
            {
                targetUrl = result.BaseUrl,
                pagesCount = result.Pages.Count,
                issueCount = result.Issues.Count,
                path = "crawler_diagnose"
            }));

        var pipelineKey = Request.Headers["X-NR-App-Key"].ToString();
        var pipelineResult = await _pipeline.FeedAsync(feedRequest, pipelineKey, dto.SessionId, ct);

        return Ok(new
        {
            crawl = new
            {
                baseUrl = result.BaseUrl,
                totalPagesVisited = result.Pages.Count,
                issueCount = result.Issues.Count,
                issues = result.Issues
            },
            pipeline = new
            {
                accepted = pipelineResult.Accepted,
                statusCode = pipelineResult.StatusCode,
                sessionId = pipelineResult.SessionId,
                body = pipelineResult.Body
            }
        });
    }

    private static object BuildRouteMap(CrawlResult result)
    {
        var byStatus = result.Pages
            .GroupBy(p => p.StatusCode switch
            {
                0 => "error",
                >= 200 and < 300 => "ok",
                >= 300 and < 400 => "redirect",
                >= 400 and < 500 => "broken",
                _ => "server_error"
            })
            .ToDictionary(g => g.Key, g => g.Count());

        return new
        {
            summary = byStatus,
            entries = result.Pages
                .OrderBy(p => p.Url)
                .Select(p => new
                {
                    p.Url,
                    p.StatusCode,
                    p.RedirectTo,
                    p.LatencyMs,
                    p.Error,
                    category = p.StatusCode switch
                    {
                        0 => "error",
                        >= 200 and < 300 => "ok",
                        >= 300 and < 400 => "redirect",
                        >= 400 and < 500 => "broken",
                        _ => "server_error"
                    }
                })
        };
    }

    public sealed record ScanRequestDto(
        string TargetUrl,
        int MaxDepth = 2,
        int MaxPages = 60,
        bool? SameDomainOnly = true,
        int TimeoutSeconds = 10);

    public sealed record DiagnoseRequestDto(
        string TargetUrl,
        string? SessionId = null,
        int MaxDepth = 2,
        int MaxPages = 40,
        bool? SameDomainOnly = true);
}
