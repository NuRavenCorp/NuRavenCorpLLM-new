using NeurocentricAI.Api.Data;
using NeurocentricAI.Api.Observability;

namespace NeurocentricAI.Api.Feedback;

public static class RoutingFeedbackEndpoints
{
    public sealed record RoutingFeedbackRequest(string Query, string Target, bool Accepted);

    public static IEndpointRouteBuilder MapRoutingFeedbackEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/feedback/routing", async (
            AppDbContext db,
            RoutingFeedbackRequest body,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Query) || string.IsNullOrWhiteSpace(body.Target))
            {
                return Results.BadRequest(new { message = "query and target are required." });
            }

            db.RoutingFeedback.Add(new RoutingFeedback
            {
                Id = Guid.NewGuid(),
                QueryText = body.Query.Trim(),
                ChosenTarget = body.Target.Trim(),
                Accepted = body.Accepted
            });
            await db.SaveChangesAsync(ct);
            return Results.Ok(new { ok = true });
        }).RequireAuthorization().WithMetadata(new AuditAttribute());

        return app;
    }
}
