using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Infrastructure.Data;

namespace NuRavenCorpLLM.Application.Services.AgentMemory;

public sealed record ToolDefinition(string Name, string Description, JsonDocument Parameters, bool RequiresConfirmation = false);

public sealed class AgentDataTools
{
    private readonly ApplicationDbContext _db;
    private readonly IEmbeddingService _embedding;
    private readonly Guid _userId;
    private readonly string _agentId;

    public AgentDataTools(ApplicationDbContext db, IEmbeddingService embedding, Guid userId, string agentId)
    {
        _db = db;
        _embedding = embedding;
        _userId = userId;
        _agentId = agentId;
    }

    public IReadOnlyList<ToolDefinition> GetTools() =>
    [
        new ToolDefinition(
            "search_memories",
            "Searches stored long-term memories for relevant facts.",
            JsonDocument.Parse("""{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""")),
        new ToolDefinition(
            "save_memory",
            "Saves a durable fact to long-term memory.",
            JsonDocument.Parse("""{"type":"object","properties":{"fact":{"type":"string"},"category":{"type":"string"},"isGlobal":{"type":"boolean"}},"required":["fact"]}""")),
        new ToolDefinition(
            "search_past_sessions",
            "Searches prior session messages for a keyword.",
            JsonDocument.Parse("""{"type":"object","properties":{"keyword":{"type":"string"}},"required":["keyword"]}""")),
        new ToolDefinition(
            "search_knowledge_docs",
            "Searches indexed knowledge documents for related passages.",
            JsonDocument.Parse("""{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""")),
        new ToolDefinition(
            "delete_memory",
            "Deletes a specific memory by id.",
            JsonDocument.Parse("""{"type":"object","properties":{"memoryId":{"type":"string"}},"required":["memoryId"]}"""),
            RequiresConfirmation: true)
    ];

    public async Task<string> ExecuteAsync(string toolName, JsonDocument args, CancellationToken ct)
    {
        return toolName switch
        {
            "search_memories" => await SearchMemoriesAsync(ReadString(args, "query"), ct),
            "save_memory" => await SaveMemoryAsync(
                ReadString(args, "fact"),
                ReadString(args, "category", "project"),
                ReadBool(args, "isGlobal"), ct),
            "search_past_sessions" => await SearchPastSessionsAsync(ReadString(args, "keyword"), ct),
            "search_knowledge_docs" => await SearchKnowledgeDocsAsync(ReadString(args, "query"), ct),
            "delete_memory" => await DeleteMemoryAsync(ReadString(args, "memoryId"), ct),
            _ => $"Unknown tool '{toolName}'."
        };
    }

    private async Task<string> SearchMemoriesAsync(string query, CancellationToken ct)
    {
        var embedding = await _embedding.EmbedAsync(query, ct);
        var vectorLiteral = "[" + string.Join(',', embedding.Select(f => f.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
        var sql = """
            SELECT "Fact", "Category"
            FROM agent_user_memories
            WHERE "UserId" = @p0
              AND ("AgentId" IS NULL OR "AgentId" = @p1)
            ORDER BY "Embedding" <=> @p2::vector
            LIMIT 5;
            """;

        var lines = new List<string>();
        await using var cmd = _db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        var p0 = cmd.CreateParameter(); p0.ParameterName = "@p0"; p0.Value = _userId; cmd.Parameters.Add(p0);
        var p1 = cmd.CreateParameter(); p1.ParameterName = "@p1"; p1.Value = _agentId; cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "@p2"; p2.Value = vectorLiteral; cmd.Parameters.Add(p2);

        if (_db.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
        {
            await _db.Database.OpenConnectionAsync(ct);
        }

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            lines.Add($"- [{reader.GetString(1)}] {reader.GetString(0)}");
        }

        return lines.Count > 0 ? string.Join('\n', lines) : "No matching memories found.";
    }

    private async Task<string> SaveMemoryAsync(string fact, string category, bool isGlobal, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fact))
        {
            return "Cannot save empty memory.";
        }

        var normalized = fact.Trim();
        var existing = await _db.AgentUserMemories.FirstOrDefaultAsync(x =>
            x.UserId == _userId &&
            x.AgentId == (isGlobal ? null : _agentId) &&
            x.Fact.ToLower() == normalized.ToLower(), ct);
        var embedding = await _embedding.EmbedAsync(normalized, ct);

        if (existing is not null)
        {
            existing.Category = string.IsNullOrWhiteSpace(category) ? "project" : category.Trim();
            existing.Embedding = embedding;
            existing.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return $"Updated memory: {normalized}";
        }

        _db.AgentUserMemories.Add(new AgentUserMemory
        {
            Id = Guid.NewGuid(),
            UserId = _userId,
            AgentId = isGlobal ? null : _agentId,
            Fact = normalized,
            Category = string.IsNullOrWhiteSpace(category) ? "project" : category.Trim(),
            Embedding = embedding,
            UpdatedAt = DateTime.UtcNow,
            LastAccessedAt = DateTime.UtcNow,
            AccessCount = 1
        });
        await _db.SaveChangesAsync(ct);
        return $"Saved memory: {normalized}";
    }

