using System.Security.Claims;
using NeurocentricAI.Api.Data;

namespace NeurocentricAI.Api.Observability;

/// <summary>Apply to endpoints that must generate an AuditEntry row.</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class, Inherited = false)]
public sealed class AuditAttribute : Attribute { }

/// <summary>
/// Writes an AuditEntry for every endpoint decorated with [Audit] or .WithMetadata(new AuditAttribute()).
/// Registered after UseAuthentication() so the principal is populated.
/// </summary>
public sealed class AuditMiddleware(RequestDelegate next, ILogger<AuditMiddleware> log)
{
    public async Task InvokeAsync(HttpContext ctx)
    {
        await next(ctx);

        if (ctx.GetEndpoint()?.Metadata.GetMetadata<AuditAttribute>() is null)
        {
            return;
        }

        try
        {
            var db = ctx.RequestServices.GetService<AppDbContext>();
            if (db is null)
            {
                return;
            }

            Guid? userId = null;
            if (ctx.User?.Identity?.IsAuthenticated == true)
            {
                var raw = ctx.User.FindFirstValue(ClaimTypes.NameIdentifier);
                if (Guid.TryParse(raw, out var parsed))
                {
                    userId = parsed;
                }
            }

            db.AuditEntries.Add(new AuditEntry
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Path = ctx.Request.Path.Value ?? string.Empty,
                Method = ctx.Request.Method,
                StatusCode = ctx.Response.StatusCode,
                Ip = ctx.Connection.RemoteIpAddress?.ToString(),
                Timestamp = DateTime.UtcNow
            });

            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Audit write failed for {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
        }
    }
}
