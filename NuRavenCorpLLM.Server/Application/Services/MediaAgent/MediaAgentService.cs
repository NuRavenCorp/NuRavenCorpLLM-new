// Application/Services/MediaAgent/MediaAgentService.cs
using System.Diagnostics;
using System.Text.Json;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Services;
using Microsoft.EntityFrameworkCore;

namespace NuRavenCorpLLM.Application.Services.MediaAgent;

// In-memory session cache for active streaming sessions
public sealed class MediaAgentSessionCache
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public MediaPlatform Platform { get; init; }
    public Guid UserId { get; init; }
    public string? ExternalSessionRef { get; init; }
    public string ExtensionKey { get; init; } = "wiseravenshare";
    public DateTime StartedAt { get; init; } = DateTime.UtcNow;
    public List<LlmMessage> History { get; init; } = new();
    public int TurnCount { get; set; }
}

// Public API shape unchanged so controller/hub don't need changes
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
    Task<MediaAgentSessionCache> StartSessionAsync(MediaPlatform platform, Guid userId,
        string? externalRef = null, string extensionKey = "wiseravenshare", CancellationToken ct = default);
    Task<AgentTurnResult> RunTurnAsync(string sessionId, string userInput, CancellationToken ct = default);
    Task<bool> AddSessionDirectiveAsync(string sessionId, string directive, CancellationToken ct = default);
    MediaAgentSessionCache? GetSession(string sessionId);
    Task EndSessionAsync(string sessionId, CancellationToken ct = default);
}

public class MediaAgentService : IMediaAgentService
{
    private const int MaxTurns = 100;
    private const int MaxToolCallsPerTurn = 5;
    private const int MaxHistoryMessages = 24;

    private readonly ILlmGateway _llm;
    private readonly IAgentToolRegistry _toolRegistry;
    private readonly IAgentToolExecutor _toolExecutor;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MediaAgentService> _logger;

    private readonly Dictionary<string, MediaAgentSessionCache> _cache = new();
    private readonly Lock _lock = new();

    public MediaAgentService(
        ILlmGateway llm,
        IAgentToolRegistry toolRegistry,
        IAgentToolExecutor toolExecutor,
        IServiceScopeFactory scopeFactory,
        ILogger<MediaAgentService> logger)
    {
        _llm = llm;
        _toolRegistry = toolRegistry;
        _toolExecutor = toolExecutor;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task<MediaAgentSessionCache> StartSessionAsync(
        MediaPlatform platform, Guid userId,
        string? externalRef = null, string extensionKey = "wiseravenshare",
        CancellationToken ct = default)
    {
        var cache = new MediaAgentSessionCache
        {
            Platform         = platform,
            UserId           = userId,
            ExternalSessionRef = externalRef,
            ExtensionKey     = extensionKey
        };
        lock (_lock) { _cache[cache.Id] = cache; }

        // Persist row to DB
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.MediaAgentSessions.Add(new MediaAgentSession
        {
            SessionRef         = cache.Id,
            Platform           = (MediaAgentPlatform)(int)platform,
            UserId             = userId,
            ExternalSessionRef = externalRef,
            ExtensionKey       = extensionKey,
            Status             = MediaAgentSessionStatus.Active,
            HistoryJson        = "[]"
        });
        await db.SaveChangesAsync(ct);

        _logger.LogInformation("MediaAgent session {Id} started — platform={Platform} ext={Ext}",
            cache.Id, platform, extensionKey);
        return cache;
    }

    public MediaAgentSessionCache? GetSession(string sessionId)
    {
        lock (_lock) { return _cache.GetValueOrDefault(sessionId); }
    }

    public async Task EndSessionAsync(string sessionId, CancellationToken ct = default)
    {
        lock (_lock) { _cache.Remove(sessionId); }

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.MediaAgentSessions.FirstOrDefaultAsync(x => x.SessionRef == sessionId, ct);
        if (row is not null)
        {
            row.Status    = MediaAgentSessionStatus.Ended;
            row.EndedAt   = DateTime.UtcNow;
            row.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);
        }

        _logger.LogInformation("MediaAgent session {Id} ended", sessionId);
    }

