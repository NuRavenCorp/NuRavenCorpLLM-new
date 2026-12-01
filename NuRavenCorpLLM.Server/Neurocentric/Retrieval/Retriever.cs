using Microsoft.EntityFrameworkCore;
using NeurocentricAI.Api.Data;
using NeurocentricAI.Api.Ingestion;
using Pgvector.EntityFrameworkCore;

namespace NeurocentricAI.Api.Retrieval;

public sealed record RetrievedChunk(Guid ChunkId, Guid DocumentId, string Text, double Score);

public interface IRetriever
{
    Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(Guid knowledgeBaseId, string query, int k, CancellationToken ct);
}

public sealed class HybridRetriever(AppDbContext db, IEmbedder embedder, IReranker reranker) : IRetriever
{
    private const int RrfK = 60;

    public async Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(Guid knowledgeBaseId, string query, int k, CancellationToken ct)
    {
        var qvec = await embedder.EmbedAsync(query, ct);

        var vectorTask = db.Chunks
            .Where(c => c.KnowledgeBaseId == knowledgeBaseId)
            .OrderBy(c => c.Embedding.CosineDistance(qvec))
            .Take(30)
            .Select(c => new ChunkProjection(c.Id, c.DocumentId, c.Text))
            .ToListAsync(ct);

        var bm25Task = db.Chunks
            .FromSqlInterpolated($"""
                SELECT "Id", "DocumentId", "KnowledgeBaseId", "Text", "Embedding"
                FROM nc_chunks
                WHERE "KnowledgeBaseId" = {knowledgeBaseId}
                  AND "SearchVector" @@ plainto_tsquery('english', {query})
                ORDER BY ts_rank("SearchVector", plainto_tsquery('english', {query})) DESC
                LIMIT 30
                """)
            .AsNoTracking()
            .Select(c => new ChunkProjection(c.Id, c.DocumentId, c.Text))
            .ToListAsync(ct);

        await Task.WhenAll(vectorTask, bm25Task);
        var vector = await vectorTask;
        var bm25 = await bm25Task;

        var scores = new Dictionary<Guid, (double Score, Guid DocumentId, string Text)>();
        Accumulate(scores, vector);
        Accumulate(scores, bm25);

        var fused = scores
            .OrderByDescending(entry => entry.Value.Score)
            .Take(30)
            .Select(entry => new RetrievedChunk(entry.Key, entry.Value.DocumentId, entry.Value.Text, entry.Value.Score))
            .ToList();

        return await reranker.RerankAsync(query, fused, k, ct);
    }

    private static void Accumulate(
        IDictionary<Guid, (double Score, Guid DocumentId, string Text)> scores,
        IReadOnlyList<ChunkProjection> rows)
    {
        for (var index = 0; index < rows.Count; index++)
        {
            var row = rows[index];
            var increment = 1.0 / (RrfK + index + 1);
            if (scores.TryGetValue(row.Id, out var current))
            {
                scores[row.Id] = (current.Score + increment, current.DocumentId, current.Text);
            }
            else
            {
                scores[row.Id] = (increment, row.DocumentId, row.Text);
            }
        }
    }

    private sealed record ChunkProjection(Guid Id, Guid DocumentId, string Text);
}
