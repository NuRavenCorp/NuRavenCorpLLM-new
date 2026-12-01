using System.Runtime.CompilerServices;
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

        var allHits = new List<RetrievedChunk>();
        if (conversation.KnowledgeBaseId is Guid knowledgeBaseId)
        {
            try
            {
                using var activity = Telemetry.Source.StartActivity("retrieve");
                activity?.SetTag("kbId", knowledgeBaseId);
                var firstStep = await retriever.RunAsync(knowledgeBaseId, message, ct);
                activity?.SetTag("hits", firstStep.Results.Count);
                allHits.AddRange(firstStep.Results);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Retrieval failed for conversation {ConversationId}", conversationId);
            }
        }

        IReadOnlyList<RetrievedChunk> hits = allHits;
        if (hits.Count > 0)
        {
            var context = string.Join(
                "\n\n---\n\n",
                hits.Select((hit, index) => $"[{index + 1}] {hit.Text}"));

            history.Insert(0, new ChatMessage(
                ChatRole.System,
                "Answer using the following retrieved context when relevant. Cite sources with [n] where n is the context index.\n\n"
                + context));
        }

        var text = new StringBuilder();
        var tokenBuffer = new StringBuilder();
        var retrievedCount = allHits.Count;
        var restart = false;
        await foreach (var update in chat.GetStreamingResponseAsync(history, cancellationToken: ct))
        {
            if (string.IsNullOrEmpty(update.Text))
            {
                continue;
            }

            tokenBuffer.Append(update.Text);
            text.Append(update.Text);

            if (tokenBuffer.Length > 30 && tokenBuffer.ToString().Contains("RETRIEVE:", StringComparison.Ordinal))
            {
                var full = tokenBuffer.ToString();
                var marker = full.IndexOf("RETRIEVE:", StringComparison.Ordinal);
                var lineEnd = full.IndexOf('\n', marker);
                var retrieveQuery = (lineEnd == -1 ? full[(marker + 9)..] : full[(marker + 9)..lineEnd]).Trim();
                if (!string.IsNullOrWhiteSpace(retrieveQuery) && conversation.KnowledgeBaseId is Guid nextKbId)
                {
                    try
                    {
                        using var activity = Telemetry.Source.StartActivity("retrieve");
                        activity?.SetTag("kbId", nextKbId);
                        var secondStep = await retriever.RunAsync(nextKbId, retrieveQuery, ct);
                        activity?.SetTag("hits", secondStep.Results.Count);
                        allHits.AddRange(secondStep.Results);
                        history.Insert(0, new ChatMessage(
                            ChatRole.System,
                            "Additional context:\n" + string.Join(
                                "\n\n",
                                secondStep.Results.Select((hit, index) => $"[{retrievedCount + index + 1}] {hit.Text}"))));
                        retrievedCount += secondStep.Results.Count;
                        tokenBuffer.Clear();
                        text.Clear();
                        restart = true;
                        break;
                    }
                    catch (Exception ex)
                    {
                        log.LogWarning(ex, "Agentic retrieval failed for conversation {ConversationId}", conversationId);
                    }
                }
            }

            yield return new StreamEvent("token", update.Text, null);
        }

        if (restart)
        {
            await foreach (var update in chat.GetStreamingResponseAsync(history, cancellationToken: ct))
            {
                if (string.IsNullOrEmpty(update.Text))
                {
                    continue;
                }

                text.Append(update.Text);
                yield return new StreamEvent("token", update.Text, null);
            }
        }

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
