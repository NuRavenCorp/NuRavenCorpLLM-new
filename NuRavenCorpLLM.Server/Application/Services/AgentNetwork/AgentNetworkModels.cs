using System.Text.Json;
using NuRavenCorpLLM.Application.Services.Ai;

namespace NuRavenCorpLLM.Application.Services.AgentNetwork;

public sealed class AgentNetworkOptions
{
    public string CrossAppApiKey { get; set; } = string.Empty;
    public int DefaultTimeoutSeconds { get; set; } = 20;
    public List<AgentSiteOptions> Sites { get; set; } = [];
}

public sealed class AgentSiteOptions
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string RouterPath { get; set; } = "/agent/router/execute";
    public string HealthPath { get; set; } = "/api/health";
    public bool Enabled { get; set; } = true;
    public string AppKey { get; set; } = string.Empty;
}

public sealed class AgentExecutionRequest
{
    public string TargetSite { get; set; } = string.Empty;
    public string Intent { get; set; } = string.Empty;
    public string Prompt { get; set; } = string.Empty;
    public string Context { get; set; } = string.Empty;
    public JsonElement? Payload { get; set; }
    public string SourceSite { get; set; } = "nuravencorpllm";
}

public sealed class AgentExecutionResult
{
    public string TargetSite { get; set; } = string.Empty;
    public bool Success { get; set; }
    public int StatusCode { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string ResponseBody { get; set; } = string.Empty;
    public RoutedIntent? LocalIntentRoute { get; set; }
}

public sealed class AgentSiteDescriptor
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

public sealed class AgentSiteHealth
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string HealthEndpoint { get; set; } = string.Empty;
    public int StatusCode { get; set; }
    public bool Success { get; set; }
    public string ResponsePreview { get; set; } = string.Empty;
}
