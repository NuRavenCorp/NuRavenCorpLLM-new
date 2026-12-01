using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using NeurocentricAI.Api.Data;
using NeurocentricAI.Api.Conversations;
using NeurocentricAI.Api.Observability;
using NeurocentricAI.Api.Retrieval;

namespace NeurocentricAI.Api.Chat;

public sealed record StreamEvent(string Type, string? Text, CitationPayload[]? Citations);
public sealed record CitationPayload(Guid ChunkId, Guid DocumentId, string Snippet);

[Authorize]
public sealed class ChatHub(
    IChatClient chat,
    AppDbContext db,
    AgenticRetriever retriever,
    RetrieveTool retrieveTool,
    TitleGenerator titleGenerator,
    ILogger<ChatHub> log) : Hub
{
    public async IAsyncEnumerable<StreamEvent> Stream(
        Guid conversationId,
        string message,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var conversation = await db.Conversations.FindAsync([conversationId], ct);
        if (conversation is null)
        {
            throw new HubException("conversation not found");
        }

        Guid? userId = null;
        {
            var raw = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (Guid.TryParse(raw, out var parsed)) userId = parsed;
        }

        var history = await db.Messages
            .Where(m => m.ConversationId == conversationId)
            .OrderBy(m => m.CreatedUtc)
            .Select(m => new ChatMessage(
                string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase) ? ChatRole.User : ChatRole.Assistant,
                m.Text))
            .ToListAsync(ct);

        history.Add(new ChatMessage(ChatRole.User, message));
        db.Messages.Add(new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            Role = "user",
            Text = message
        });
        await db.SaveChangesAsync(ct);

        // ---- initial retrieval (eager, before streaming) ----
        var allHits = new List<RetrievedChunk>();
        if (conversation.KnowledgeBaseId is Guid knowledgeBaseId)
        {
            try
            {
                using var activity = Telemetry.Source.StartActivity("retrieve");
                activity?.SetTag("kbId", knowledgeBaseId);
                var step = await retriever.RunAsync(knowledgeBaseId, message, ct);
                activity?.SetTag("hits", step.Results.Count);
                allHits.AddRange(step.Results);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Initial retrieval failed for conversation {ConversationId}", conversationId);
            }
        }

        if (allHits.Count > 0)
        {
            var context = string.Join(
                "\n\n---\n\n",
                allHits.Select((hit, index) => $"[{index + 1}] {hit.Text}"));

            history.Insert(0, new ChatMessage(
                ChatRole.System,
                "Answer using the following retrieved context when relevant. Cite sources with [n].\n\n"
                + context));
        }

        // ---- structured function-call retrieval (the model decides when to call more) ----
        // UseFunctionInvocation() on the IChatClient builder handles the call-return-continue loop.
        var options = new ChatOptions();
        if (conversation.KnowledgeBaseId is Guid kbId)
        {
            // The tool's kbId is captured in the closure; the model only provides `query`.
            options.Tools = [retrieveTool.ForKnowledgeBase(kbId, ct)];
        }

        // ---- stream tokens ----
        var text = new StringBuilder();
        await foreach (var update in chat.GetStreamingResponseAsync(history, options, ct))
        {
            if (string.IsNullOrEmpty(update.Text))
            {
                continue;
            }

            text.Append(update.Text);
            yield return new StreamEvent("token", update.Text, null);
        }

        // ---- persist assistant message + citations ----
        var citations = allHits
            .Select(hit => new CitationPayload(
                hit.ChunkId,
                hit.DocumentId,
                hit.Text.Length > 200 ? hit.Text[..200] + "..." : hit.Text))
            .ToArray();

        var assistantText = text.ToString();
        db.Messages.Add(new Message
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            Role = "assistant",
            Text = assistantText,
            CitationsJson = citations.Length > 0 ? JsonSerializer.Serialize(citations) : null
        });

        // ---- query log (offline evaluation) ----
        if (userId.HasValue)
        {
            db.QueryLogs.Add(new QueryLog
            {
                Id = Guid.NewGuid(),
                UserId = userId.Value,
                ConversationId = conversationId,
                Query = message,
                KnowledgeBaseId = conversation.KnowledgeBaseId,
                RetrievedChunkIdsJson = allHits.Count > 0
                    ? JsonSerializer.Serialize(allHits.Select(h => h.ChunkId))
                    : null,
                CitedChunkIdsJson = citations.Length > 0
                    ? JsonSerializer.Serialize(citations.Select(c => c.ChunkId))
                    : null,
                ModelTarget = "General"
            });
        }

        await db.SaveChangesAsync(ct);

        var messageCount = await db.Messages.CountAsync(m => m.ConversationId == conversationId, ct);
        if (messageCount <= 2)
        {
            titleGenerator.GenerateAsync(conversationId, message, assistantText);
        }

        yield return new StreamEvent("citations", null, citations);

        log.LogInformation("Streamed response for conversation {ConversationId}", conversationId);
    }
}

