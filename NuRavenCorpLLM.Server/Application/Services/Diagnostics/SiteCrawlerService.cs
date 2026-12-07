using System.Diagnostics;
using System.Text.RegularExpressions;

namespace NuRavenCorpLLM.Application.Services.Diagnostics;

public sealed record CrawlRequest(
    string TargetUrl,
    int MaxDepth = 2,
    int MaxPages = 60,
    bool SameDomainOnly = true,
    int TimeoutSeconds = 10);

public sealed record CrawledPage(
    string Url,
    int StatusCode,
    string? RedirectTo,
    double LatencyMs,
    string? Error,
    IReadOnlyList<string> OutboundLinks);

public sealed record CrawlIssue(
    string Url,
    string Kind,
    int? StatusCode,
    string? Detail,
    string? FoundOn);

public sealed record CrawlResult(
    string BaseUrl,
    DateTimeOffset StartedAt,
    DateTimeOffset FinishedAt,
    IReadOnlyList<CrawledPage> Pages,
    IReadOnlyList<CrawlIssue> Issues,
    int TotalLinksDiscovered);

public sealed class SiteCrawlerService
{
    private static readonly Regex HrefPattern = new(
        @"href\s*=\s*[""'`]([^""'`\s>]+)[""'`]",
        RegexOptions.Compiled | RegexOptions.IgnoreCase,
        TimeSpan.FromMilliseconds(300));

    private readonly IHttpClientFactory _factory;
    private readonly ILogger<SiteCrawlerService> _logger;

    public SiteCrawlerService(IHttpClientFactory factory, ILogger<SiteCrawlerService> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task<CrawlResult> CrawlAsync(CrawlRequest request, CancellationToken ct = default)
    {
        var startedAt = DateTimeOffset.UtcNow;

        if (!Uri.TryCreate(request.TargetUrl.Trim(), UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != "http" && baseUri.Scheme != "https"))
        {
            return new CrawlResult(request.TargetUrl, startedAt, DateTimeOffset.UtcNow,
                Array.Empty<CrawledPage>(),
                new[] { new CrawlIssue(request.TargetUrl, "invalid_url", null, "URL must be absolute http/https.", null) },
                0);
        }

        var maxDepth = Math.Clamp(request.MaxDepth, 1, 5);
        var maxPages = Math.Clamp(request.MaxPages, 1, 100);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds, 3, 30));

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Url, int Depth)>();
        var seed = NormalizeUrl(baseUri, baseUri.ToString());
        if (seed is not null) queue.Enqueue((seed, 0));

        var pages = new List<CrawledPage>();
        var issues = new List<CrawlIssue>();
        int totalLinks = 0;

        using var http = _factory.CreateClient("SiteCrawler");
        http.Timeout = timeout + TimeSpan.FromSeconds(5);

        while (queue.Count > 0 && pages.Count < maxPages && !ct.IsCancellationRequested)
        {
            var (url, depth) = queue.Dequeue();
            if (!visited.Add(url)) continue;

            var page = await FetchPageAsync(http, url, timeout, ct);
            pages.Add(page);

            if (page.StatusCode >= 400)
                issues.Add(new CrawlIssue(url,
                    page.StatusCode >= 500 ? "server_error" : "broken",
                    page.StatusCode, $"HTTP {page.StatusCode}", null));
            else if (page.Error is not null)
                issues.Add(new CrawlIssue(url, "timeout", null, page.Error, null));
            else if (page.RedirectTo is not null)
                issues.Add(new CrawlIssue(url, "redirect", page.StatusCode, $"→ {page.RedirectTo}", null));

            if (depth < maxDepth)
            {
                totalLinks += page.OutboundLinks.Count;
                foreach (var link in page.OutboundLinks)
                {
                    if (request.SameDomainOnly && !IsSameDomain(baseUri, link)) continue;
                    var norm = NormalizeUrl(baseUri, link);
                    if (norm is not null && !visited.Contains(norm))
                        queue.Enqueue((norm, depth + 1));
                }
            }
        }

        // Surface dead links found across crawled pages
        foreach (var page in pages)
        {
            foreach (var link in page.OutboundLinks)
            {
                var norm = NormalizeUrl(baseUri, link);
                if (norm is null || !visited.Contains(norm)) continue;
                var target = pages.FirstOrDefault(p =>
                    string.Equals(p.Url, norm, StringComparison.OrdinalIgnoreCase));
                if (target is { StatusCode: >= 400 }
                    && !issues.Any(i => i.Url == norm && i.FoundOn == page.Url))
                {
                    issues.Add(new CrawlIssue(norm, "dead_link", target.StatusCode,
                        $"Referenced from {page.Url}", page.Url));
                }
            }
        }

        return new CrawlResult(baseUri.ToString(), startedAt, DateTimeOffset.UtcNow,
            pages, issues, totalLinks);
    }

    private async Task<CrawledPage> FetchPageAsync(
        HttpClient http, string url, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);

            using var response = await http.GetAsync(url,
                HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var latency = sw.Elapsed.TotalMilliseconds;

            string? redirectTo = null;
            if ((int)response.StatusCode is >= 301 and <= 308)
                redirectTo = response.Headers.Location?.ToString();

            var links = Array.Empty<string>();
            var ct2 = response.Content.Headers.ContentType?.MediaType ?? "";
            if (response.IsSuccessStatusCode && ct2.Contains("html", StringComparison.OrdinalIgnoreCase))
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readCts.CancelAfter(TimeSpan.FromSeconds(5));
                var html = await response.Content.ReadAsStringAsync(readCts.Token);
                links = ExtractLinks(html);
            }

            return new CrawledPage(url, (int)response.StatusCode, redirectTo, latency, null, links);
        }
        catch (OperationCanceledException)
        {
            return new CrawledPage(url, 0, null, sw.Elapsed.TotalMilliseconds,
                "Timeout", Array.Empty<string>());
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Crawl error {Url}: {Message}", url, ex.Message);
            return new CrawledPage(url, 0, null, sw.Elapsed.TotalMilliseconds,
                ex.Message, Array.Empty<string>());
        }
    }

    private static string[] ExtractLinks(string html)
    {
        try
        {
            return HrefPattern.Matches(html)
                .Select(m => m.Groups[1].Value.Trim())
                .Where(h => !string.IsNullOrWhiteSpace(h)
                    && !h.StartsWith('#')
                    && !h.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
                    && !h.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
                    && !h.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToArray();
        }
        catch (RegexMatchTimeoutException)
        {
            return Array.Empty<string>();
        }
    }

    private static string? NormalizeUrl(Uri baseUri, string href)
    {
        try
        {
            if (Uri.TryCreate(href, UriKind.Absolute, out var abs))
                return abs.GetLeftPart(UriPartial.Path).TrimEnd('/');
            if (Uri.TryCreate(baseUri, href, out var rel))
                return rel.GetLeftPart(UriPartial.Path).TrimEnd('/');
        }
        catch { /* ignore */ }
        return null;
    }

    private static bool IsSameDomain(Uri baseUri, string href)
    {
        try
        {
            if (!Uri.TryCreate(href, UriKind.Absolute, out var target))
                return true; // relative link
            return string.Equals(baseUri.Host, target.Host, StringComparison.OrdinalIgnoreCase);
        }
        catch { return true; }
    }
}
