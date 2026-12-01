using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using NeurocentricAI.Api.Data;

namespace NeurocentricAI.Api.KnowledgeBases;

public static class KnowledgeBaseEndpoints
{
    public sealed record CreateKb(string Name);

    public static IEndpointRouteBuilder MapKnowledgeBaseEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/kbs", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(await db.KnowledgeBases
                .OrderBy(k => k.CreatedUtc)
                .Select(k => new { k.Id, k.Name, k.CreatedUtc })
                .ToListAsync(ct))).RequireAuthorization();

        app.MapPost("/api/kbs", async (AppDbContext db, ClaimsPrincipal user, CreateKb body, CancellationToken ct) =>
        {
            var userIdRaw = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdRaw, out var userId))
            {
                return Results.Unauthorized();
            }

            var name = body.Name?.Trim();
            if (string.IsNullOrWhiteSpace(name))
            {
                return Results.BadRequest(new { message = "Knowledge base name is required." });
            }

            var kb = new KnowledgeBase
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Name = name
            };
            db.KnowledgeBases.Add(kb);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { kb.Id, kb.Name, kb.CreatedUtc });
        }).RequireAuthorization();

        return app;
    }
}
