using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NeurocentricAI.Api.Data;

namespace NeurocentricAI.Api.Ingestion;

public sealed class IngestionWorker(
    IngestionQueue queue,
    IServiceScopeFactory scopes,
    IHubContext<IngestionHub> hub,
    ILogger<IngestionWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await foreach (var job in queue.ReadAllAsync(ct))
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var doc = await db.Documents.FirstOrDefaultAsync(d => d.Id == job.DocumentId, ct);
            if (doc is null)
            {
                log.LogWarning("Ingestion doc not found {DocumentId}", job.DocumentId);
                continue;
            }

            var parser = scope.ServiceProvider.GetServices<IDocumentParser>()
                .FirstOrDefault(p => p.CanParse(doc));
            if (parser is null)
            {
                doc.Status = "failed";
                doc.Error = $"No parser registered for {doc.FileName}";
                await db.SaveChangesAsync(ct);
                await SetStatus(hub, doc.Id, doc.Status, 0, ct);
                continue;
            }

            var chunker = scope.ServiceProvider.GetRequiredService<IChunker>();
            var embedder = scope.ServiceProvider.GetRequiredService<IEmbedder>();

            try
            {
                await SetStatus(hub, doc.Id, "processing", 0, ct);
                doc.Status = "processing";
                doc.Error = null;
                await db.SaveChangesAsync(ct);

                var text = await parser.ParseAsync(doc, ct);
                var chunks = chunker.Chunk(text);
                for (var i = 0; i < chunks.Count; i++)
                {
                    var vector = await embedder.EmbedAsync(chunks[i], ct);
                    db.Chunks.Add(new Chunk
                    {
                        Id = Guid.NewGuid(),
                        DocumentId = doc.Id,
                        KnowledgeBaseId = doc.KnowledgeBaseId,
                        Text = chunks[i],
                        Embedding = vector
                    });
                    await SetStatus(hub, doc.Id, "processing", (i + 1) * 100 / chunks.Count, ct);
                }

                doc.Status = "completed";
                await db.SaveChangesAsync(ct);
                await SetStatus(hub, doc.Id, "completed", 100, ct);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Ingestion failed {DocumentId}", doc.Id);
                doc.Status = "failed";
                doc.Error = ex.Message;
                await db.SaveChangesAsync(ct);
                await SetStatus(hub, doc.Id, "failed", 0, ct);
            }
        }
    }

    private static Task SetStatus(IHubContext<IngestionHub> hub, Guid id, string status, int pct, CancellationToken ct)
        => hub.Clients.All.SendAsync("status", new { id, status, pct }, ct);
}
