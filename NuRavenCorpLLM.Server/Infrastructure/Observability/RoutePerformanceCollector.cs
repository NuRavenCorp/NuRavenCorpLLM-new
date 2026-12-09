using System.Collections.Concurrent;
using System.Diagnostics;

namespace NuRavenCorpLLM.Infrastructure.Observability;

public sealed record RoutePerformanceSnapshot(
    DateTimeOffset StartedAt,
    TimeSpan Uptime,
    long TotalRequests,
    IReadOnlyList<RoutePerformanceEntry> Routes);

public sealed record RoutePerformanceEntry(
    string Route,
    long RequestCount,
    long ErrorCount,
    double AverageLatencyMs,
    double MaxLatencyMs,
    int LastStatusCode,
    DateTimeOffset LastSeenAt);

public interface IRoutePerformanceCollector
{
    void Record(string route, int statusCode, double elapsedMs);
    RoutePerformanceSnapshot Snapshot();
}

public sealed class RoutePerformanceCollector : IRoutePerformanceCollector
{
    private readonly ConcurrentDictionary<string, RouteStats> _stats = new(StringComparer.OrdinalIgnoreCase);
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private long _totalRequests;

    public void Record(string route, int statusCode, double elapsedMs)
    {
        Interlocked.Increment(ref _totalRequests);
        var stats = _stats.GetOrAdd(route, _ => new RouteStats());
        stats.Record(statusCode, elapsedMs);
    }

    public RoutePerformanceSnapshot Snapshot()
    {
        var entries = _stats
            .Select(kvp => kvp.Value.ToEntry(kvp.Key))
            .OrderByDescending(x => x.AverageLatencyMs)
            .ToArray();

        return new RoutePerformanceSnapshot(
            _startedAt,
            DateTimeOffset.UtcNow - _startedAt,
            Interlocked.Read(ref _totalRequests),
            entries);
    }

    private sealed class RouteStats
    {
        private long _requestCount;
        private long _errorCount;
        private double _totalLatencyMs;
        private double _maxLatencyMs;
        private int _lastStatusCode;
        private long _lastSeenAtUtcTicks;
        private readonly object _lock = new();

        public void Record(int statusCode, double elapsedMs)
        {
            lock (_lock)
            {
                _requestCount++;
                if (statusCode >= 400)
                {
                    _errorCount++;
                }

                _totalLatencyMs += elapsedMs;
                if (elapsedMs > _maxLatencyMs)
                {
                    _maxLatencyMs = elapsedMs;
                }

                _lastStatusCode = statusCode;
                _lastSeenAtUtcTicks = DateTimeOffset.UtcNow.UtcTicks;
            }
        }

        public RoutePerformanceEntry ToEntry(string route)
        {
            lock (_lock)
            {
                var avg = _requestCount == 0 ? 0 : _totalLatencyMs / _requestCount;
                var lastSeen = _lastSeenAtUtcTicks == 0
                    ? DateTimeOffset.MinValue
                    : new DateTimeOffset(_lastSeenAtUtcTicks, TimeSpan.Zero);

                return new RoutePerformanceEntry(
                    route,
                    _requestCount,
                    _errorCount,
                    avg,
                    _maxLatencyMs,
                    _lastStatusCode,
                    lastSeen);
            }
        }
    }
}

public sealed class RoutePerformanceMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IRoutePerformanceCollector collector)
    {
        if (IsStaticAsset(context.Request.Path))
        {
            await next(context);
            return;
        }

        var sw = Stopwatch.StartNew();
        await next(context);
        sw.Stop();

        var route = ResolveRouteKey(context);
        collector.Record(route, context.Response.StatusCode, sw.Elapsed.TotalMilliseconds);
    }

    private static string ResolveRouteKey(HttpContext context)
    {
        var endpoint = context.GetEndpoint();
        if (endpoint is RouteEndpoint routeEndpoint && !string.IsNullOrWhiteSpace(routeEndpoint.RoutePattern.RawText))
        {
            return $"{context.Request.Method} {routeEndpoint.RoutePattern.RawText}";
        }

        var path = context.Request.Path.Value;
        if (!string.IsNullOrWhiteSpace(path))
        {
            return $"{context.Request.Method} {path}";
        }

        return $"{context.Request.Method} <unknown>";
    }

    private static bool IsStaticAsset(PathString path)
    {
        if (!path.HasValue)
        {
            return false;
        }

        var p = path.Value!;
        return p.StartsWith("/assets/", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".css", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".svg", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".woff2", StringComparison.OrdinalIgnoreCase)
               || p.EndsWith(".map", StringComparison.OrdinalIgnoreCase);
    }
}
