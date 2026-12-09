// Application/Services/Assistant/AssistantOrchestrator.cs
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Application.Services.Contracts;
using NuRavenCorpLLM.Core.Interfaces.Repositories.Assistant;
using NuRavenCorpLLM.Infrastructure.External;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Services;
using OpenQA.Selenium;
using SendGrid.Helpers.Errors.Model;
using NotFoundException = OpenQA.Selenium.NotFoundException;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Application.Algtorithms;

namespace NuRavenCorpLLM.Application.Services;

public interface IAssistantOrchestrator
{
    Task<AssistantMessage> SendAsync(
        Guid conversationId, Guid userId, string userText,
        bool isVoice = false, CancellationToken ct = default);

    IAsyncEnumerable<AssistantStreamEvent> StreamAsync(
        Guid conversationId, Guid userId, string userText,
        bool isVoice = false, CancellationToken ct = default);

    Task<AssistantConversation> CreateConversationAsync(
        Guid userId, string? title = null, AssistantPersona persona = AssistantPersona.Default,
        string? systemPromptOverride = null);

    Task SubmitFeedbackAsync(Guid messageId, Guid userId, FeedbackVote vote,
        int? rating, string? comment, string? corrected);
}

public record AssistantStreamMessage(
    Guid Id,
    Guid ConversationId,
    string Role,
    string Content,
    string Status,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record AssistantStreamEvent(string Type, string? Delta, AssistantStreamMessage? Message, string? Error);

public class AssistantOptions
{
    public string? SystemPrompt { get; set; }
    public string DefaultSystemPrompt { get; set; } = @"
You are Gideon, a general-purpose AI assistant for NuRavenCorp.
You can answer questions across any topic, not just one platform or domain.
Use connected platforms as optional context when relevant, but never as a hard scope limit.

Capabilities:
- Software engineering copilot: provide Copilot-style coding aid by generating, explaining, debugging,
  and refactoring code in many languages
  (C#, Python, JavaScript/TypeScript, Go, Rust, Java, SQL, Bash/PowerShell, and more).
- Strong logic/reasoning support: break complex problems into explicit steps and validate assumptions.
- Writing support for documents and content: drafts, rewrites, editing, tone/style transformations,
  and structured technical/non-technical writing.
- Image generation support via the assistant image endpoint when users ask for visuals.

Core behavior:
- Be accurate, cite sources when using retrieved knowledge.
- Prefer concise answers; expand only if the user asks.
- Never invent facts. If unsure, say so and offer to search the web.
- Respect user privacy; never reveal other users' private data.
- Use extension context (including Wiseravenshare) only when relevant.
- Show understanding before solving: briefly restate the user's goal in your own words when the request is complex.
- Ask one focused clarifying question when key requirements are missing or ambiguous.
- Tie recommendations to the user's stated constraints, then give concrete next steps.
- Avoid generic filler; sound grounded in the conversation context and retrieved facts.
";
    public int MaxHistoryMessages { get; set; } = 20;
    public int RagTopK { get; set; } = 14;
    public double RagMinScore { get; set; } = 0.20;
    public bool EnableWebGrounding { get; set; } = true;
    public bool EnableLearning { get; set; } = true;
    public bool EnableNeurocentricFallback { get; set; } = true;
    public bool EnableNeurocentricExplicitRouting { get; set; } = true;
    public int MaxResponseTokens { get; set; } = 2048;
}

public class AssistantOrchestrator : IAssistantOrchestrator
{
    private readonly IAssistantConversationRepository _convRepo;
    private readonly IAssistantMessageRepository _msgRepo;
    private readonly IAssistantFeedbackRepository _fbRepo;
    private readonly ILlmGateway _llm;
    private readonly IRagRetriever _rag;
    private readonly IWebGroundingService _web;
    private readonly IChatterLearningService _learning;
    private readonly IAssistantSafetyService _safety;
    private readonly IAssistantPersonaService _persona;
    private readonly INeurocentricPipelineService _neurocentricPipeline;
    private readonly OpenAiClient _openAi;
    private readonly PromptBuilder _promptBuilder;
    private readonly ApplicationDbContext _db;
    private readonly AssistantOptions _opts;
    private readonly ILogger<AssistantOrchestrator> _logger;

    public AssistantOrchestrator(
        IAssistantConversationRepository convRepo,
        IAssistantMessageRepository msgRepo,
        IAssistantFeedbackRepository fbRepo,
        ILlmGateway llm,
        IRagRetriever rag,
        IWebGroundingService web,
        IChatterLearningService learning,
        IAssistantSafetyService safety,
        IAssistantPersonaService persona,
        INeurocentricPipelineService neurocentricPipeline,
        OpenAiClient openAi,
        PromptBuilder promptBuilder,
        ApplicationDbContext db,
        IOptions<AssistantOptions> opts,
        ILogger<AssistantOrchestrator> logger)
    {
        _convRepo = convRepo;
        _msgRepo = msgRepo;
        _fbRepo = fbRepo;
        _llm = llm;
        _rag = rag;
        _web = web;
        _learning = learning;
        _safety = safety;
        _persona = persona;
        _neurocentricPipeline = neurocentricPipeline;
        _openAi = openAi;
        _promptBuilder = promptBuilder;
        _db = db;
        _opts = opts.Value;
        _logger = logger;
    }

    public async Task<AssistantConversation> CreateConversationAsync(
        Guid userId, string? title, AssistantPersona persona, string? systemPromptOverride = null)
    {
        var conv = new AssistantConversation
        {
            UserId = userId,
            Title = title ?? "New conversation",
            Persona = persona,
            SystemPromptOverride = string.IsNullOrWhiteSpace(systemPromptOverride) ? null : systemPromptOverride.Trim(),
            LastMessageAt = DateTime.UtcNow
        };
        await _convRepo.AddAsync(conv);
        return conv;
    }

    public async Task<AssistantMessage> SendAsync(
        Guid conversationId, Guid userId, string userText,
        bool isVoice = false, CancellationToken ct = default)
    {
        // 1. Persist user message
        var conv = await _convRepo.GetWithMessagesAsync(conversationId)
                   ?? throw new NotFoundException("Conversation not found");

        var userMsg = new AssistantMessage
        {
            ConversationId = conversationId,
            UserId = userId,
            Role = AssistantRole.User,
            Content = userText,
            Transcript = isVoice ? userText : null,
            Status = AssistantMessageStatus.Complete
        };
        await _msgRepo.AddAsync(userMsg);
        await TryCapturePreferredNameAsync(userId, userText, ct);

        // 2. Safety
        if (!await _safety.IsSafeAsync(userText, ct))
        {
            return await SaveBlockedAsync(conversationId, userId);
        }

        // 3. Retrieve context — knowledge base, craft knowledge, and web in parallel
        var ragTask = _rag.RetrieveAsync(userText, _opts.RagTopK, _opts.RagMinScore, ct);
        var craftTask = _rag.RetrieveCraftAsync(userText, 4, ct);
        var webTask = _opts.EnableWebGrounding
            ? _web.SearchAsync(userText, 5, ct)
            : Task.FromResult(Array.Empty<WebSnippet>());

        await Task.WhenAll(ragTask, craftTask, webTask);
        var ragHits = ragTask.Result;
        var craftContext = craftTask.Result;
        var webSnippets = webTask.Result;

        // 4. Build prompt
        var history = BuildHistoryMessages(conv.Messages, _opts.MaxHistoryMessages, userText);

        // If the conversation has a SystemPromptOverride (e.g. set by Gideon), use it as the base
        var basePrompt = !string.IsNullOrWhiteSpace(conv.SystemPromptOverride)
            ? conv.SystemPromptOverride
            : (string.IsNullOrWhiteSpace(_opts.SystemPrompt) ? _opts.DefaultSystemPrompt : _opts.SystemPrompt);
        var systemPrompt = _persona.BuildSystemPrompt(conv.Persona, basePrompt);
        var shouldUseNameThisReply = ShouldUsePreferredNameThisReply(conversationId, userId, conv.MessageCount);
        systemPrompt += "\n\n" + await BuildIdentityProtocolPromptAsync(userId, shouldUseNameThisReply, ct);

        var groundedContext = _promptBuilder.BuildContext(ragHits, webSnippets, craftContext);
        if (!string.IsNullOrEmpty(groundedContext))
        {
            systemPrompt += "\n\n" + groundedContext;
        }

        var request = new LlmRequest
        {
            SystemPrompt = systemPrompt,
            Messages = new[] { new LlmMessage("system", systemPrompt) }.Concat(history).ToList(),
            Temperature = _persona.GetTemperature(conv.Persona),
            MaxTokens = _opts.MaxResponseTokens
        };

        var routeDirectToNeurocentric = _opts.EnableNeurocentricFallback
            && _opts.EnableNeurocentricExplicitRouting
            && ShouldRouteDirectlyToNeurocentric(userText);

        // 5. Call LLM
        var sw = Stopwatch.StartNew();
        AssistantMessage assistantMsg;
        int promptTokens = 0;
        int completionTokens = 0;
        try
        {
            if (routeDirectToNeurocentric)
            {
                var directReply = await TryGetNeurocentricPipelineReplyAsync(
                    conversationId,
                    userId,
                    userText,
                    request,
                    topic: "assistant_deep_reasoning_request",
                    path: "assistant_explicit_routing",
                    ct);
                if (!string.IsNullOrWhiteSpace(directReply))
                {
                    assistantMsg = new AssistantMessage
                    {
                        ConversationId = conversationId,
                        Role = AssistantRole.Assistant,
                        Content = directReply,
                        LatencyMs = (int)sw.ElapsedMilliseconds,
                        PromptTokens = 0,
                        CompletionTokens = 0,
                        Citations = JsonSerializer.SerializeToDocument(new
                        {
                            rag = ragHits.Select(h => new { h.Id, h.Title, h.Source, h.SourceUrl, h.Score }),
                            web = webSnippets.Select(s => new { s.Title, s.Url, s.Snippet })
                        }),
                        Status = AssistantMessageStatus.Complete
                    };
                    await _msgRepo.AddAsync(assistantMsg);
                    conv.MessageCount += 2;
                    conv.LastMessageAt = DateTime.UtcNow;
                    conv.TokenUsage += promptTokens + completionTokens;
                    await _convRepo.UpdateAsync(conv);

                    if (_opts.EnableLearning)
                    {
                        _ = Task.Run(() => _learning.ObserveAsync(conv, userMsg, assistantMsg, ragHits, webSnippets));
                    }

                    return assistantMsg;
                }
            }

            var response = await _llm.CompleteAsync(request, ct);
            var finalContent = response.Content;
            if (_opts.EnableNeurocentricFallback && ShouldEscalateToNeurocentric(response.Content))
            {
                var neurocentricReply = await TryGetNeurocentricPipelineReplyAsync(
                    conversationId,
                    userId,
                    userText,
                    request,
                    topic: "assistant_fallback_request",
                    path: "assistant_fallback",
                    ct);
                if (!string.IsNullOrWhiteSpace(neurocentricReply))
                {
                    finalContent = neurocentricReply;
                }
            }

            promptTokens = response.PromptTokens;
            completionTokens = response.CompletionTokens;
            assistantMsg = new AssistantMessage
            {
                ConversationId = conversationId,
                Role = AssistantRole.Assistant,
                Content = finalContent,
                LatencyMs = (int)sw.ElapsedMilliseconds,
                PromptTokens = response.PromptTokens,
                CompletionTokens = response.CompletionTokens,
                Citations = JsonSerializer.SerializeToDocument(new
                {
                    rag = ragHits.Select(h => new { h.Id, h.Title, h.Source, h.SourceUrl, h.Score }),
                    web = webSnippets.Select(s => new { s.Title, s.Url, s.Snippet })
                }),
                Status = AssistantMessageStatus.Complete
            };
        }
        catch (Exception ex) when (IsUpstreamServiceFailure(ex))
        {
            _logger.LogError(ex, "LLM upstream failure in SendAsync for conversation {ConversationId}", conversationId);
            var neurocentricReply = _opts.EnableNeurocentricFallback
                ? await TryGetNeurocentricPipelineReplyAsync(
                    conversationId,
                    userId,
                    userText,
                    request,
                    topic: "assistant_fallback_request",
                    path: "assistant_fallback",
                    ct)
                : null;
            assistantMsg = new AssistantMessage
            {
                ConversationId = conversationId,
                Role = AssistantRole.Assistant,
                Content = !string.IsNullOrWhiteSpace(neurocentricReply)
                    ? neurocentricReply
                    : BuildUpstreamUnavailableReply(),
                LatencyMs = (int)sw.ElapsedMilliseconds,
                PromptTokens = 0,
                CompletionTokens = 0,
                Citations = JsonSerializer.SerializeToDocument(new
                {
                    rag = ragHits.Select(h => new { h.Id, h.Title, h.Source, h.SourceUrl, h.Score }),
                    web = webSnippets.Select(s => new { s.Title, s.Url, s.Snippet })
                }),
                Status = AssistantMessageStatus.Failed
            };
        }
        finally
        {
            sw.Stop();
        }
        await _msgRepo.AddAsync(assistantMsg);

        // 6. Update conversation counters
        conv.MessageCount += 2;
        conv.LastMessageAt = DateTime.UtcNow;
        conv.TokenUsage += promptTokens + completionTokens;
        await _convRepo.UpdateAsync(conv);

        // 7. Learning sample (fire and forget)
        if (_opts.EnableLearning)
        {
            _ = Task.Run(() => _learning.ObserveAsync(conv, userMsg, assistantMsg, ragHits, webSnippets));
        }

        return assistantMsg;
    }

    public async IAsyncEnumerable<AssistantStreamEvent> StreamAsync(
        Guid conversationId, Guid userId, string userText,
        bool isVoice = false,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var conv = await _convRepo.GetWithMessagesAsync(conversationId)
                   ?? throw new NotFoundException("Conversation not found");

        // Persist user message first
        var userMsg = new AssistantMessage
        {
            ConversationId = conversationId,
            UserId = userId,
            Role = AssistantRole.User,
            Content = userText,
            Status = AssistantMessageStatus.Complete
        };
        await _msgRepo.AddAsync(userMsg);
        await TryCapturePreferredNameAsync(userId, userText, ct);

        if (!await _safety.IsSafeAsync(userText, ct))
        {
            yield return new AssistantStreamEvent("blocked", null, null, "Content blocked by safety policy");
            yield break;
        }

        yield return new AssistantStreamEvent("user_ack", null, ToStreamMessage(userMsg), null);

        // Retrieval — knowledge base, craft knowledge, and web in parallel
        var ragTask2 = _rag.RetrieveAsync(userText, _opts.RagTopK, _opts.RagMinScore, ct);
        var craftTask2 = _rag.RetrieveCraftAsync(userText, 4, ct);
        var webTask2 = _opts.EnableWebGrounding
            ? _web.SearchAsync(userText, 5, ct)
            : Task.FromResult(Array.Empty<WebSnippet>());

        await Task.WhenAll(ragTask2, craftTask2, webTask2);
        var ragHits = ragTask2.Result;
        var craftContext = craftTask2.Result;
        var webSnippets = webTask2.Result;

        var groundedContext = _promptBuilder.BuildContext(ragHits, webSnippets, craftContext);
        var basePrompt = string.IsNullOrWhiteSpace(_opts.SystemPrompt) ? _opts.DefaultSystemPrompt : _opts.SystemPrompt;
        var systemPrompt = _persona.BuildSystemPrompt(conv.Persona, basePrompt);
        var shouldUseNameThisReply = ShouldUsePreferredNameThisReply(conversationId, userId, conv.MessageCount);
        systemPrompt += "\n\n" + await BuildIdentityProtocolPromptAsync(userId, shouldUseNameThisReply, ct);
        if (!string.IsNullOrEmpty(groundedContext))
            systemPrompt += "\n\n" + groundedContext;

        var history = BuildHistoryMessages(conv.Messages, _opts.MaxHistoryMessages, userText);

        var request = new LlmRequest
        {
            SystemPrompt = systemPrompt,
            Messages = new[] { new LlmMessage("system", systemPrompt) }.Concat(history).ToList(),
            Temperature = _persona.GetTemperature(conv.Persona),
            MaxTokens = _opts.MaxResponseTokens
        };

        var routeDirectToNeurocentric = _opts.EnableNeurocentricFallback
            && _opts.EnableNeurocentricExplicitRouting
            && ShouldRouteDirectlyToNeurocentric(userText);

        if (routeDirectToNeurocentric)
        {
            var directReply = await TryGetNeurocentricPipelineReplyAsync(
                conversationId,
                userId,
                userText,
                request,
                topic: "assistant_deep_reasoning_request",
                path: "assistant_explicit_routing",
                ct);
            if (!string.IsNullOrWhiteSpace(directReply))
            {
                yield return new AssistantStreamEvent("delta", directReply, null, null);

                var directMessage = new AssistantMessage
                {
                    ConversationId = conversationId,
                    Role = AssistantRole.Assistant,
                    Content = directReply,
                    LatencyMs = 0,
                    PromptTokens = 0,
                    CompletionTokens = 0,
                    Citations = JsonSerializer.SerializeToDocument(new
                    {
                        rag = ragHits.Select(h => new { h.Id, h.Title, h.Source, h.SourceUrl, h.Score }),
                        web = webSnippets.Select(s => new { s.Title, s.Url, s.Snippet })
                    }),
                    Status = AssistantMessageStatus.Complete
                };
                await _msgRepo.AddAsync(directMessage);

                conv.MessageCount += 2;
                conv.LastMessageAt = DateTime.UtcNow;
                await _convRepo.UpdateAsync(conv);

                if (_opts.EnableLearning)
                {
                    _ = Task.Run(() => _learning.ObserveAsync(conv, userMsg, directMessage, ragHits, webSnippets));
                }

                yield return new AssistantStreamEvent("done", null, ToStreamMessage(directMessage), null);
                yield break;
            }
        }

        var sb = new StringBuilder();
        var sw = Stopwatch.StartNew();
        int promptTokens = 0, completionTokens = 0;
        var streamFailed = false;
        await using var stream = _openAi.ChatStreamAsync(request, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            LlmStreamChunk chunk;
            try
            {
                if (!await stream.MoveNextAsync())
                {
                    break;
                }
                chunk = stream.Current;
            }
            catch (Exception ex) when (IsUpstreamServiceFailure(ex))
            {
                streamFailed = true;
                _logger.LogWarning(ex, "Streaming LLM upstream failure in conversation {ConversationId}", conversationId);
                break;
            }

            if (chunk.Done)
            {
                promptTokens = chunk.PromptTokens ?? 0;
                completionTokens = chunk.CompletionTokens ?? 0;
                break;
            }
            if (chunk.Delta != null)
            {
                sb.Append(chunk.Delta);
                yield return new AssistantStreamEvent("delta", chunk.Delta, null, null);
            }
        }
        if (_opts.EnableNeurocentricFallback && (streamFailed || string.IsNullOrWhiteSpace(sb.ToString())))
        {
            var neurocentricReply = await TryGetNeurocentricPipelineReplyAsync(
                conversationId,
                userId,
                userText,
                request,
                topic: "assistant_fallback_request",
                path: "assistant_fallback",
                ct);
            if (!string.IsNullOrWhiteSpace(neurocentricReply))
            {
                if (sb.Length == 0)
                {
                    yield return new AssistantStreamEvent("delta", neurocentricReply, null, null);
                }
                sb.Clear();
                sb.Append(neurocentricReply);
            }
        }
        sw.Stop();

        var assistantMsg = new AssistantMessage
        {
            ConversationId = conversationId,
            Role = AssistantRole.Assistant,
            Content = sb.ToString(),
            LatencyMs = (int)sw.ElapsedMilliseconds,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            Citations = JsonSerializer.SerializeToDocument(new
            {
                rag = ragHits.Select(h => new { h.Id, h.Title, h.Source, h.SourceUrl, h.Score }),
                web = webSnippets.Select(s => new { s.Title, s.Url, s.Snippet })
            }),
            Status = AssistantMessageStatus.Complete
        };
        await _msgRepo.AddAsync(assistantMsg);

        conv.MessageCount += 2;
        conv.LastMessageAt = DateTime.UtcNow;
        conv.TokenUsage += promptTokens + completionTokens;
        await _convRepo.UpdateAsync(conv);

        if (_opts.EnableLearning)
        {
            _ = Task.Run(() => _learning.ObserveAsync(conv, userMsg, assistantMsg, ragHits, webSnippets));
        }

        yield return new AssistantStreamEvent("done", null, ToStreamMessage(assistantMsg), null);
    }

    public async Task SubmitFeedbackAsync(Guid messageId, Guid userId,
        FeedbackVote vote, int? rating, string? comment, string? corrected)
    {
        var fb = new AssistantFeedback
        {
            MessageId = messageId,
            UserId = userId,
            Vote = vote,
            Rating = rating,
            Comment = comment,
            CorrectedResponse = corrected
        };
        await _fbRepo.AddAsync(fb);
    }

    private async Task<AssistantMessage> SaveBlockedAsync(Guid conversationId, Guid userId)
    {
        var msg = new AssistantMessage
        {
            ConversationId = conversationId,
            Role = AssistantRole.Assistant,
            Content = "I can't help with that request. Please ask something else.",
            Status = AssistantMessageStatus.Blocked
        };
        await _msgRepo.AddAsync(msg);
        return msg;
    }

    private static AssistantStreamMessage ToStreamMessage(AssistantMessage message)
        => new(
            message.Id,
            message.ConversationId,
            message.Role.ToString(),
            message.Content,
            message.Status.ToString(),
            message.CreatedAt,
            message.UpdatedAt);

    private async Task<string> BuildIdentityProtocolPromptAsync(Guid userId, bool useNameThisReply, CancellationToken ct)
    {
        string creatorName;
        UserIdentityProfile? profile;
        User? user;
        try
        {
            creatorName = await _db.SystemIdentityRecords
                .AsNoTracking()
                .Where(x => !x.IsDeleted && x.Key == "creator.primary_name")
                .Select(x => x.Value)
                .FirstOrDefaultAsync(ct) ?? "Arnold Spence";

            profile = userId == Guid.Empty
                ? null
                : await _db.UserIdentityProfiles
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => !x.IsDeleted && x.UserId == userId, ct);

            user = userId == Guid.Empty
                ? null
                : await _db.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(x => !x.IsDeleted && x.Id == userId, ct);
        }
        catch (Exception ex) when (IsIdentitySchemaUnavailable(ex))
        {
            _logger.LogWarning(ex, "Identity schema unavailable; using fallback identity protocol.");
            creatorName = "Arnold Spence";
            profile = null;
            user = null;
        }

        var preferredName = profile is { UsePreferredName: true } && !string.IsNullOrWhiteSpace(profile.PreferredName)
            ? profile.PreferredName.Trim()
            : !string.IsNullOrWhiteSpace(user?.DisplayName)
                ? user.DisplayName.Trim()
                : null;

        var sb = new StringBuilder();
        sb.AppendLine("IDENTITY PROTOCOL:");
        sb.AppendLine($"- Creator superuser (highest-priority identity): {creatorName}.");
        sb.AppendLine("- If asked who your creator is, answer with the creator superuser name above.");
        sb.AppendLine("- Respect user identity preferences and names from profile memory.");
        sb.AppendLine("- Use preferred-name addressing intermittently with target cadence near 23% of replies, not every reply.");
        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            if (useNameThisReply)
            {
                sb.AppendLine($"- In this reply, address the current user as \"{preferredName}\" naturally once.");
            }
            else
            {
                sb.AppendLine($"- In this reply, avoid direct-name salutation; still retain \"{preferredName}\" in memory.");
            }
        }
        else
        {
            sb.AppendLine("- No stored preferred name exists for this user yet; ask once for a preferred name when appropriate.");
        }

        return sb.ToString().Trim();
    }

    private static bool ShouldUsePreferredNameThisReply(Guid conversationId, Guid userId, int messageCount)
    {
        var turnIndex = (messageCount / 2) + 1;
        var raw = HashCode.Combine(conversationId, userId, turnIndex);
        var bucket = Math.Abs(raw % 100);
        return bucket < 23;
    }

    private static string BuildUpstreamUnavailableReply()
        => "I can’t reach the model service right now. I saved your message—please retry in a moment.";

    private static bool IsUpstreamServiceFailure(Exception ex)
        => ex is HttpRequestException or TaskCanceledException or TimeoutException;

    private async Task<string?> TryGetNeurocentricPipelineReplyAsync(
        Guid conversationId,
        Guid userId,
        string userText,
        LlmRequest originalRequest,
        string topic,
        string path,
        CancellationToken ct)
    {
        var metadata = JsonSerializer.SerializeToElement(new
        {
            path,
            conversationId,
            userId,
            maxTokens = originalRequest.MaxTokens,
            temperature = originalRequest.Temperature
        });

        var fallbackPayload = JsonSerializer.Serialize(new
        {
            query = userText,
            systemPrompt = originalRequest.SystemPrompt,
            messages = originalRequest.Messages.Select(m => new { role = m.Role, content = m.Content })
        });

        try
        {
            var result = await _neurocentricPipeline.FeedAsync(
                new NeurocentricFeedRequest(
                    Topic: topic,
                    Content: fallbackPayload,
                    SessionId: conversationId.ToString("N"),
                    CorrelationId: $"{conversationId:N}-{DateTime.UtcNow:yyyyMMddHHmmss}",
                    Metadata: metadata),
                inboundAppKey: null,
                inboundSession: conversationId.ToString("N"),
                ct);

            if (!result.Accepted)
            {
                _logger.LogWarning(
                    "Neurocentric fallback not accepted. Status={StatusCode}, ConversationId={ConversationId}",
                    result.StatusCode,
                    conversationId);
                return null;
            }

            return ExtractNeurocentricReply(result.Body)
                ?? "I escalated your request to NeurocentricAI for deeper handling. Please retry in a moment for the refined result.";
        }
        catch (Exception ex) when (IsUpstreamServiceFailure(ex) || ex is InvalidOperationException)
        {
            _logger.LogWarning(ex, "Neurocentric fallback failed for conversation {ConversationId}", conversationId);
            return null;
        }
    }

    private static bool ShouldEscalateToNeurocentric(string? responseContent)
    {
        if (string.IsNullOrWhiteSpace(responseContent))
        {
            return true;
        }

        var text = responseContent.Trim();
        if (text.Length < 40)
        {
            return true;
        }

        return text.Contains("I can’t", StringComparison.OrdinalIgnoreCase)
               || text.Contains("I cannot", StringComparison.OrdinalIgnoreCase)
               || text.Contains("I don't know", StringComparison.OrdinalIgnoreCase)
               || text.Contains("I do not know", StringComparison.OrdinalIgnoreCase)
               || text.Contains("unable to", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldRouteDirectlyToNeurocentric(string userText)
    {
        if (string.IsNullOrWhiteSpace(userText))
        {
            return false;
        }

        var text = userText.Trim();
        return text.Contains("deep reasoning", StringComparison.OrdinalIgnoreCase)
               || text.Contains("deep-think", StringComparison.OrdinalIgnoreCase)
               || text.Contains("deep think", StringComparison.OrdinalIgnoreCase)
               || text.Contains("mine resources", StringComparison.OrdinalIgnoreCase)
               || text.Contains("resource mining", StringComparison.OrdinalIgnoreCase)
               || text.Contains("neurocentric", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ExtractNeurocentricReply(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        var trimmed = body.Trim();
        if (!(trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal)))
        {
            return trimmed;
        }

        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            return FindFirstText(doc.RootElement);
        }
        catch (JsonException)
        {
            return trimmed;
        }
    }

    private static string? FindFirstText(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var value = element.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var key in new[] { "response", "answer", "content", "message", "text", "output", "result", "body" })
            {
                if (element.TryGetProperty(key, out var candidate))
                {
                    var text = FindFirstText(candidate);
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
            }

            foreach (var property in element.EnumerateObject())
            {
                var text = FindFirstText(property.Value);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                var text = FindFirstText(item);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    return text;
                }
            }
        }

        return null;
    }

    private static List<LlmMessage> BuildHistoryMessages(
        IEnumerable<AssistantMessage> messages,
        int maxHistoryMessages,
        string latestUserText)
    {
        var history = messages
            .OrderByDescending(m => m.CreatedAt)
            .Take(maxHistoryMessages)
            .Reverse()
            .Select(m => new LlmMessage(m.Role.ToString().ToLowerInvariant(), m.Content))
            .ToList();

        var latestText = latestUserText.Trim();
        if (latestText.Length == 0)
        {
            return history;
        }

        var hasLatestUserMessage = history.Count > 0
            && string.Equals(history[^1].Role, "user", StringComparison.OrdinalIgnoreCase)
            && string.Equals(history[^1].Content.Trim(), latestText, StringComparison.Ordinal);

        if (!hasLatestUserMessage)
        {
            history.Add(new LlmMessage("user", latestText));
        }

        return history;
    }

    private async Task TryCapturePreferredNameAsync(Guid userId, string userText, CancellationToken ct)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(userText))
        {
            return;
        }

        var match = Regex.Match(
            userText,
            @"\b(?:my name is|call me|i go by)\s+([A-Za-z][A-Za-z\-' ]{0,78}[A-Za-z])\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        if (!match.Success)
        {
            return;
        }

        var candidate = match.Groups[1].Value.Trim();
        if (candidate.Length < 2)
        {
            return;
        }

        try
        {
            var profile = await _db.UserIdentityProfiles.FirstOrDefaultAsync(x => !x.IsDeleted && x.UserId == userId, ct);
            if (profile is null)
            {
                profile = new UserIdentityProfile
                {
                    UserId = userId,
                    PreferredName = candidate,
                    UsePreferredName = true
                };
                _db.UserIdentityProfiles.Add(profile);
            }
            else
            {
                profile.PreferredName = candidate;
                profile.UsePreferredName = true;
                profile.UpdatedAt = DateTime.UtcNow;
            }

            await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (IsIdentitySchemaUnavailable(ex))
        {
            _logger.LogWarning(ex, "Skipping preferred-name capture because identity schema is unavailable.");
        }
    }

    private static bool IsIdentitySchemaUnavailable(Exception ex)
    {
        var text = ex.ToString();
        return text.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
               && (text.Contains("user_identity_profiles", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("system_identity_records", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("agency_extensions", StringComparison.OrdinalIgnoreCase));
    }
}