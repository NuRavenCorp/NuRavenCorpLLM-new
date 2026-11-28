using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Services;
using Microsoft.AspNetCore.SignalR;

namespace NuRavenCorpLLM.Application.Services.AgentMemory;

public sealed class MemoryExtractionWorker : BackgroundService
{
    private readonly IMemoryWorkQueue _queue;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHubContext<AgentHub, IAgentClient> _hubContext;
    private readonly ILogger<MemoryExtractionWorker> _logger;

    public MemoryExtractionWorker(
        IMemoryWorkQueue queue,
        IServiceScopeFactory scopeFactory,
        IHubContext<AgentHub, IAgentClient> hubContext,
        ILogger<MemoryExtractionWorker> logger)
    {
        _queue = queue;
        _scopeFactory = scopeFactory;
        _hubContext = hubContext;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            MemoryWorkItem work;
            try
            {
                work = await _queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var llm = scope.ServiceProvider.GetRequiredService<ILlmGateway>();
                var embedding = scope.ServiceProvider.GetRequiredService<IEmbeddingService>();

                await GenerateSessionTitleIfNewAsync(db, llm, work, stoppingToken);
                await ExtractAndUpsertFactsAsync(db, llm, embedding, work, stoppingToken);
                await UpdateShortTermSummaryIfNeededAsync(db, llm, work.SessionId, stoppingToken);
                await _hubContext.Clients.User(work.UserId.ToString("D")).MemoriesUpdated(work.SessionId, work.AgentId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed processing memory extraction for Session {SessionId}", work.SessionId);
            }
        }
    }

    private static async Task GenerateSessionTitleIfNewAsync(
        ApplicationDbContext db,
        ILlmGateway llm,
        MemoryWorkItem work,
        CancellationToken ct)
    {
        var session = await db.AgentChatSessions.FirstOrDefaultAsync(
            s => s.SessionId == work.SessionId && s.UserId == work.UserId, ct);

        if (session is null)
        {
            session = new AgentChatSession
            {
                SessionId = work.SessionId,
                UserId = work.UserId,
                AgentId = work.AgentId,
                Title = "New Conversation"
            };
            db.AgentChatSessions.Add(session);
        }

        session.UpdatedAt = DateTime.UtcNow;
        if (!string.Equals(session.Title, "New Conversation", StringComparison.OrdinalIgnoreCase))
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        var req = new LlmRequest
        {
            JsonMode = false,
            Temperature = 0.2,
            MaxTokens = 32,
            Messages =
            [
                new LlmMessage("system", "Generate a concise 3-to-5 word conversation title. Return title text only."),
                new LlmMessage("user", $"User: {work.UserMessage}\nAssistant: {work.AssistantReply}")
            ]
        };
        var response = await llm.CompleteAsync(req, ct);
        var title = (response.Content ?? string.Empty).Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(title))
        {
            session.Title = title.Length > 160 ? title[..160] : title;
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task ExtractAndUpsertFactsAsync(
        ApplicationDbContext db,
        ILlmGateway llm,
        IEmbeddingService embedding,
        MemoryWorkItem work,
        CancellationToken ct)
    {
        var req = new LlmRequest
        {
            JsonMode = true,
            Temperature = 0.1,
            MaxTokens = 512,
            Messages =
            [
                new LlmMessage("system",
                    """
                    Extract ONLY durable, reusable facts, user preferences, or project specs.
                    Ignore greetings and short-lived statements.
                    Return JSON shape:
                    {"facts":[{"fact":"...","category":"preference|project|entity","isGlobalUserPreference":true|false}]}
                    If none, return {"facts":[]}.
                    """),
                new LlmMessage("user", $"User: {work.UserMessage}\nAssistant: {work.AssistantReply}")
            ]
        };

        var response = await llm.CompleteAsync(req, ct);
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(response.Content) ? """{"facts":[]}""" : response.Content);
        if (!doc.RootElement.TryGetProperty("facts", out var facts) || facts.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in facts.EnumerateArray())
        {
            var fact = item.TryGetProperty("fact", out var factEl) ? factEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(fact))
            {
                continue;
            }

            var category = item.TryGetProperty("category", out var categoryEl) ? categoryEl.GetString() : "project";
            var isGlobal = item.TryGetProperty("isGlobalUserPreference", out var globalEl) && globalEl.ValueKind == JsonValueKind.True;
            var normalizedFact = fact.Trim();
            var normalizedCategory = string.IsNullOrWhiteSpace(category) ? "project" : category.Trim();
            var existing = await db.AgentUserMemories.FirstOrDefaultAsync(x =>
                x.UserId == work.UserId &&
                x.AgentId == (isGlobal ? null : work.AgentId) &&
                x.Fact.ToLower() == normalizedFact.ToLower(), ct);
            var vector = await embedding.EmbedAsync(normalizedFact, ct);

            if (existing is not null)
            {
                existing.Category = normalizedCategory;
                existing.Embedding = vector;
                existing.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                db.AgentUserMemories.Add(new AgentUserMemory
                {
                    Id = Guid.NewGuid(),
                    UserId = work.UserId,
                    AgentId = isGlobal ? null : work.AgentId,
                    Fact = normalizedFact,
                    Category = normalizedCategory,
                    Embedding = vector,
                    UpdatedAt = DateTime.UtcNow,
                    LastAccessedAt = DateTime.UtcNow,
                    AccessCount = 1
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    private static async Task UpdateShortTermSummaryIfNeededAsync(
        ApplicationDbContext db,
        ILlmGateway llm,
        Guid sessionId,
        CancellationToken ct)
    {
        var unsummarized = await db.AgentChatMessages
            .Where(x => x.SessionId == sessionId && !x.IsSummarized)
            .OrderBy(x => x.CreatedAt)
            .ToListAsync(ct);

        if (unsummarized.Count <= 12)
        {
            return;
        }

        var batchToFold = unsummarized.Take(6).ToList();
        var summaryRow = await db.AgentSessionSummaries.FirstOrDefaultAsync(x => x.SessionId == sessionId, ct);
        var transcript = string.Join('\n', batchToFold.Select(x => $"{x.Role}: {x.Content}"));
        var req = new LlmRequest
        {
            Temperature = 0.2,
            MaxTokens = 320,
            Messages =
            [
                new LlmMessage("system", "Condense prior summary and new lines into one concise paragraph preserving key entities and decisions."),
                new LlmMessage("user", $"Previous Summary:\n{summaryRow?.SummaryText ?? "None"}\n\nNew Lines:\n{transcript}")
            ]
        };

        var response = await llm.CompleteAsync(req, ct);
        var updatedSummary = (response.Content ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(updatedSummary))
        {
            return;
        }

        if (summaryRow is null)
        {
            db.AgentSessionSummaries.Add(new AgentSessionSummary
            {
                SessionId = sessionId,
                SummaryText = updatedSummary,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            summaryRow.SummaryText = updatedSummary;
            summaryRow.UpdatedAt = DateTime.UtcNow;
        }

        foreach (var msg in batchToFold)
        {
            msg.IsSummarized = true;
        }

        await db.SaveChangesAsync(ct);
    }
}
