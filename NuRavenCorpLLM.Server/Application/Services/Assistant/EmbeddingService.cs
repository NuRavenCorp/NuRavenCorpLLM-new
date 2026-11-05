// Application/Services/Assistant/EmbeddingService.cs
using NuRavenCorpLLM.Application.Algtorithms;
using NuRavenCorpLLM.Core.Interfaces.Repositories.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Infrastructure.Vector;
using NuRavenCorpLLM.Services;
using System.Text.Json;

namespace NuRavenCorpLLM.Application.Services.Assistant;

public interface IEmbeddingService
{
    Task<float[]> EmbedAsync(string text, CancellationToken ct = default);
    Task<int> EmbedAndStoreAsync(AssistantKnowledge item, CancellationToken ct = default);
}

public class EmbeddingService : IEmbeddingService
{
    private readonly ILlmGateway _llm;
    private readonly IPgVectorStore _store;
    private readonly IAssistantKnowledgeRepository _repo;

    public EmbeddingService(ILlmGateway llm, IPgVectorStore store, IAssistantKnowledgeRepository repo)
    {
        _llm = llm; _store = store; _repo = repo;
    }

    public Task<float[]> EmbedAsync(string text, CancellationToken ct = default)
        => _llm.EmbedAsync(text, ct);

    public async Task<int> EmbedAndStoreAsync(AssistantKnowledge item, CancellationToken ct = default)
    {
        var chunks = ChunkingStrategy.Chunk(item.Content, maxTokens: 400, overlap: 50);
        var stored = 0;
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var chunkHash = Hash(chunk);
            if (await _repo.ExistsByContentHashAsync(chunkHash, ct))
            {
                continue;
            }

            var embedding = await _llm.EmbedAsync(chunk, ct);
            var chunkItem = new AssistantKnowledge
            {
                Title = item.Title,
                Content = chunk,
                ContentHash = chunkHash,
                Source = item.Source,
                SourceUrl = item.SourceUrl,
                SourceId = $"{item.SourceId ?? "ingest"}:chunk:{i + 1}/{chunks.Count}",
                Category = item.Category,
                Tags = item.Tags,
                IsPublic = item.IsPublic,
                IsApproved = item.IsApproved,
                ApprovedBy = item.ApprovedBy,
                Metadata = JsonSerializer.SerializeToDocument(new
                {
                    chunkIndex = i + 1,
                    totalChunks = chunks.Count,
                    parentSourceId = item.SourceId,
                    parentContentHash = item.ContentHash,
                    source = item.Source,
                    category = item.Category,
                    ingestedAtUtc = DateTime.UtcNow,
                    parentMetadata = item.Metadata?.RootElement
                }),
                Embedding = embedding,
                TokenCount = ChunkingStrategy.EstimateTokens(chunk)
            };
            await _repo.AddAsync(chunkItem);
            stored++;
        }
        return stored;
    }

    private static string Hash(string s)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(s)));
    }
}