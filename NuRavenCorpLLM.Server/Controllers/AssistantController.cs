// API/Controllers/Assistant/AssistantController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Core.Interfaces.Repositories.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Infrastructure.Security;
using NuRavenCorpLLM.Services;
using OpenQA.Selenium;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/assistant")]
[Authorize]
public class AssistantController : ControllerBase
{
    private readonly NuRavenCorpLLM.Application.Services.IAssistantOrchestrator _orchestrator;
    private readonly ISpeechToTextService _stt;
    private readonly ITextToSpeechService _tts;
    private readonly IEmbeddingService _embedding;
    private readonly IImageGenerationService _imageGeneration;
    private readonly ITrainingCorpusMirrorService _trainingCorpusMirror;
    private readonly Core.Interfaces.Repositories.Assistant.IAssistantConversationRepository _convRepo;
    private readonly Core.Interfaces.Repositories.Assistant.IAssistantMessageRepository _msgRepo;
    private readonly ILogger<AssistantController> _logger;

    public AssistantController(
        NuRavenCorpLLM.Application.Services.IAssistantOrchestrator orchestrator,
        ISpeechToTextService stt,
        ITextToSpeechService tts,
        IEmbeddingService embedding,
        IImageGenerationService imageGeneration,
        ITrainingCorpusMirrorService trainingCorpusMirror,
        Core.Interfaces.Repositories.Assistant.IAssistantConversationRepository convRepo,
        Core.Interfaces.Repositories.Assistant.IAssistantMessageRepository msgRepo,
        ILogger<AssistantController> logger)
    {
        _orchestrator = orchestrator;
        _stt = stt;
        _tts = tts;
        _embedding = embedding;
        _imageGeneration = imageGeneration;
        _trainingCorpusMirror = trainingCorpusMirror;
        _convRepo = convRepo;
        _msgRepo = msgRepo;
        _logger = logger;
    }

    [AllowAnonymous]
    [HttpPost("conversations")]
    public async Task<IActionResult> Create([FromBody] CreateConversationDto dto)
    {
        var userId = ResolveUserId();
        var conv = await _orchestrator.CreateConversationAsync(
            userId,
            dto.Title,
            Enum.TryParse<AssistantPersona>(dto.Persona, true, out var p) ? p : AssistantPersona.Default,
            dto.SystemPromptOverride);
        return Ok(ToConversationDto(conv));
    }

    [AllowAnonymous]
    [HttpGet("conversations")]
    public async Task<IActionResult> List()
    {
        var conversations = await _convRepo.GetByUserAsync(ResolveUserId());
        return Ok(conversations.Select(ToConversationDto));
    }

    [AllowAnonymous]
    [HttpGet("conversations/{id:guid}")]
    public async Task<IActionResult> Get(Guid id)
    {
        var userId = ResolveUserId();
        var conversation = await _convRepo.GetWithMessagesAsync(id);
        if (conversation is null)
        {
            return NotFound(new { message = "Conversation not found." });
        }
        if (conversation.UserId != userId)
        {
            return NotFound(new { message = "Conversation not found." });
        }

        return Ok(ToConversationDto(conversation));
    }

