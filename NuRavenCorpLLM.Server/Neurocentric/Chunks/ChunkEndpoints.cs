using Microsoft.EntityFrameworkCore;
using NeurocentricAI.Api.Data;
using System.Security.Claims;

namespace NeurocentricAI.Api.Chunks;

public static class ChunkEndpoints
{
    public static IEndpointRouteBuilder MapChunkEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/chunks/{id:guid}", async (Guid id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userIdRaw = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdRaw, out _))
            {
                return Results.Unauthorized();
            }

            var chunk = await db.Chunks.FindAsync([id], ct);
            if (chunk is null)
            {
                return Results.NotFound();
            }

            var kbAllowed = await db.KnowledgeBases.AnyAsync(kb => kb.Id == chunk.KnowledgeBaseId, ct);
            if (!kbAllowed)
            {
                return Results.NotFound();
            }

            var document = await db.Documents.FindAsync([chunk.DocumentId], ct);
            return Results.Ok(new
            {
                chunk.Id,
                chunk.Text,
                chunk.DocumentId,
                DocumentName = document?.FileName
            });
        }).RequireAuthorization();

        return app;
    }
}
