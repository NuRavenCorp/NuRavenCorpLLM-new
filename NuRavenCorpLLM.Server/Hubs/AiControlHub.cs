using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Application.Services.AI;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Hubs;

/// <summary>
/// New SignalR hub at <c>/hubs/ai-control</c>.
///
/// Each React app joins the group for its own site name + userId on connect:
///   connection.invoke("RegisterSite", "WiseRavenShare", userId)
///
/// The hub then acts as a typed command router — dispatching
/// <see cref="Core.AI.ChainedCommand"/> messages to the appropriate group.
///
/// Existing hubs (AssistantHub, MediaAgentHub, AgencyHub, AiDataHub) are
/// not modified.
/// </summary>
[Authorize]
public sealed class AiControlHub : Hub
{
    private readonly AiChainCoordinator _coordinator;
    private readonly ILogger<AiControlHub> _logger;

    public AiControlHub(AiChainCoordinator coordinator, ILogger<AiControlHub> logger)
    {
        _coordinator = coordinator;
        _logger      = logger;
    }

    // ── Registration ──────────────────────────────────────────────────────────

    /// <summary>
    /// React calls this on mount so the connection joins the correct routing group.
    /// siteName must match one of <see cref="Core.AI.TargetSite"/> (case-insensitive).
    /// </summary>
    public async Task RegisterSite(string siteName, string userId)
    {
        if (string.IsNullOrWhiteSpace(siteName) || string.IsNullOrWhiteSpace(userId))
            return;

        var group = AiChainCoordinator.GroupName(siteName.Trim(), userId.Trim());
        await Groups.AddToGroupAsync(Context.ConnectionId, group);

        _logger.LogInformation(
            "AiControlHub: connection {CId} joined group {Group}.",
            Context.ConnectionId, group);
    }

    // ── Intent dispatch ───────────────────────────────────────────────────────

    /// <summary>
    /// Any site can invoke this to start a cross-site AI chain.
    /// The chain runs in a background task so this method returns immediately,
    /// keeping the Hub thread free to receive <see cref="SubmitStepResult"/>.
    /// </summary>
    public Task StartChainedIntent(string intent, string? contextSnapshot = null)
    {
        var userId = Context.User?.GetUserId().ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(intent))
            return Task.CompletedTask;

        var fullIntent = string.IsNullOrWhiteSpace(contextSnapshot)
            ? intent
            : $"{intent}\nContext: {contextSnapshot}";

        // Fire and forget — Hub method must not block.
        _ = Task.Run(() => _coordinator.RunChainAsync(userId, fullIntent,
            Context.ConnectionAborted));

        return Task.CompletedTask;
    }

    // ── Response relay ────────────────────────────────────────────────────────

    /// <summary>
    /// React invokes this when <c>requiresResponse === true</c> was set on the
    /// command received via <c>ExecuteFeature</c>.
    /// </summary>
    public Task SubmitStepResult(string correlationId, string resultJson)
    {
        if (!string.IsNullOrWhiteSpace(correlationId))
            _coordinator.CompleteStep(correlationId, resultJson ?? "{}");

        return Task.CompletedTask;
    }

    // ── Single-step shortcut ──────────────────────────────────────────────────

    /// <summary>
    /// Convenience method for single-command use-cases (no chaining required).
    /// Wraps the existing <c>POST /api/ai/command</c> surface via SignalR.
    /// </summary>
    public async Task SendSingleCommand(string siteName, string action, string payloadJson)
    {
        var userId = Context.User?.GetUserId().ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(userId)) return;

        var group = AiChainCoordinator.GroupName(siteName, userId);
        await Clients.Group(group).SendAsync("ExecuteFeature", new
        {
            correlationId    = Guid.NewGuid().ToString("N"),
            targetSite       = siteName,
            action,
            payload          = payloadJson,
            requiresResponse = false,
            isComplete       = true
        });
    }
}