    public async Task<AgentTurnResult> RunTurnAsync(string sessionId, string userInput, CancellationToken ct = default)
    {
        MediaAgentSessionCache? cache;
        lock (_lock) { _cache.TryGetValue(sessionId, out cache); }

        // DB-fallback: recover session if evicted from memory (e.g. server restart)
        if (cache is null)
        {
            await using var recoverScope = _scopeFactory.CreateAsyncScope();
            var recoverDb = recoverScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await recoverDb.MediaAgentSessions
                .AsNoTracking()
                .FirstOrDefaultAsync(x => x.SessionRef == sessionId
                    && x.Status == MediaAgentSessionStatus.Active, ct);

            if (row is null) return Error(sessionId, "Session not found.");

            var history = JsonSerializer.Deserialize<List<LlmMessageDto>>(row.HistoryJson)
                          ?? new();
            cache = new MediaAgentSessionCache
            {
                Platform           = (MediaPlatform)(int)row.Platform,
                UserId             = row.UserId,
                ExternalSessionRef = row.ExternalSessionRef,
                ExtensionKey       = row.ExtensionKey,
                StartedAt          = row.CreatedAt,
                TurnCount          = row.TurnCount,
                History            = history.Select(m => new LlmMessage(m.Role, m.Content)).ToList()
            };
            // Restore into cache under original ID
            var restored = new MediaAgentSessionCache
            {
                Platform           = cache.Platform,
                UserId             = cache.UserId,
                ExternalSessionRef = cache.ExternalSessionRef,
                ExtensionKey       = cache.ExtensionKey,
                StartedAt          = cache.StartedAt,
                TurnCount          = cache.TurnCount,
                History            = cache.History
            };
            lock (_lock) { _cache[sessionId] = restored; }
            cache = restored;
        }

        if (cache.TurnCount >= MaxTurns)
            return Error(sessionId, "Session turn limit reached.");

        cache.History.Add(new LlmMessage("user", userInput));
        cache.TurnCount++;

        var tools       = _toolRegistry.GetTools(cache.Platform).ToList();
        var toolResults = new List<ToolExecutionResult>();
        string? finalText = null;
        var sw = Stopwatch.StartNew();

        // Agentic loop
        for (int i = 0; i < MaxToolCallsPerTurn; i++)
        {
            LlmResponse response;
            try
            {
                response = await _llm.CompleteAsync(BuildRequest(cache, tools), ct);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "LLM call failed for session {Id}", sessionId);
                return Error(sessionId, "Assistant model unavailable. Please retry shortly.");
            }

            if (response.ToolCalls is null or { Count: 0 })
            {
                finalText = response.Content;
                cache.History.Add(new LlmMessage("assistant", finalText));
                break;
            }

            cache.History.Add(new LlmMessage("assistant", response.Content, response.ToolCalls));
            foreach (var call in response.ToolCalls)
            {
                var result = await _toolExecutor.ExecuteAsync(
                    sessionId, cache.Platform, cache.ExtensionKey, call, ct);
                toolResults.Add(result);
                var toolOutput = result.Success
                    ? (result.ResultJson ?? "{\"ok\": true}")
                    : JsonSerializer.Serialize(new { ok = false, error = result.ErrorMessage ?? "Tool failed." });
                cache.History.Add(new LlmMessage("tool", toolOutput, ToolCallId: call.Id));
            }
        }
        sw.Stop();

        // Trim history
        if (cache.History.Count > MaxHistoryMessages)
        {
            var trimmed = cache.History.Skip(cache.History.Count - MaxHistoryMessages).ToList();
            cache.History.Clear();
            cache.History.AddRange(trimmed);
        }

        // Persist turn + updated session
        await PersistTurnAsync(sessionId, cache, userInput, finalText, toolResults,
            false, null, (int)sw.ElapsedMilliseconds, ct);

