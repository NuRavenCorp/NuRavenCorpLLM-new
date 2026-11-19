// Application/Services/Assistant/RagRetriever.cs
using Microsoft.Extensions.Caching.Memory;
using NuRavenCorpLLM.Infrastructure.Vector;

namespace NuRavenCorpLLM.Application.Services.Assistant;

public record CraftContext(
    IReadOnlyList<CraftPrincipleHit> Principles,
    IReadOnlyList<CraftInsightHit> Insights);

public interface IRagRetriever
{
    Task<IReadOnlyList<RagHit>> RetrieveAsync(string query, int topK, double minScore, CancellationToken ct = default);
    Task<CraftContext> RetrieveCraftAsync(string query, int topK, CancellationToken ct = default);
}

public class RagRetriever : IRagRetriever
{
    private readonly IEmbeddingService _embeddings;
    private readonly IPgVectorStore _store;
    private readonly IMemoryCache _cache;

    public RagRetriever(IEmbeddingService embeddings, IPgVectorStore store, IMemoryCache cache)
    {
        _embeddings = embeddings; _store = store; _cache = cache;
    }

    public async Task<IReadOnlyList<RagHit>> RetrieveAsync(
        string query, int topK, double minScore, CancellationToken ct = default)
    {
        // Cache key includes minScore so different thresholds don't share results.
        var key = $"rag:{query.GetHashCode()}:{topK}:{minScore:F2}";
        if (_cache.TryGetValue(key, out IReadOnlyList<RagHit>? cached)) return cached!;

        var embedding = await _embeddings.EmbedAsync(query, ct);
        // Fetch extra candidates so that client-side minScore filtering still
        // returns a full topK set when some candidates fall below the threshold.
        var fetchK = topK * 2;
        var hits = (await _store.SimilaritySearchAsync(embedding, fetchK, minScore, ct))
            .Take(topK)
            .ToList();

        _cache.Set(key, hits, TimeSpan.FromMinutes(2));
        return hits;
    }

    public async Task<CraftContext> RetrieveCraftAsync(
        string query, int topK, CancellationToken ct = default)
    {
        var key = $"craft:{query.GetHashCode()}:{topK}";
        if (_cache.TryGetValue(key, out CraftContext? cached)) return cached!;

        var embedding = await _embeddings.EmbedAsync(query, ct);
        var principles = await _store.SearchCraftPrinciplesAsync(embedding, domain: string.Empty, topK, ct);
        var insights = await _store.SearchCraftInsightsAsync(embedding, topK, ct);

        var result = new CraftContext(principles, insights);
        _cache.Set(key, result, TimeSpan.FromMinutes(2));
        return result;
    }
}