using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Core.AI;
using NuRavenCorpLLM.Hubs;

namespace NuRavenCorpLLM.Application.Services.AI;

/// <summary>
/// Orchestrates multi-step AI command chains across the three WiseRaven sites.
///
/// Each step is dispatched via SignalR to the target site's group, which is
/// identified as "{targetSite}:{userId}".  When a step requires a response from
/// the front end (<see cref="ChainedCommand.RequiresResponse"/> = true), the
/// coordinator suspends the loop via a <see cref="TaskCompletionSource{T}"/>
/// until the React client invokes <c>SubmitStepResult</c> on
/// <see cref="AiControlHub"/>.
/// </summary>
public sealed class AiChainCoordinator
{
    private const int MaxSteps = 6;
    private static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(12);

    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> _pendingSteps = new();
    private readonly IHubContext<AiControlHub> _hubContext;
    private readonly NativeLlmRouterService _llm;
    private readonly ILogger<AiChainCoordinator> _logger;

    public AiChainCoordinator(
        IHubContext<AiControlHub> hubContext,
        NativeLlmRouterService llm,
        ILogger<AiChainCoordinator> logger)
    {
        _hubContext = hubContext;
        _llm        = llm;
        _logger     = logger;
    }

    // ── Public API ────────────────────────────────────────────────────────────

    /// <summary>
    /// Start a chained intent loop for a specific user.
    /// Must be called from a background task (not from inside a Hub method)
    /// so the Hub thread stays free to receive callback messages.
    /// </summary>
    public async Task RunChainAsync(
        string userId,
        string initialIntent,
        CancellationToken ct = default)
    {
        await NotifyStatusAsync(userId, "processing", null, ct);

        try
        {
            var history = $"User Goal: {initialIntent}\n";

            for (var step = 0; step < MaxSteps; step++)
            {
                var command = await _llm.DecideNextStepAsync(history, ct);

                if (command is null)
                {
                    _logger.LogWarning("AiChainCoordinator: LLM returned null at step {Step}.", step);
                    break;
                }

                var correlationId = Guid.NewGuid().ToString("N");
                var toSend = command with { CorrelationId = correlationId };
                var group  = GroupName(command.TargetSite.ToString(), userId);

                if (command.RequiresResponse)
                {
                    var tcs = new TaskCompletionSource<string>(
                        TaskCreationOptions.RunContinuationsAsynchronously);

                    _pendingSteps[correlationId] = tcs;

                    await _hubContext.Clients.Group(group)
                        .SendAsync("ExecuteFeature", toSend, ct);

                    using var timeoutCts = CancellationTokenSource
                        .CreateLinkedTokenSource(ct);
                    timeoutCts.CancelAfter(StepTimeout);
                    timeoutCts.Token.Register(() => tcs.TrySetCanceled());

                    try
                    {
                        var result = await tcs.Task;
                        history += $"Step {step + 1} ({command.TargetSite}/{command.Action})" +
                                   $" returned: {result}\n";
                    }
                    finally
                    {
                        _pendingSteps.TryRemove(correlationId, out _);
                    }
                }
                else
                {
                    await _hubContext.Clients.Group(group)
                        .SendAsync("ExecuteFeature", toSend, ct);

                    history += $"Step {step + 1}: dispatched {command.Action} " +
                               $"to {command.TargetSite}.\n";
                }

                if (command.IsComplete) break;
            }
        }
        catch (TimeoutException tex)
        {
            _logger.LogWarning(tex, "AiChainCoordinator: LLM queue full for user {UserId}.", userId);
            await NotifyStatusAsync(userId, "busy",
                "AI queue is full. Please try again shortly.", ct);
            return;
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("AiChainCoordinator: chain cancelled for user {UserId}.", userId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AiChainCoordinator: unexpected error for user {UserId}.", userId);
        }
        finally
        {
            await NotifyStatusAsync(userId, "idle", null, ct);
        }
    }

    /// <summary>Called by <see cref="AiControlHub.SubmitStepResult"/>.</summary>
    public void CompleteStep(string correlationId, string resultJson)
    {
        if (_pendingSteps.TryGetValue(correlationId, out var tcs))
            tcs.TrySetResult(resultJson);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    public static string GroupName(string siteName, string userId)
        => $"ai-ctrl:{siteName}:{userId}";

    private Task NotifyStatusAsync(
        string userId, string status, string? message, CancellationToken ct)
    {
        // Notify all three site groups so the user sees the same status
        // regardless of which tab they're currently looking at.
        var tasks = Enum.GetNames<NuRavenCorpLLM.Core.AI.TargetSite>().Select(site =>
            _hubContext.Clients.Group(GroupName(site, userId))
                .SendAsync("AiStatusChanged",
                    new { status, message },
                    ct));

        return Task.WhenAll(tasks);
    }
}
