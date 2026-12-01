using System.Net.Http.Json;

namespace NeurocentricAI.Api.Retrieval;

/// <summary>
/// Reranker that uses Ollama's native POST /api/rerank endpoint —
/// a single round-trip for the entire candidate list.
/// </summary>
public sealed class BatchReranker(
    IConfiguration configuration,
    HttpClient httpClient,
    ILogger<BatchReranker> log) : IReranker
{
    public async Task<IReadOnlyList<RetrievedChunk>> RerankAsync(
        string query,
        IReadOnlyList<RetrievedChunk> candidates,
        int topK,
        CancellationToken ct)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        var baseUrl = (configuration["Ollama:Url"] ?? "http://localhost:11434").TrimEnd('/');
        var model = configuration["Ollama:RerankerModel"] ?? configuration["Ollama:GeneralModel"] ?? "qwen2.5:7b-instruct";

        try
        {
            using var response = await httpClient.PostAsJsonAsync(
                $"{baseUrl}/api/rerank",
                new
                {
                    model,
                    query,
                    documents = candidates.Select(c => c.Text).ToArray()
                },
                ct);

            if (!response.IsSuccessStatusCode)
            {
                log.LogWarning("Ollama /api/rerank returned {Status}; using RRF order", response.StatusCode);
                return candidates.Take(topK).ToList();
            }

            var body = await response.Content.ReadFromJsonAsync<RerankResponse>(cancellationToken: ct);
            if (body?.results is null || body.results.Length == 0)
            {
                return candidates.Take(topK).ToList();
            }

            return body.results
                .OrderByDescending(r => r.relevance_score)
                .Take(topK)
                .Select(r => candidates[r.index] with { Score = r.relevance_score })
                .ToList();
        }
        catch (Exception ex)
        {
            // /api/rerank may not exist on older Ollama builds — degrade gracefully.
            log.LogWarning(ex, "Batch rerank failed; falling back to RRF ranking");
            return candidates.Take(topK).ToList();
        }
    }

    private sealed record RerankResponse(RerankResult[] results);
    private sealed record RerankResult(int index, double relevance_score);
}