    private async Task<string> SearchPastSessionsAsync(string keyword, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return "Keyword is required.";
        }

        var hits = await _db.AgentChatMessages
            .Where(m => m.UserId == _userId
                        && m.AgentId == _agentId
                        && EF.Functions.ILike(m.Content, $"%{keyword}%"))
            .OrderByDescending(m => m.CreatedAt)
            .Take(5)
            .Select(m => $"[{m.CreatedAt:yyyy-MM-dd}] {m.Role}: {m.Content}")
            .ToListAsync(ct);

        return hits.Count > 0 ? string.Join('\n', hits) : $"No past messages found matching '{keyword}'.";
    }

    private async Task<string> SearchKnowledgeDocsAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return "Query is required.";
        }

        var embedding = await _embedding.EmbedAsync(query, ct);
        var vectorLiteral = "[" + string.Join(',', embedding.Select(f => f.ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";
        var sql = """
            SELECT "FileName", "ChunkIndex", "Content"
            FROM agent_knowledge_chunks
            WHERE "UserId" = @p0
              AND ("AgentId" IS NULL OR "AgentId" = @p1)
            ORDER BY "Embedding" <=> @p2::vector
            LIMIT 4;
            """;

        var passages = new List<string>();
        await using var cmd = _db.Database.GetDbConnection().CreateCommand();
        cmd.CommandText = sql;
        var p0 = cmd.CreateParameter(); p0.ParameterName = "@p0"; p0.Value = _userId; cmd.Parameters.Add(p0);
        var p1 = cmd.CreateParameter(); p1.ParameterName = "@p1"; p1.Value = _agentId; cmd.Parameters.Add(p1);
        var p2 = cmd.CreateParameter(); p2.ParameterName = "@p2"; p2.Value = vectorLiteral; cmd.Parameters.Add(p2);

        if (_db.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
        {
            await _db.Database.OpenConnectionAsync(ct);
        }

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            passages.Add($"[Source: {reader.GetString(0)} #chunk-{reader.GetInt32(1)}]\n{reader.GetString(2)}");
        }

        return passages.Count > 0
            ? string.Join("\n\n---\n\n", passages)
            : "No relevant passages found in uploaded documents.";
    }

    private async Task<string> DeleteMemoryAsync(string memoryId, CancellationToken ct)
    {
        if (!Guid.TryParse(memoryId, out var id))
        {
            return "Invalid memory id.";
        }

        var deleted = await _db.AgentUserMemories
            .Where(x => x.Id == id && x.UserId == _userId)
            .ExecuteDeleteAsync(ct);

        return deleted > 0 ? $"Deleted memory {id}" : $"Memory {id} not found.";
    }

    private static string ReadString(JsonDocument args, string key, string fallback = "")
        => args.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? fallback
            : fallback;

    private static bool ReadBool(JsonDocument args, string key)
        => args.RootElement.TryGetProperty(key, out var el) && el.ValueKind == JsonValueKind.True;
}
