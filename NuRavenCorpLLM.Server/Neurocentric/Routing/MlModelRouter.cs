using Microsoft.Extensions.AI;
using NeurocentricAI.Api.Ingestion;

namespace NeurocentricAI.Api.Routing;

public sealed class MlModelRouter(
    IServiceScopeFactory scopes,
    ILogger<MlModelRouter> log) : IModelRouter
{
    private static readonly Dictionary<ModelTarget, float[]> Centroids = new();
    private static readonly object Sync = new();

    public ModelTarget Route(IEnumerable<ChatMessage> messages)
    {
        var query = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(query))
        {
            return ModelTarget.General;
        }

        float[] queryVector;
        try
        {
            using var scope = scopes.CreateScope();
            var embedder = scope.ServiceProvider.GetRequiredService<IEmbedder>();
            queryVector = embedder.EmbedAsync(query, default).GetAwaiter().GetResult().ToArray();
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "ML routing fallback to general model");
            return ModelTarget.General;
        }

        lock (Sync)
        {
            if (Centroids.Count < 2)
            {
                return ModelTarget.General;
            }

            var best = Centroids
                .Select(entry => (Target: entry.Key, Similarity: Cosine(queryVector, entry.Value)))
                .OrderByDescending(entry => entry.Similarity)
                .First();

            log.LogDebug("Routed query to {Target} with sim {Similarity:F3}", best.Target, best.Similarity);
            return best.Target;
        }
    }

    public void SetCentroid(ModelTarget target, float[] vector)
    {
        lock (Sync)
        {
            Centroids[target] = vector;
        }
    }

    private static double Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length)
        {
            return 0;
        }

        double dot = 0;
        double na = 0;
        double nb = 0;
        for (var index = 0; index < a.Length; index++)
        {
            dot += a[index] * b[index];
            na += a[index] * a[index];
            nb += b[index] * b[index];
        }

        return dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-9);
    }
}
