namespace NeurocentricAI.Api.Retrieval;

public sealed record RetrievalStep(string Query, IReadOnlyList<RetrievedChunk> Results);

public sealed class AgenticRetriever(IRetriever inner, ILogger<AgenticRetriever> log)
{
    public async Task<RetrievalStep> RunAsync(Guid knowledgeBaseId, string query, CancellationToken ct)
    {
        var hits = await inner.RetrieveAsync(knowledgeBaseId, query, 6, ct);
        log.LogInformation("Retrieved {HitCount} chunks for query {Query}", hits.Count, query);
        return new RetrievalStep(query, hits);
    }
}
