using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Infrastructure.Observability;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/admin/performance")]
[Authorize(Roles = "Admin,Moderator")]
public sealed class AdminPerformanceController(IRoutePerformanceCollector collector) : ControllerBase
{
    [HttpGet("routes")]
    public IActionResult RouteReport([FromQuery] int top = 25, [FromQuery] int minRequests = 1)
    {
        var snapshot = collector.Snapshot();
        var safeTop = Math.Clamp(top, 1, 200);
        var safeMin = Math.Clamp(minRequests, 1, int.MaxValue);

        var routes = snapshot.Routes
            .Where(r => r.RequestCount >= safeMin)
            .OrderByDescending(r => r.AverageLatencyMs)
            .Take(safeTop)
            .ToArray();

        var slow = routes.Where(r => r.AverageLatencyMs >= 500).ToArray();
        var errorProne = routes
            .Where(r => r.RequestCount > 0 && (double)r.ErrorCount / r.RequestCount >= 0.05)
            .OrderByDescending(r => (double)r.ErrorCount / r.RequestCount)
            .Take(10)
            .ToArray();

        return Ok(new
        {
            snapshot.StartedAt,
            uptimeMinutes = Math.Round(snapshot.Uptime.TotalMinutes, 2),
            snapshot.TotalRequests,
            routesReturned = routes.Length,
            slowRouteThresholdMs = 500,
            slowRoutes = slow.Select(r => new
            {
                r.Route,
                r.RequestCount,
                r.AverageLatencyMs,
                r.MaxLatencyMs
            }),
            highErrorRoutes = errorProne.Select(r => new
            {
                r.Route,
                r.RequestCount,
                r.ErrorCount,
                errorRate = Math.Round((double)r.ErrorCount / r.RequestCount, 4)
            }),
            routes
        });
    }
}
