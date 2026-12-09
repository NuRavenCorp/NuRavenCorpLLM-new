namespace NuRavenCorpLLM.Application.Services.AgentNetwork;

public interface IAgentNetworkService
{
    Task<IReadOnlyList<AgentSiteDescriptor>> GetSitesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AgentSiteHealth>> CheckHealthAsync(CancellationToken ct = default);
    Task<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        string? bearerToken,
        CancellationToken ct = default);
}