    [AllowAnonymous]
    [HttpPost("conversations/{id:guid}/messages")]
    public async Task<IActionResult> Send(Guid id, [FromBody] SendMessageDto dto)
    {
        if (dto is null || string.IsNullOrWhiteSpace(dto.Text))
        {
            return BadRequest(new { message = "Message text is required." });
        }

        var userId = ResolveUserId();
        var conversation = await _convRepo.GetByIdAsync(id);
        if (conversation is null || conversation.UserId != userId)
        {
            return NotFound(new { message = "Conversation not found." });
        }

        try
        {
            var msg = await _orchestrator.SendAsync(id, userId, dto.Text, dto.IsVoice);
            return Ok(ToMessageDto(msg));
        }
        catch (NotFoundException)
        {
            return NotFound(new { message = "Conversation not found." });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = "Assistant model quota/rate limit reached. Please retry shortly."
            });
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Assistant upstream request failed for conversation {ConversationId}", id);
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "Assistant model service is unavailable. Please retry in a moment."
            });
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (IsSchemaMismatch(ex))
        {
            _logger.LogError(ex, "Assistant schema mismatch while sending message for conversation {ConversationId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Assistant storage schema is updating. Please retry shortly."
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled assistant send failure for conversation {ConversationId}", id);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                message = "Assistant temporarily unavailable. Please retry shortly."
            });
        }
    }

    [AllowAnonymous]
    [HttpPost("/api/chat")]
    public async Task<IActionResult> ChatCompat([FromBody] ChatCompatRequest? dto)
    {
        var text = ResolveCompatText(dto);
        if (string.IsNullOrWhiteSpace(text))
        {
            return BadRequest(new { message = "Message text is required." });
        }

        var userId = ResolveUserId();
        AssistantConversation conversation;
        if (dto?.ConversationId is Guid conversationId && conversationId != Guid.Empty)
        {
            var existingConversation = await _convRepo.GetByIdAsync(conversationId);
            if (existingConversation is null || existingConversation.UserId != userId)
            {
                return NotFound(new { message = "Conversation not found." });
            }
            conversation = existingConversation;
        }
        else
        {
            conversation = await _orchestrator.CreateConversationAsync(
                userId,
                string.IsNullOrWhiteSpace(dto?.Title) ? "Ravenchat" : dto!.Title,
                AssistantPersona.Default,
                null);
        }

        var msg = await _orchestrator.SendAsync(conversation.Id, userId, text.Trim(), false);
        return Ok(new
        {
            response = msg.Content,
            message = msg.Content,
            conversationId = conversation.Id,
            messageId = msg.Id
        });
    }

    [HttpPost("audio/transcribe")]
    [RequestSizeLimit(25_000_000)]
    public async Task<IActionResult> Transcribe(IFormFile audio)
    {
        using var s = audio.OpenReadStream();
        var result = await _stt.TranscribeAsync(s, audio.ContentType);
        return Ok(result);
    }

    [HttpPost("audio/speak")]
    public async Task<IActionResult> Speak([FromBody] SpeakDto dto)
    {
        var result = await _tts.SynthesizeAsync(dto.Text, dto.VoiceId ?? "alloy");
        return File(result.Audio, result.MimeType);
    }

    [HttpPost("images/generate")]
    public async Task<IActionResult> GenerateImage([FromBody] ImageGenerateDto dto, CancellationToken ct)
    {
        if (dto is null || string.IsNullOrWhiteSpace(dto.Prompt))
        {
            return BadRequest(new { message = "Prompt is required." });
        }

        try
        {
            var generated = await _imageGeneration.GenerateAsync(
                new ImageGenerationRequest(
                    Prompt: dto.Prompt,
                    Count: dto.Count,
                    Size: dto.Size ?? "1024x1024",
                    Quality: dto.Quality,
                    Style: dto.Style),
                ct);

            var images = generated.Select(img => new
            {
                url = img.Url,
                dataUri = img.DataUri,
                revisedPrompt = img.RevisedPrompt
            });

            return Ok(new
            {
                created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                count = generated.Count,
                images
            });
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Image generation request failed.");
            return StatusCode(StatusCodes.Status502BadGateway, new
            {
                message = "Image generation is unavailable. Configure provider in AI:ImageGenerationProvider (auto | openai-compatible | local-svg)."
            });
        }
    }

    [HttpPost("messages/{messageId:guid}/feedback")]
    public async Task<IActionResult> Feedback(Guid messageId, [FromBody] FeedbackDto dto)
    {
        await _orchestrator.SubmitFeedbackAsync(
            messageId, User.GetUserId(),
            Enum.Parse<FeedbackVote>(dto.Vote),
            dto.Rating, dto.Comment, dto.CorrectedResponse);
        return NoContent();
    }

    [HttpGet("messages/{messageId:guid}")]
    public async Task<IActionResult> GetMessage(Guid messageId) =>
        Ok((await _msgRepo.GetByIdAsync(messageId)) is { } message ? ToMessageDto(message) : null);

    [HttpPost("knowledge/ingest")]
    public async Task<IActionResult> IngestKnowledge([FromBody] IngestKnowledgeDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.Title) || string.IsNullOrWhiteSpace(dto.Content))
        {
            return BadRequest(new { message = "Title and content are required." });
        }

        var userId = User.GetUserId();
        var content = dto.Content.Trim();
        var source = string.IsNullOrWhiteSpace(dto.Source) ? "ui_ingestion" : dto.Source.Trim();
        var normalizedCategory = string.IsNullOrWhiteSpace(dto.Category)
            ? (source.StartsWith("wiseravenshare_", StringComparison.OrdinalIgnoreCase) ? "wiseravenshare_data" : "document")
            : dto.Category.Trim();
        var contentHash = ComputeHash(content);
        var sourceId = ComputeHash($"{source}|{dto.Title.Trim()}|{contentHash}");
        var knowledge = new AssistantKnowledge
        {
            Title = dto.Title.Trim(),
            Content = content,
            ContentHash = contentHash,
            Source = source,
            SourceUrl = string.IsNullOrWhiteSpace(dto.SourceUrl) ? null : dto.SourceUrl.Trim(),
            SourceId = $"ingest:{sourceId}",
            Category = normalizedCategory,
            Tags = dto.Tags?.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            IsPublic = true,
            IsApproved = true,
            ApprovedBy = userId == Guid.Empty ? null : userId,
            Metadata = JsonSerializer.SerializeToDocument(new
            {
                channel = "ui.ingestion",
                sourceSystem = source.StartsWith("wiseravenshare_", StringComparison.OrdinalIgnoreCase) ? "wiseravenshare" : "manual",
                submittedBy = userId,
                submittedAtUtc = DateTime.UtcNow,
                note = dto.Note
            })
        };

        try
        {
            var chunksStored = await _embedding.EmbedAndStoreAsync(knowledge, ct);
            await _trainingCorpusMirror.MirrorAsync(knowledge, ct);
            var alreadyInKnowledgeBase = chunksStored == 0;
            return Ok(new
            {
                status = alreadyInKnowledgeBase ? "already_ingested" : "ingested",
                title = knowledge.Title,
                source = knowledge.Source,
                category = knowledge.Category,
                sourceId = knowledge.SourceId,
                contentHash = knowledge.ContentHash,
                chunksStored,
                duplicate = alreadyInKnowledgeBase
            });
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.TooManyRequests)
        {
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                message = "OpenAI quota/rate limit reached. Please retry with an active quota-enabled API key."
            });
        }
    }

    [HttpPost("knowledge/search")]
    public async Task<IActionResult> SearchKnowledge(
        [FromBody] SearchKnowledgeDto dto,
        [FromServices] IRagRetriever ragRetriever,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.Query))
        {
            return BadRequest(new { message = "Query is required." });
        }

        var topK = Math.Clamp(dto.TopK ?? 8, 1, 20);
        var minScore = Math.Clamp(dto.MinScore ?? 0.0, 0.0, 1.0);
        var hits = await ragRetriever.RetrieveAsync(dto.Query.Trim(), topK, minScore, ct);

        return Ok(hits.Select(h => new
        {
            h.Id,
            h.Title,
            h.Content,
            h.Source,
            h.SourceUrl,
            h.Score
        }));
    }

    [HttpPost("training/commence")]
    public async Task<IActionResult> CommenceTraining(
        [FromBody] CommenceTrainingDto? dto,
        [FromServices] IFeedbackLearningService feedbackLearningService,
        [FromServices] IChatterLearningService chatterLearningService,
        CancellationToken ct)
    {
        var lookbackDays = Math.Clamp(dto?.LookbackDays ?? 30, 1, 3650);
        var curateBatchSize = Math.Clamp(dto?.CurateBatchSize ?? 100, 1, 5000);

        var feedbackApplied = await feedbackLearningService.ApplyFeedbackToSamplesAsync(ct);
        await chatterLearningService.CurateAndPromoteAsync(curateBatchSize);

        var sinceUtc = DateTime.UtcNow.AddDays(-lookbackDays);
        var dataset = await feedbackLearningService.BuildFineTuneDatasetAsync(sinceUtc, ct);
        var lineCount = CountJsonlRecords(dataset);

        var outputDirectory = ResolveOutputDirectory(dto?.OutputDirectory);
        Directory.CreateDirectory(outputDirectory);
        var fileName = $"nuravencorp-llm-finetune-{DateTime.UtcNow:yyyyMMdd-HHmmss}.jsonl";
        var outputPath = Path.Combine(outputDirectory, fileName);
        await System.IO.File.WriteAllBytesAsync(outputPath, dataset, ct);

        return Ok(new
        {
            status = "training_dataset_ready",
            lookbackDays,
            curateBatchSize,
            feedbackApplied,
            records = lineCount,
            bytes = dataset.Length,
            sinceUtc = sinceUtc.ToString("O"),
            outputPath
        });
    }

    private static int CountJsonlRecords(byte[] payload)
    {
        if (payload.Length == 0)
        {
            return 0;
        }

        var content = Encoding.UTF8.GetString(payload);
        return content
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Length;
    }

    private static string ResolveOutputDirectory(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.IsPathRooted(configured)
                ? configured
                : Path.Combine(AppContext.BaseDirectory, configured);
        }

        return Path.Combine(AppContext.BaseDirectory, "App_Data", "training");
    }

    private static string ComputeHash(string value)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(value)));
    }

    private static bool IsSchemaMismatch(Exception ex)
    {
        var text = ex.ToString();
        return text.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
               && (text.Contains("user_identity_profiles", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("system_identity_records", StringComparison.OrdinalIgnoreCase)
                   || text.Contains("agency_extensions", StringComparison.OrdinalIgnoreCase));
    }

    private Guid ResolveUserId()
    {
        if (User.Identity?.IsAuthenticated == true)
        {
            return User.GetUserId();
        }

        const string guestCookieName = "gideon_guest_id";
        if (Request.Cookies.TryGetValue(guestCookieName, out var existing)
            && Guid.TryParse(existing, out var parsed)
            && parsed != Guid.Empty)
        {
            return parsed;
        }

        var guestId = Guid.NewGuid();
        Response.Cookies.Append(guestCookieName, guestId.ToString("D"), new CookieOptions
        {
            HttpOnly = true,
            IsEssential = true,
            SameSite = SameSiteMode.Lax,
            Secure = Request.IsHttps,
            Expires = DateTimeOffset.UtcNow.AddYears(1)
        });

        return guestId;
    }

    private static string? ResolveCompatText(ChatCompatRequest? dto)
    {
        if (dto is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(dto.Message))
        {
            return dto.Message;
        }

        if (!string.IsNullOrWhiteSpace(dto.Prompt))
        {
            return dto.Prompt;
        }

        if (!string.IsNullOrWhiteSpace(dto.Input))
        {
            return dto.Input;
        }

        if (!string.IsNullOrWhiteSpace(dto.Text))
        {
            return dto.Text;
        }

        return dto.Messages?
            .LastOrDefault(m => string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase))?
            .Content
            ?? dto.Messages?.LastOrDefault(m => !string.IsNullOrWhiteSpace(m.Content))?
            .Content;
    }

    private static ConversationDto ToConversationDto(AssistantConversation conversation)
        => new(
            conversation.Id,
            conversation.UserId,
            conversation.Title,
            (int)conversation.Channel,
            (int)conversation.Persona,
            conversation.IsVoiceEnabled,
            conversation.IsWebGroundingEnabled,
            conversation.IsLearningEnabled,
            conversation.VoiceId,
            conversation.SystemPromptOverride,
            conversation.MessageCount,
            conversation.TokenUsage,
            conversation.LastMessageAt,
            conversation.CreatedAt,
            conversation.UpdatedAt,
            conversation.IsDeleted,
            conversation.DeletedAt,
            conversation.Messages?
                .Where(m => !m.IsDeleted)
                .OrderBy(m => m.CreatedAt)
                .Select(ToMessageDto)
                .ToArray() ?? Array.Empty<MessageDto>());

    private static MessageDto ToMessageDto(AssistantMessage message)
        => new(
            message.Id,
            message.ConversationId,
            message.UserId,
            message.Role.ToString(),
            message.Content,
            message.AudioUrl,
            message.AudioDurationMs,
            message.Transcript,
            message.PromptTokens,
            message.CompletionTokens,
            message.LatencyMs,
            message.Citations,
            message.ToolCalls,
            message.Metadata,
            message.Status.ToString(),
            message.CreatedAt,
            message.UpdatedAt,
            message.IsDeleted,
            message.DeletedAt);

    public record CreateConversationDto(string? Title, string? Persona, string? SystemPromptOverride);
    public record SendMessageDto(string Text, bool IsVoice = false);
    public record SpeakDto(string Text, string? VoiceId);
    public record ImageGenerateDto(string Prompt, int Count = 1, string? Size = "1024x1024", string? Quality = null, string? Style = null);
    public record FeedbackDto(string Vote, int? Rating, string? Comment, string? CorrectedResponse);
    public record IngestKnowledgeDto(
        string Title,
        string Content,
        string? Source,
        string? SourceUrl,
        string? Category,
        string[]? Tags,
        string? Note);
    public record SearchKnowledgeDto(string Query, int? TopK, double? MinScore);
    public record CommenceTrainingDto(int LookbackDays = 30, int CurateBatchSize = 100, string? OutputDirectory = null);
    public record ChatCompatRequest(
        string? Message,
        string? Prompt,
        string? Input,
        string? Text,
        Guid? ConversationId,
        string? Title,
        ChatCompatMessage[]? Messages);
    public record ChatCompatMessage(string? Role, string? Content);
    public record ConversationDto(
        Guid Id,
        Guid UserId,
        string Title,
        int Channel,
        int Persona,
        bool IsVoiceEnabled,
        bool IsWebGroundingEnabled,
        bool IsLearningEnabled,
        string? VoiceId,
        string? SystemPromptOverride,
        int MessageCount,
        int TokenUsage,
        DateTime LastMessageAt,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        bool IsDeleted,
        DateTime? DeletedAt,
        MessageDto[] Messages);
    public record MessageDto(
        Guid Id,
        Guid ConversationId,
        Guid? UserId,
        string Role,
        string Content,
        string? AudioUrl,
        int? AudioDurationMs,
        string? Transcript,
        int PromptTokens,
        int CompletionTokens,
        int LatencyMs,
        JsonDocument? Citations,
        JsonDocument? ToolCalls,
        JsonDocument? Metadata,
        string Status,
        DateTime CreatedAt,
        DateTime UpdatedAt,
        bool IsDeleted,
        DateTime? DeletedAt);
}