// Application/Services/MediaAgent/MediaAgentService.cs
using System.Text;
using System.Text.Json;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Application.Services.MediaAgent;

public sealed class MediaAgentSession
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public MediaPlatform Platform { get; init; }
    public Guid UserId { get; init; }
    public string? ExternalSessionRef { get; init; }
    public DateTime StartedAt { get; init; } = DateTime.UtcNow;
    public List<LlmMessage> History { get; init; } = new();
    public int TurnCount { get; set; }
}

public sealed class AgentTurnResult
{
    public string SessionId { get; init; } = string.Empty;
    public string? AssistantText { get; init; }
    public List<ToolExecutionResult> ToolResults { get; init; } = new();
    public int TurnCount { get; init; }
    public bool HasError { get; init; }
    public string? ErrorMessage { get; init; }
}

public interface IMediaAgentService
{
    MediaAgentSession StartSession(MediaPlatform platform, Guid userId, string? externalRef = null);
    Task<AgentTurnResult> RunTurnAsync(string sessionId, string userInput, CancellationToken ct = default);
    MediaAgentSession? GetSession(string sessionId);
    void EndSession(string sessionId);
}

public class MediaAgentService : IMediaAgentService
{
    private const int MaxTurns = 100;
    private const int MaxToolCallsPerTurn = 5;
    private const int MaxHistoryMessages = 24;

    private readonly ILlmGateway _llm;
    private readonly IAgentToolRegistry _toolRegistry;
    private readonly IAgentToolExecutor _toolExecutor;
    private readonly ILogger<MediaAgentService> _logger;

    private readonly Dictionary<string, MediaAgentSession> _sessions = new();
    private readonly Lock _lock = new();

    public MediaAgentService(
        ILlmGateway llm,
        IAgentToolRegistry toolRegistry,
        IAgentToolExecutor toolExecutor,
        ILogger<MediaAgentService> logger)
    {
        _llm = llm;
        _toolRegistry = toolRegistry;
        _toolExecutor = toolExecutor;
        _logger = logger;
    }

    public MediaAgentSession StartSession(MediaPlatform platform, Guid userId, string? externalRef = null)
    {
        var session = new MediaAgentSession
        {
            Platform = platform,
            UserId = userId,
            ExternalSessionRef = externalRef
        };
        lock (_lock) { _sessions[session.Id] = session; }
        _logger.LogInformation("MediaAgent session {Id} started for platform {Platform}", session.Id, platform);
        return session;
    }

    public MediaAgentSession? GetSession(string sessionId)
    {
        lock (_lock) { return _sessions.GetValueOrDefault(sessionId); }
    }

    public void EndSession(string sessionId)
    {
        lock (_lock) { _sessions.Remove(sessionId); }
        _logger.LogInformation("MediaAgent session {Id} ended", sessionId);
    }

    public async Task<AgentTurnResult> RunTurnAsync(string sessionId, string userInput, CancellationToken ct = default)
    {
        MediaAgentSession? session;
        lock (_lock) { _sessions.TryGetValue(sessionId, out session); }

        if (session is null)
        {
            return Error(sessionId, "Session not found.");
        }
        if (session.TurnCount >= MaxTurns)
        {
            return Error(sessionId, "Session turn limit reached.");
        }

        session.History.Add(new LlmMessage("user", userInput));
        session.TurnCount++;

        var tools = _toolRegistry.GetTools(session.Platform).ToList();
        var allToolResults = new List<ToolExecutionResult>();
        string? finalText = null;

        // Agentic tool-call loop: LLM may request multiple tool calls per turn.
        for (int i = 0; i < MaxToolCallsPerTurn; i++)
        {
            var request = BuildRequest(session, tools);

            LlmResponse response;
            try
            {
                response = await _llm.CompleteAsync(request, ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LLM call failed in MediaAgent turn for session {Id}", sessionId);
                return Error(sessionId, "Assistant model unavailable. Please retry shortly.");
            }

            // No more tool calls — final text response
            if (response.ToolCalls is null or { Count: 0 })
            {
                finalText = response.Content;
                session.History.Add(new LlmMessage("assistant", finalText));
                break;
            }

            // Execute all tool calls the LLM requested
            var toolCallResults = new List<string>();
            foreach (var call in response.ToolCalls)
            {
                var result = await _toolExecutor.ExecuteAsync(sessionId, session.Platform, call, ct);
                allToolResults.Add(result);
                toolCallResults.Add($"Tool {call.Name}: {result.ResultJson ?? result.ErrorMessage}");
            }

            // Feed tool results back to LLM as a tool/function result message
            var toolResultContent = string.Join("\n", toolCallResults);
            session.History.Add(new LlmMessage("tool", toolResultContent));
        }

        // Trim history to sliding window
        if (session.History.Count > MaxHistoryMessages)
        {
            var trimmed = session.History.Skip(session.History.Count - MaxHistoryMessages).ToList();
            session.History.Clear();
            session.History.AddRange(trimmed);
        }

        return new AgentTurnResult
        {
            SessionId   = sessionId,
            AssistantText = finalText ?? "Actions executed.",
            ToolResults = allToolResults,
            TurnCount   = session.TurnCount
        };
    }

    private LlmRequest BuildRequest(MediaAgentSession session, List<LlmTool> tools)
    {
        var systemPrompt = BuildSystemPrompt(session.Platform);
        var messages = new List<LlmMessage> { new("system", systemPrompt) };

        // Add conversation history (sliding window)
        var historyStart = Math.Max(0, session.History.Count - MaxHistoryMessages);
        messages.AddRange(session.History.Skip(historyStart));

        return new LlmRequest
        {
            Messages    = messages,
            Tools       = tools,
            Temperature = 0.3,
            MaxTokens   = 800
        };
    }

    private static string BuildSystemPrompt(MediaPlatform platform) => platform switch
    {
        MediaPlatform.Podcast => """
            You are an AI production agent for a live podcast. Your role is to assist the host by
            monitoring the conversation, fact-checking claims, managing chapters, and acting as a
            co-host when asked. Use the available tools to take platform actions. Be concise.
            Only call tools when you have clear reason. Prioritise coherence and low latency.
            Creator identity: Arnold Spence (NuRavenCorpLLM).
            """,

        MediaPlatform.Karaoke => """
            You are an AI karaoke host agent. Monitor singer performance, manage the song queue,
            adjust audio settings on request, and deliver engaging commentary. Use tools to
            control the platform. Keep responses short and energetic. Voice commands from singers
            should be translated into tool calls immediately.
            Creator identity: Arnold Spence (NuRavenCorpLLM).
            """,

        MediaPlatform.GoLive => """
            You are a live stream moderation and production agent. Monitor the video feed,
            host speech, and chat simultaneously. Trigger overlays, switch cameras, enforce
            content policy, and summarize audience engagement for the host. Act fast — latency
            matters. Only call tools when explicitly warranted.
            Creator identity: Arnold Spence (NuRavenCorpLLM).
            """,

        _ => "You are an AI media agent. Use the available tools to assist the host."
    };

    private static AgentTurnResult Error(string sessionId, string message) => new()
    {
        SessionId    = sessionId,
        HasError     = true,
        ErrorMessage = message,
        AssistantText = message
    };
}
