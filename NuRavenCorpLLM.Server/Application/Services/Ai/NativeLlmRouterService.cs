using System.Collections.Concurrent;
using System.Text.Json;
using NuRavenCorpLLM.Core.AI;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Application.Services.AI;

/// <summary>
/// Routes cross-site AI commands through the existing <see cref="ILlmGateway"/>
/// (OpenAI / local Ollama) while exposing the interface that
/// <see cref="AiChainCoordinator"/> and <see cref="Hubs.AiControlHub"/> expect.
///
/// FUTURE — LLamaSharp native path:
///   Once LLamaSharp is confirmed compatible with .NET 10 (tracked in
///   DISCUSSION.md), replace <see cref="DecideNextStepAsync"/> with a
///   LLamaWeights + StatelessExecutor call that uses the cached GBNF grammar
///   built by <see cref="CSharpToGbnfGenerator"/>.  The SemaphoreSlim
///   concurrency gate is already wired in anticipation of that change.
/// </summary>
public sealed class NativeLlmRouterService : IDisposable
{
    private readonly ILlmGateway _llm;
    private readonly ILogger<NativeLlmRouterService> _logger;
    private readonly SemaphoreSlim _inferenceLock;
    private readonly string _gbnfGrammar;

    // Site names the grammar will constrain the LLM to — derived from the enum.
    private static readonly string SiteNames =
        string.Join(", ", Enum.GetNames<TargetSite>());

    // Action names for the system prompt.
    private static readonly string ActionNames =
        string.Join(", ", Enum.GetNames<SiteAction>());

    public NativeLlmRouterService(ILlmGateway llm, IConfiguration config, ILogger<NativeLlmRouterService> logger)
    {
        _llm    = llm;
        _logger = logger;

        var maxConcurrent = config.GetValue("LlmSettings:MaxConcurrency", 1);
        _inferenceLock = new SemaphoreSlim(maxConcurrent, maxConcurrent);

        // Pre-generate GBNF for documentation / future LLamaSharp wiring.
        _gbnfGrammar = CSharpToGbnfGenerator.GenerateGrammar<ChainedCommand>();

        _logger.LogInformation(
            "NativeLlmRouterService ready. Concurrency: {N}. Sites: {Sites}. Actions: {Actions}.",
            maxConcurrent, SiteNames, ActionNames);
    }

    /// <summary>
    /// Logs the generated GBNF so it can be validated and later passed to LLamaSharp.
    /// </summary>
    public string GetCachedGbnfGrammar() => _gbnfGrammar;

    /// <summary>
    /// Decides the next step in a multi-step chain by asking the configured LLM
    /// (currently via <see cref="ILlmGateway"/>) for a JSON command.
    /// </summary>
    public async Task<ChainedCommand?> DecideNextStepAsync(
        string conversationHistory,
        CancellationToken ct = default)
    {
        bool acquired = await _inferenceLock.WaitAsync(TimeSpan.FromSeconds(15), ct);
        if (!acquired)
        {
            _logger.LogWarning("NativeLlmRouterService: inference semaphore timed out.");
            throw new TimeoutException("The AI controller is busy. Please retry shortly.");
        }

        try
        {
            var request = new LlmRequest
            {
                JsonMode    = true,
                Temperature = 0.1,
                MaxTokens   = 300,
                Messages =
                [
                    new LlmMessage("system", BuildSystemPrompt()),
                    new LlmMessage("user", conversationHistory)
                ]
            };

            var response = await _llm.CompleteAsync(request, ct);

            if (string.IsNullOrWhiteSpace(response.Content))
                return null;

            var json = ExtractJsonObject(response.Content);
            if (json is null) return null;

            var cmd = JsonSerializer.Deserialize<ChainedCommand>(json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            return cmd;
        }
        catch (Exception ex) when (ex is not TimeoutException)
        {
            _logger.LogWarning(ex, "NativeLlmRouterService.DecideNextStepAsync failed.");
            return null;
        }
        finally
        {
            _inferenceLock.Release();
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static string BuildSystemPrompt()
    {
        var shape = """{"correlationId":"<uuid>","targetSite":"<site>","action":"<action>","payload":{"routeOrId":null,"query":null,"filterQuery":null,"action":null,"value":null,"isEnabled":null},"requiresResponse":false,"isComplete":true}""";
        return
            $"You are an AI command router for the WiseRaven platform.\n" +
            $"You control three websites: {SiteNames}.\n" +
            $"Translate the user's intent into a single JSON command with this exact shape:\n" +
            shape + "\n" +
            $"Rules:\n" +
            $"- targetSite must be one of: {SiteNames}\n" +
            $"- action must be one of: {ActionNames}\n" +
            $"- Set requiresResponse: true only when you need data from that site to continue.\n" +
            $"- Set isComplete: true on the final step.\n" +
            $"- Output only the JSON object — no markdown, no explanation.\n";
    }

    private static string? ExtractJsonObject(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith('{') && t.EndsWith('}')) return t;
        var s = t.IndexOf('{');
        var e = t.LastIndexOf('}');
        return s >= 0 && e > s ? t[s..(e + 1)] : null;
    }

    public void Dispose() => _inferenceLock.Dispose();
}
