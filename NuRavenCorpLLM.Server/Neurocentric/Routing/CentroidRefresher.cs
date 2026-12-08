using Microsoft.EntityFrameworkCore;
using NeurocentricAI.Api.Data;
using NeurocentricAI.Api.Ingestion;

namespace NeurocentricAI.Api.Routing;

public sealed class CentroidRefresher(
    IServiceScopeFactory scopes,
    MlModelRouter router,
    ILogger<CentroidRefresher> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var embedder = scope.ServiceProvider.GetRequiredService<IEmbedder>();

                var groups = await db.RoutingFeedback
                    .AsNoTracking()
                    .Where(entry => entry.Accepted)
                    .GroupBy(entry => entry.ChosenTarget)
                    .Select(group => new
                    {
                        Target = group.Key,
                        Samples = group
                            .OrderByDescending(entry => entry.CreatedUtc)
                            .Select(entry => entry.QueryText)
                            .Take(50)
                            .ToList()
                    })
                    .ToListAsync(stoppingToken);

                foreach (var group in groups)
                {
                    if (!Enum.TryParse<ModelTarget>(group.Target, true, out var target))
                    {
                        continue;
                    }

                    var vectors = new List<float[]>();
                    foreach (var query in group.Samples)
                    {
                        vectors.Add((await embedder.EmbedAsync(query, stoppingToken)).ToArray());
                    }

                    if (vectors.Count == 0)
                    {
                        continue;
                    }

                    var centroid = new float[vectors[0].Length];
                    foreach (var vector in vectors)
                    {
                        for (var index = 0; index < vector.Length; index++)
                        {
                            centroid[index] += vector[index];
                        }
                    }

                    for (var index = 0; index < centroid.Length; index++)
                    {
                        centroid[index] /= vectors.Count;
                    }

                    router.SetCentroid(target, centroid);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Centroid refresh failed");
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
