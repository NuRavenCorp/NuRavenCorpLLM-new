using Microsoft.EntityFrameworkCore;
using NeurocentricAI.Api.Data;
using NeurocentricAI.Api.Observability;

namespace NeurocentricAI.Api.Ingestion;

public static class IngestionEndpoints
{
    public static IEndpointRouteBuilder MapIngestionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/documents", async (
            IFormFile file,
            Guid kbId,
            AppDbContext db,
            IngestionQueue queue,
            CancellationToken ct) =>
        {
            if (file is null || file.Length <= 0)
            {
                return Results.BadRequest(new { message = "A non-empty file is required." });
            }

            var kbExists = await db.KnowledgeBases.AnyAsync(kb => kb.Id == kbId, ct);
            if (!kbExists)
            {
                return Results.BadRequest(new { message = "Knowledge base not found." });
            }

            var id = Guid.NewGuid();
            var uploadsRoot = Path.Combine(AppContext.BaseDirectory, "uploads");
            Directory.CreateDirectory(uploadsRoot);
            var extension = Path.GetExtension(file.FileName);
            var storedName = $"{id:N}{extension}";
            var storagePath = Path.Combine(uploadsRoot, storedName);

            await using (var stream = File.Create(storagePath))
            {
                await file.CopyToAsync(stream, ct);
            }

            var doc = new Document
            {
                Id = id,
                KnowledgeBaseId = kbId,
                FileName = Path.GetFileName(file.FileName),
                ContentType = file.ContentType,
                StoragePath = storagePath,
                Status = "pending"
            };
            db.Documents.Add(doc);
            await db.SaveChangesAsync(ct);

            await queue.EnqueueAsync(new IngestionJob(doc.Id), ct);
            return Results.Ok(new { doc.Id });
        }).DisableAntiforgery().RequireAuthorization().WithMetadata(new AuditAttribute());

        app.MapGet("/api/documents/{id:guid}", async (Guid id, AppDbContext db, CancellationToken ct) =>
            await db.Documents.FindAsync([id], ct) is { } document
                ? Results.Ok(document)
                : Results.NotFound()).RequireAuthorization();

        return app;
    }
}
