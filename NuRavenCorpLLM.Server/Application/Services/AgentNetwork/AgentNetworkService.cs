using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NuRavenCorpLLM.Application.Services.Ai;

namespace NuRavenCorpLLM.Application.Services.AgentNetwork;

public sealed class AgentNetworkService : IAgentNetworkService
{
    private readonly HttpClient _http;
    private readonly IOptionsMonitor<AgentNetworkOptions> _options;
    private readonly ILlmIntentRouter _intentRouter;
    private readonly ILogger<AgentNetworkService> _logger;

    public AgentNetworkService(
        HttpClient http,
        IOptionsMonitor<AgentNetworkOptions> options,
        ILlmIntentRouter intentRouter,
        ILogger<AgentNetworkService> logger)
    {
        _http = http;
        _options = options;
        _intentRouter = intentRouter;
        _logger = logger;
    }

    public Task<IReadOnlyList<AgentSiteDescriptor>> GetSitesAsync(CancellationToken ct = default)
    {
        var sites = _options.CurrentValue.Sites
            .Select(s => new AgentSiteDescriptor
            {
                Key = s.Key,
                Name = string.IsNullOrWhiteSpace(s.Name) ? s.Key : s.Name,
                BaseUrl = s.BaseUrl,
                Enabled = s.Enabled
            })
            .ToList();

        return Task.FromResult<IReadOnlyList<AgentSiteDescriptor>>(sites);
    }

    public async Task<IReadOnlyList<AgentSiteHealth>> CheckHealthAsync(CancellationToken ct = default)
    {
        var list = new List<AgentSiteHealth>();
        var timeoutSeconds = Math.Clamp(_options.CurrentValue.DefaultTimeoutSeconds, 5, 120);
        _http.Timeout = TimeSpan.FromSeconds(timeoutSeconds);

        foreach (var site in _options.CurrentValue.Sites.Where(s => s.Enabled))
        {
            var endpoint = BuildEndpoint(site.BaseUrl, site.HealthPath);
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, endpoint);
                using var resp = await _http.SendAsync(req, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);

                list.Add(new AgentSiteHealth
                {
                    Key = site.Key,
                    Name = string.IsNullOrWhiteSpace(site.Name) ? site.Key : site.Name,
                    HealthEndpoint = endpoint,
                    StatusCode = (int)resp.StatusCode,
                    Success = resp.IsSuccessStatusCode,
                    ResponsePreview = Truncate(body, 180)
                });
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Health probe failed for site {SiteKey}", site.Key);
                list.Add(new AgentSiteHealth
                {
                    Key = site.Key,
                    Name = string.IsNullOrWhiteSpace(site.Name) ? site.Key : site.Name,
                    HealthEndpoint = endpoint,
                    StatusCode = 0,
                    Success = false,
                    ResponsePreview = ex.Message
                });
            }
        }

        return list;
    }

    public async Task<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        string? bearerToken,
        CancellationToken ct = default)
    {
        var target = (request.TargetSite ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(target) ||
            target.Equals("local", StringComparison.OrdinalIgnoreCase) ||
            target.Equals("nuravencorpllm", StringComparison.OrdinalIgnoreCase))
        {
            var routed = await _intentRouter.RouteAsync(
                string.IsNullOrWhiteSpace(request.Prompt) ? request.Intent : request.Prompt,
                ct);

            var localResponse = JsonSerializer.Serialize(new
            {
                message = "Local intent route generated.",
                request.Intent,
                request.Prompt,
                request.Context
            });

            return new AgentExecutionResult
            {
                TargetSite = "nuravencorpllm",
                Success = true,
                StatusCode = 200,
                Endpoint = "local://intent-router",
                ResponseBody = localResponse,
                LocalIntentRoute = routed
            };
        }

        var site = _options.CurrentValue.Sites.FirstOrDefault(s =>
            s.Enabled &&
            s.Key.Equals(target, StringComparison.OrdinalIgnoreCase));

        if (site == null)
        {
            throw new InvalidOperationException($"Unknown or disabled target site '{target}'.");
        }

        var endpoint = BuildEndpoint(site.BaseUrl, site.RouterPath);
        var timeoutSeconds = Math.Clamp(_options.CurrentValue.DefaultTimeoutSeconds, 5, 120);
        _http.Timeout = TimeSpan.FromSeconds(timeoutSeconds);

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }

        var appKey = !string.IsNullOrWhiteSpace(site.AppKey)
            ? site.AppKey
            : _options.CurrentValue.CrossAppApiKey;
        if (!string.IsNullOrWhiteSpace(appKey))
        {
            req.Headers.Remove("X-API-Key");
            req.Headers.TryAddWithoutValidation("X-API-Key", appKey);
        }

        var proxyBody = JsonSerializer.Serialize(new
        {
            sourceSite = string.IsNullOrWhiteSpace(request.SourceSite) ? "nuravencorpllm" : request.SourceSite,
            targetSite = site.Key,
            intent = request.Intent,
            prompt = request.Prompt,
            context = request.Context,
            payload = request.Payload
        });

        req.Content = new StringContent(proxyBody, Encoding.UTF8, "application/json");

        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        return new AgentExecutionResult
        {
            TargetSite = site.Key,
            Success = resp.IsSuccessStatusCode,
            StatusCode = (int)resp.StatusCode,
            Endpoint = endpoint,
            ResponseBody = body
        };
    }

    private static string BuildEndpoint(string baseUrl, string path)
    {
        var trimmedBase = (baseUrl ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmedBase))
        {
            throw new InvalidOperationException("AgentNetwork site BaseUrl is required.");
        }

        var trimmedPath = "/" + (path ?? string.Empty).Trim().TrimStart('/');
        return $"{trimmedBase}{trimmedPath}";
    }

    private static string Truncate(string value, int max)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= max)
        {
            return value;
        }

        return value[..max];
    }
}
