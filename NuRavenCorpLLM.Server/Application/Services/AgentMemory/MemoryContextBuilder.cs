using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Services;

namespace NuRavenCorpLLM.Application.Services.AgentMemory;

public sealed record ContextTelemetry(
    int LongTermMemoryTokens,
    int RollingSummaryTokens,
    int RecentTurnsTokens,
    int TotalPromptTokens,
    int MaxContextBudget,
    int TargetGuardrailTokens,
    int RetrievedFactCount,
    int IncludedTurnCount,
    bool WasTrimmed);

public sealed record BuiltPromptContext(List<LlmMessage> Messages, ContextTelemetry Telemetry);

public sealed class MemoryContextBuilder
{
    private const int MaxContextWindow = 8192;
    private const double GuardrailRatio = 0.70;
    private readonly ApplicationDbContext _db;
    private readonly IEmbeddingService _embedding;

    public MemoryContextBuilder(ApplicationDbContext db, IEmbeddingService embedding)
    {
        _db = db;
        _embedding = embedding;
    }

    public async Task<BuiltPromptContext> BuildPromptAsync(
        Guid userId,
        string agentId,
        Guid sessionId,
        string userPrompt,
        CancellationToken ct = default)
    {
        var targetBudget = (int)(MaxContextWindow * GuardrailRatio);
        var queryEmbedding = await _embedding.EmbedAsync(userPrompt, ct);
        var longTermFacts = await RetrieveTopMemoriesAsync(userId, agentId, queryEmbedding, 6, ct);
        var sessionSummary = await _db.AgentSessionSummaries
            .Where(x => x.SessionId == sessionId)
            .Select(x => x.SummaryText)
            .FirstOrDefaultAsync(ct);

        var candidateTurns = await _db.AgentChatMessages
            .Where(x => x.SessionId == sessionId && !x.IsSummarized)
            .OrderByDescending(x => x.CreatedAt)
            .Take(20)
            .ToListAsync(ct);

        var systemPrompt = $"""
            You are an intelligent agent. Use the following user context when relevant.

            Long-Term Facts:
            {(longTermFacts.Count > 0 ? string.Join("\n- ", longTermFacts.Select(x => x.Fact)) : "None yet.")}

            Current Conversation Summary:
            {sessionSummary ?? "New conversation."}
            """;

        var memTokens = longTermFacts.Sum(x => EstimateTokens(x.Fact));
        var summaryTokens = EstimateTokens(sessionSummary);
        var runningTotal = EstimateTokens(systemPrompt) + EstimateTokens(userPrompt) + 16;
        var recentTurnsTokens = 0;
        var selected = new List<AgentChatMessage>();
        var wasTrimmed = false;

        foreach (var turn in candidateTurns)
        {
            var turnTokens = EstimateTokens(turn.Content) + 4;
            if (runningTotal + turnTokens > targetBudget)
            {
                wasTrimmed = true;
                break;
            }

            selected.Add(turn);
            runningTotal += turnTokens;
            recentTurnsTokens += turnTokens;
        }

        selected.Reverse();
        await TouchMemoriesAsync(longTermFacts.Select(x => x.Id), ct);

        var messages = new List<LlmMessage> { new("system", systemPrompt) };
        messages.AddRange(selected.Select(x => new LlmMessage(x.Role, x.Content)));
        messages.Add(new LlmMessage("user", userPrompt));

        return new BuiltPromptContext(
            messages,
            new ContextTelemetry(
                memTokens,
                summaryTokens,
                recentTurnsTokens + EstimateTokens(userPrompt),
                runningTotal,
                MaxContextWindow,
                targetBudget,
                longTermFacts.Count,
                selected.Count,
                wasTrimmed));
    }

    private async Task<List<AgentUserMemory>> RetrieveTopMemoriesAsync(
        Guid userId,
        string agentId,
        float[] queryEmbedding,
        int topK,
        CancellationToken ct)
    {
        var vectorLiteral = "[" + string.Join(',', queryEmbedding.Select(f => f.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
        var sql = """
            SELECT "Id", "UserId", "AgentId", "Fact", "Category", "Embedding", "IsPinned", "AccessCount", "UpdatedAt", "LastAccessedAt"
            FROM agent_user_memories
            WHERE "UserId" = @p0
              AND ("AgentId" IS NULL OR "AgentId" = @p1)
            ORDER BY "Embedding" <=> @p2::vector
            LIMIT @p3;
            """;

        var list = new List<AgentUserMemory>();
        await using var cmd = _db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        var p0 = cmd.CreateParameter(); p0.ParameterName = "@p0"; p0.Value = userId; cmd.Parameters.Add(p0);
        var p1 = cmd.CreateParameter(); p1.ParameterName = "@p1"; p1.Value = agentId; cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "@p2"; p2.Value = vectorLiteral; cmd.Parameters.Add(p2);
        var p3 = cmd.CreateParameter(); p3.ParameterName = "@p3"; p3.Value = topK; cmd.Parameters.Add(p3);

        if (_db.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
        {
            await _db.Database.OpenConnectionAsync(ct);
        }

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new AgentUserMemory
            {
                Id = reader.GetGuid(0),
                UserId = reader.GetGuid(1),
                AgentId = reader.IsDBNull(2) ? null : reader.GetString(2),
                Fact = reader.GetString(3),
                Category = reader.GetString(4),
                Embedding = reader.IsDBNull(5) ? Array.Empty<float>() : (float[])reader.GetValue(5),
                IsPinned = reader.GetBoolean(6),
                AccessCount = reader.GetInt32(7),
                UpdatedAt = reader.GetDateTime(8),
                LastAccessedAt = reader.GetDateTime(9)
            });
        }

        return list;
    }

    private async Task TouchMemoriesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var memoryIds = ids.ToArray();
        if (memoryIds.Length == 0)
        {
            return;
        }

        await _db.AgentUserMemories
            .Where(x => memoryIds.Contains(x.Id))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.LastAccessedAt, DateTime.UtcNow)
                .SetProperty(x => x.AccessCount, x => x.AccessCount + 1), ct);
    }

    private static int EstimateTokens(string? text)
        => string.IsNullOrWhiteSpace(text) ? 0 : (int)Math.Ceiling(text.Length / 4.0);
}