        return new AgentTurnResult
        {
            SessionId     = sessionId,
            AssistantText = finalText ?? "Actions executed.",
            ToolResults   = toolResults,
            TurnCount     = cache.TurnCount
        };
    }

    public async Task<bool> AddSessionDirectiveAsync(string sessionId, string directive, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(directive))
        {
            return false;
        }

        MediaAgentSessionCache? cache;
        lock (_lock) { _cache.TryGetValue(sessionId, out cache); }
        if (cache is null)
        {
            return false;
        }

        var trimmed = directive.Trim();
        if (cache.History.Any(m => m.Role == "system" && string.Equals(m.Content, trimmed, StringComparison.Ordinal)))
        {
            return true;
        }

        cache.History.Add(new LlmMessage("system", trimmed));
        if (cache.History.Count > MaxHistoryMessages)
        {
            var trimmedHistory = cache.History.Skip(cache.History.Count - MaxHistoryMessages).ToList();
            cache.History.Clear();
            cache.History.AddRange(trimmedHistory);
        }

        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var row = await db.MediaAgentSessions.FirstOrDefaultAsync(x => x.SessionRef == sessionId, ct);
            if (row is not null)
            {
                row.HistoryJson = JsonSerializer.Serialize(
                    cache.History.Select(m => new LlmMessageDto(m.Role, m.Content)));
                row.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed persisting session directive for {SessionId}", sessionId);
        }

        return true;
    }

    private async Task PersistTurnAsync(
        string sessionId, MediaAgentSessionCache cache,
        string userInput, string? assistantText,
        List<ToolExecutionResult> toolResults,
        bool hasError, string? errorMessage, int latencyMs,
        CancellationToken ct)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var row = await db.MediaAgentSessions.FirstOrDefaultAsync(
                x => x.SessionRef == sessionId, ct);

            if (row is not null)
            {
                row.TurnCount   = cache.TurnCount;
                row.HistoryJson = JsonSerializer.Serialize(
                    cache.History.Select(m => new LlmMessageDto(m.Role, m.Content)));
                row.UpdatedAt   = DateTime.UtcNow;
            }

            db.MediaAgentTurns.Add(new MediaAgentTurn
            {
                SessionId      = row?.Id ?? Guid.Empty,
                TurnIndex      = cache.TurnCount,
                UserInput      = userInput,
                AssistantText  = assistantText,
                ToolCallsJson  = toolResults.Count > 0
                    ? JsonSerializer.SerializeToDocument(toolResults.Select(r => r.ToolName))
                    : null,
                ToolResultsJson = toolResults.Count > 0
                    ? JsonSerializer.SerializeToDocument(toolResults.Select(r => new
                        { tool = r.ToolName, success = r.Success, result = r.ResultJson, error = r.ErrorMessage }))
                    : null,
                HasError       = hasError,
                ErrorMessage   = errorMessage,
                LatencyMs      = latencyMs
            });

            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // Persistence failure must not break the agent response
            _logger.LogWarning(ex, "Failed to persist turn for session {Id}", sessionId);
        }
    }

    private LlmRequest BuildRequest(MediaAgentSessionCache session, List<LlmTool> tools)
    {
        var systemPrompt = BuildSystemPrompt(session.Platform);
        var messages = new List<LlmMessage> { new("system", systemPrompt) };
        var historyStart = Math.Max(0, session.History.Count - MaxHistoryMessages);
        messages.AddRange(session.History.Skip(historyStart));
        return new LlmRequest { Messages = messages, Tools = tools, Temperature = 0.3, MaxTokens = 800 };
    }

    private static string BuildSystemPrompt(MediaPlatform platform) => platform switch
    {
        MediaPlatform.Podcast => "You are an AI production agent for a live podcast. Assist the host by monitoring conversation, fact-checking claims, managing chapters, and acting as co-host. Use tools for state changes. When role='writer_with_ai_help', ask pointed topic questions, build a workable draft script, wait for writer approval, then trigger host delivery and interval dispatch tools. Be concise. Creator: Arnold Spence (NuRavenCorpLLM).",
        MediaPlatform.Karaoke => "You are an AI karaoke host agent for Wiseravenshare Karaoke. Prefer tool calls over free-text for any state-changing action. Turn format: intent -> selected_tool -> args -> result -> user-facing update. Use the smallest safe tool, validate arguments against schema, retry once on transient failure, and do not chain risky actions without confirmation. If asked for lyric transcription with instrumental playback, use karaoke.transcribe_and_play_instrumental. Keep responses short and energetic. Creator: Arnold Spence (NuRavenCorpLLM).",
        MediaPlatform.GoLive  => "You are a live stream moderation and production agent. Monitor video feed, host speech, and chat. Trigger overlays, switch cameras, enforce content policy, and summarize audience engagement. Act fast. Creator: Arnold Spence (NuRavenCorpLLM).",
        _ => "You are an AI media agent. Use available tools to assist the host."
    };

    private static AgentTurnResult Error(string sessionId, string message) => new()
    {
        SessionId = sessionId, HasError = true, ErrorMessage = message, AssistantText = message
    };

    private sealed record LlmMessageDto(string Role, string Content);
}
