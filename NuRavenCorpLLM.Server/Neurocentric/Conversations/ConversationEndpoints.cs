using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using NeurocentricAI.Api.Data;
using NeurocentricAI.Api.Observability;

namespace NeurocentricAI.Api.Conversations;

public static class ConversationEndpoints
{
    public sealed record CreateConversationRequest(Guid? KnowledgeBaseId);

    public static IEndpointRouteBuilder MapConversationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/conversations", async (AppDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Conversations
                .OrderByDescending(c => c.CreatedUtc)
                .Select(c => new { c.Id, c.Title, c.KnowledgeBaseId, c.CreatedUtc })
                .ToListAsync(ct))).RequireAuthorization();

        app.MapPost("/api/conversations", async (
            AppDbContext db,
            ClaimsPrincipal user,
            CreateConversationRequest? body,
            CancellationToken ct) =>
        {
            var userIdRaw = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!Guid.TryParse(userIdRaw, out var userId))
            {
                return Results.Unauthorized();
            }

            Guid? knowledgeBaseId = body?.KnowledgeBaseId;
            if (knowledgeBaseId.HasValue)
            {
                var exists = await db.KnowledgeBases.AnyAsync(kb => kb.Id == knowledgeBaseId.Value, ct);
                if (!exists)
                {
                    return Results.BadRequest(new { message = "Knowledge base not found." });
                }
            }
            else
            {
                knowledgeBaseId = await db.KnowledgeBases
                    .OrderBy(kb => kb.CreatedUtc)
                    .Select(kb => (Guid?)kb.Id)
                    .FirstOrDefaultAsync(ct);
            }

            var conversation = new Conversation
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = "New chat",
                KnowledgeBaseId = knowledgeBaseId
            };
            db.Conversations.Add(conversation);
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { conversation.Id, conversation.Title, conversation.KnowledgeBaseId });
        }).RequireAuthorization().WithMetadata(new AuditAttribute());

        app.MapGet("/api/conversations/{id:guid}/messages", async (
            Guid id,
            AppDbContext db,
            CancellationToken ct) =>
            Results.Ok(await db.Messages
                .Where(m => m.ConversationId == id)
                .OrderBy(m => m.CreatedUtc)
                .Select(m => new { m.Id, m.Role, m.Text, m.CitationsJson, m.CreatedUtc })
                .ToListAsync(ct))).RequireAuthorization();

        return app;
    }
}
