using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Application.Services.AgentMemory;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Infrastructure.Security;
using NuRavenCorpLLM.Services;
using System.Text;

namespace NuRavenCorpLLM.Hubs;

public interface IAgentClient
{
    Task ReceiveToken(Guid sessionId, string token);
    Task ToolExecutionStarted(Guid sessionId, string toolName, string statusText);
    Task ToolExecutionCompleted(Guid sessionId, string toolName);
    Task ToolConfirmationRequested(Guid sessionId, Guid approvalId, string toolName, string argumentsJson);
    Task ContextTelemetryUpdated(Guid sessionId, ContextTelemetry telemetry);
    Task SessionTitleUpdated(Guid sessionId, string title);
    Task TurnCompleted(Guid sessionId);
    Task MemoriesUpdated(Guid sessionId, string? agentId);
}

[Authorize]
public sealed class AgentHub : Hub<IAgentClient>
{
    private readonly ApplicationDbContext _db;
    private readonly ILlmGateway _llm;
    private readonly IEmbeddingService _embedding;
    private readonly MemoryContextBuilder _memoryContextBuilder;
    private readonly IMemoryWorkQueue _memoryQueue;
    private readonly ToolApprovalService _approvalService;
    private readonly ILogger<AgentHub> _logger;

    public AgentHub(
        ApplicationDbContext db,
        ILlmGateway llm,
        IEmbeddingService embedding,
        MemoryContextBuilder memoryContextBuilder,
        IMemoryWorkQueue memoryQueue,
        ToolApprovalService approvalService,
        ILogger<AgentHub> logger)
    {
        _db = db;
        _llm = llm;
        _embedding = embedding;
        _memoryContextBuilder = memoryContextBuilder;
        _memoryQueue = memoryQueue;
        _approvalService = approvalService;
        _logger = logger;
    }

    public async Task SendMessage(Guid sessionId, string agentId, string userPrompt)
    {
        var userId = Context.User?.GetUserId() ?? Guid.Empty;
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(userPrompt))
        {
            return;
        }

        var ct = Context.ConnectionAborted;
        var normalizedAgentId = string.IsNullOrWhiteSpace(agentId) ? "default" : agentId.Trim();

        await EnsureSessionAsync(userId, normalizedAgentId, sessionId, ct);
        _db.AgentChatMessages.Add(new AgentChatMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            UserId = userId,
            AgentId = normalizedAgentId,
            Role = "user",
            Content = userPrompt.Trim(),
            IsSummarized = false,
            CreatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync(ct);

        var built = await _memoryContextBuilder.BuildPromptAsync(userId, normalizedAgentId, sessionId, userPrompt, ct);
        await Clients.Caller.ContextTelemetryUpdated(sessionId, built.Telemetry);

        var tools = new AgentDataTools(_db, _embedding, userId, normalizedAgentId);
        var toolDefinitions = tools.GetTools();

        var messages = built.Messages;
        string finalAssistantText = string.Empty;

        try
        {
            for (var turn = 0; turn < 8; turn++)
            {
                var req = new LlmRequest
                {
                    Messages = messages,
                    Temperature = 0.35,
                    MaxTokens = 1600,
                    Tools = toolDefinitions
                        .Select(td => new LlmTool(td.Name, td.Description, td.Parameters))
                        .ToList()
                };

                var response = await _llm.CompleteAsync(req, ct);
                if (response.ToolCalls is null || response.ToolCalls.Count == 0)
                {
                    finalAssistantText = response.Content ?? string.Empty;
                    break;
                }

                messages.Add(new LlmMessage("assistant", response.Content ?? string.Empty, response.ToolCalls));

                foreach (var toolCall in response.ToolCalls)
                {
                    var definition = toolDefinitions.FirstOrDefault(x => x.Name == toolCall.Name);
                    if (definition is null)
                    {
                        messages.Add(new LlmMessage("tool", $"Unknown tool: {toolCall.Name}", ToolCallId: toolCall.Id));
                        continue;
                    }

                    if (definition.RequiresConfirmation)
                    {
                        var approvalId = Guid.NewGuid();
                        await Clients.Caller.ToolConfirmationRequested(
                            sessionId,
                            approvalId,
                            toolCall.Name,
                            toolCall.Arguments.RootElement.GetRawText());
                        var approved = await _approvalService.WaitForApprovalAsync(approvalId, ct);
                        if (!approved)
                        {
                            messages.Add(new LlmMessage("tool", $"Action '{toolCall.Name}' was denied by the user.", ToolCallId: toolCall.Id));
                            continue;
                        }
                    }

                    await Clients.Caller.ToolExecutionStarted(sessionId, toolCall.Name, $"Running {toolCall.Name}...");
                    string toolResult;
                    try
                    {
                        toolResult = await tools.ExecuteAsync(toolCall.Name, toolCall.Arguments, ct);
                    }
                    finally
                    {
                        await Clients.Caller.ToolExecutionCompleted(sessionId, toolCall.Name);
                    }

                    messages.Add(new LlmMessage("tool", toolResult, ToolCallId: toolCall.Id));
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AgentHub.SendMessage failed for session {SessionId}", sessionId);
            finalAssistantText = "Sorry, I hit an error while processing that request.";
        }

        if (string.IsNullOrWhiteSpace(finalAssistantText))
        {
            finalAssistantText = "I need a little more context. Please clarify what you'd like me to do.";
        }

        await StreamTokenLikeChunks(sessionId, finalAssistantText, ct);

        _db.AgentChatMessages.Add(new AgentChatMessage
        {
            Id = Guid.NewGuid(),
            SessionId = sessionId,
            UserId = userId,
            AgentId = normalizedAgentId,
            Role = "assistant",
            Content = finalAssistantText,
            IsSummarized = false,
            CreatedAt = DateTime.UtcNow
        });

        var session = await _db.AgentChatSessions.FirstAsync(x => x.SessionId == sessionId, ct);
        session.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _memoryQueue.EnqueueAsync(new MemoryWorkItem(
            userId,
            normalizedAgentId,
            sessionId,
            userPrompt,
            finalAssistantText), ct);
        await Clients.Caller.TurnCompleted(sessionId);
    }

    public Task ResolveToolConfirmation(Guid approvalId, bool approved)
    {
        _approvalService.Resolve(approvalId, approved);
        return Task.CompletedTask;
    }

    private async Task EnsureSessionAsync(Guid userId, string agentId, Guid sessionId, CancellationToken ct)
    {
        var exists = await _db.AgentChatSessions.AnyAsync(x => x.SessionId == sessionId, ct);
        if (exists)
        {
            return;
        }

        _db.AgentChatSessions.Add(new AgentChatSession
        {
            SessionId = sessionId,
            UserId = userId,
            AgentId = agentId,
            Title = "New Conversation",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync(ct);
    }

    private async Task StreamTokenLikeChunks(Guid sessionId, string content, CancellationToken ct)
    {
        foreach (var chunk in SplitIntoChunks(content, 80))
        {
            ct.ThrowIfCancellationRequested();
            await Clients.Caller.ReceiveToken(sessionId, chunk);
        }
    }

    private static IEnumerable<string> SplitIntoChunks(string input, int maxChunk)
    {
        if (string.IsNullOrEmpty(input))
        {
            yield break;
        }

        var sb = new StringBuilder();
        foreach (var part in input.Split(' '))
        {
            if (sb.Length + part.Length + 1 > maxChunk && sb.Length > 0)
            {
                yield return sb.ToString();
                sb.Clear();
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }
            sb.Append(part);
        }

        if (sb.Length > 0)
        {
            yield return sb.ToString();
        }
    }
}
