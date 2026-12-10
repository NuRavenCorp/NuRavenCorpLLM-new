using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Application.Services.AgentNetwork;

namespace NuRavenCorpLLM.Hubs;

/// <summary>
/// Cross-site AI command hub used by useAiFeatureController.
/// Handles intent chains, single commands, site registration, and step results.
/// Mapped to /hubs/ai-control.
/// </summary>
[Authorize]
public class AiControlHub : Hub
{
    private readonly IAgentNetworkService _agentNetwork;
    private readonly ILogger<AiControlHub> _logger;

    public AiControlHub(IAgentNetworkService agentNetwork, ILogger<AiControlHub> logger)
    {
        _agentNetwork = agentNetwork;
        _logger = logger;
    }

    /// <summary>Register a connected site/tab for targeted command delivery.</summary>
    public async Task RegisterSite(string siteName, string userId)
    {
        var groupName = $"site:{siteName}";
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        _logger.LogInformation("Site registered: {SiteName} user={UserId}", siteName, userId);
    }

    /// <summary>Start a chained intent flow from natural-language input.</summary>
    public async Task StartChainedIntent(string intent, string uiStateJson)
    {
        await Clients.Caller.SendAsync("AiStatusChanged", new { status = "processing" });
        try
        {
            var result = await _agentNetwork.ExecuteAsync(
                new AgentExecutionRequest
                {
                    Intent = intent,
                    Context = uiStateJson,
                    SourceSite = "nuravencorpllm"
                },
                bearerToken: null);

            await Clients.Caller.SendAsync("ExecuteFeature", new
            {
                action = result.Success ? "IntentResult" : "IntentError",
                payload = result.ResponseBody,
                requiresResponse = false
            });
            await Clients.Caller.SendAsync("AiStatusChanged", new { status = "idle" });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "StartChainedIntent failed for intent: {Intent}", intent);
            await Clients.Caller.SendAsync("AiStatusChanged", new { status = "idle" });
        }
    }

    /// <summary>Send a single typed command to a target site group.</summary>
    public async Task SendSingleCommand(string targetSite, string action, string payloadJson)
    {
        var groupName = $"site:{targetSite}";
        await Clients.Group(groupName).SendAsync("ExecuteFeature", new
        {
            action,
            payload = payloadJson,
            requiresResponse = false
        });
    }

    /// <summary>Return the result of a step that required a response.</summary>
    public Task SubmitStepResult(string correlationId, string resultJson)
    {
        _logger.LogDebug("StepResult correlation={CorrelationId}", correlationId);
        return Task.CompletedTask;
    }
}
