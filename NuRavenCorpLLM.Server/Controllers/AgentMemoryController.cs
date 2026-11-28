using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Application.Services.Assistant;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Infrastructure.Security;
using Microsoft.AspNetCore.SignalR;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Authorize]
[Route("api/memories")]
public sealed class AgentMemoryController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IEmbeddingService _embedding;
    private readonly IHubContext<AgentHub, IAgentClient> _hubContext;

    public AgentMemoryController(
        ApplicationDbContext db,
        IEmbeddingService embedding,
        IHubContext<AgentHub, IAgentClient> hubContext)
    {
        _db = db;
        _embedding = embedding;
        _hubContext = hubContext;
    }

    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] string? agentId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var query = _db.AgentUserMemories.Where(x => x.UserId == userId);
        if (!string.IsNullOrWhiteSpace(agentId))
        {
            query = query.Where(x => x.AgentId == null || x.AgentId == agentId);
        }

        var items = await query
            .OrderByDescending(x => x.UpdatedAt)
            .Select(x => new
            {
                x.Id,
                x.AgentId,
                x.Fact,
                x.Category,
                x.IsPinned,
                x.AccessCount,
                x.UpdatedAt
            })
            .ToListAsync(ct);
        return Ok(items);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateMemoryRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Fact))
        {
            return BadRequest(new { message = "Fact is required." });
        }

        var userId = User.GetUserId();
        var normalizedFact = req.Fact.Trim();
        var vector = await _embedding.EmbedAsync(normalizedFact, ct);
        var entity = new AgentUserMemory
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            AgentId = req.IsGlobal ? null : req.AgentId,
            Fact = normalizedFact,
            Category = string.IsNullOrWhiteSpace(req.Category) ? "project" : req.Category.Trim(),
            Embedding = vector,
            IsPinned = req.IsPinned,
            UpdatedAt = DateTime.UtcNow,
            LastAccessedAt = DateTime.UtcNow,
            AccessCount = 1
        };

        _db.AgentUserMemories.Add(entity);
        await _db.SaveChangesAsync(ct);
        await _hubContext.Clients.User(userId.ToString("D")).MemoriesUpdated(Guid.Empty, entity.AgentId);
        return Created($"/api/memories/{entity.Id}", new
        {
            entity.Id,
            entity.AgentId,
            entity.Fact,
            entity.Category,
            entity.IsPinned,
            entity.UpdatedAt
        });
    }

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] UpdateMemoryRequest req, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var memory = await _db.AgentUserMemories.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (memory is null)
        {
            return NotFound();
        }

        memory.Fact = req.Fact.Trim();
        memory.Category = req.Category;
        memory.Embedding = await _embedding.EmbedAsync(memory.Fact, ct);
        memory.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        await _hubContext.Clients.User(userId.ToString("D")).MemoriesUpdated(Guid.Empty, memory.AgentId);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var deleted = await _db.AgentUserMemories
            .Where(x => x.Id == id && x.UserId == userId)
            .ExecuteDeleteAsync(ct);
        if (deleted == 0)
        {
            return NotFound();
        }

        await _hubContext.Clients.User(userId.ToString("D")).MemoriesUpdated(Guid.Empty, null);
        return NoContent();
    }

    [HttpPatch("{id:guid}/pin")]
    public async Task<IActionResult> TogglePin(Guid id, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var memory = await _db.AgentUserMemories.FirstOrDefaultAsync(x => x.Id == id && x.UserId == userId, ct);
        if (memory is null)
        {
            return NotFound();
        }

        memory.IsPinned = !memory.IsPinned;
        memory.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return Ok(new { memory.Id, memory.IsPinned });
    }

    [HttpGet("export")]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        var userId = User.GetUserId();
        var memories = await _db.AgentUserMemories
            .Where(x => x.UserId == userId)
            .OrderByDescending(x => x.UpdatedAt)
            .Select(x => new ExportedMemoryDto(x.AgentId, x.Fact, x.Category, x.IsPinned, x.UpdatedAt))
            .ToListAsync(ct);
        return Ok(new MemoryBackupPayload(DateTime.UtcNow, memories));
    }

    [HttpPost("import")]
    public async Task<IActionResult> Import([FromBody] MemoryBackupPayload payload, CancellationToken ct)
    {
        if (payload.Memories is not { Count: > 0 })
        {
            return BadRequest("No memories supplied.");
        }

        var userId = User.GetUserId();
        var imported = 0;
        foreach (var item in payload.Memories)
        {
            if (string.IsNullOrWhiteSpace(item.Fact))
            {
                continue;
            }

            var normalized = item.Fact.Trim();
            var exists = await _db.AgentUserMemories.AnyAsync(x =>
                x.UserId == userId &&
                x.AgentId == item.AgentId &&
                x.Fact.ToLower() == normalized.ToLower(), ct);
            if (exists)
            {
                continue;
            }

            _db.AgentUserMemories.Add(new AgentUserMemory
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                AgentId = item.AgentId,
                Fact = normalized,
                Category = string.IsNullOrWhiteSpace(item.Category) ? "general" : item.Category.Trim(),
                IsPinned = item.IsPinned,
                Embedding = await _embedding.EmbedAsync(normalized, ct),
                UpdatedAt = item.UpdatedAt == default ? DateTime.UtcNow : item.UpdatedAt,
                LastAccessedAt = DateTime.UtcNow,
                AccessCount = 1
            });
            imported++;
        }

        await _db.SaveChangesAsync(ct);
        await _hubContext.Clients.User(userId.ToString("D")).MemoriesUpdated(Guid.Empty, null);
        return Ok(new { imported, skippedDuplicates = payload.Memories.Count - imported });
    }
}

[ApiController]
[Authorize]
[Route("api/sessions")]
public sealed class AgentSessionController : ControllerBase
{
    private readonly ApplicationDbContext _db;

    public AgentSessionController(ApplicationDbContext db)
    {
        _db = db;
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? agentId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var query = _db.AgentChatSessions.Where(x => x.UserId == userId);
        if (!string.IsNullOrWhiteSpace(agentId))
        {
            query = query.Where(x => x.AgentId == agentId);
        }

        var list = await query
            .OrderByDescending(x => x.UpdatedAt)
            .Take(40)
            .Select(x => new { x.SessionId, x.Title, x.UpdatedAt })
            .ToListAsync(ct);
        return Ok(list);
    }

    [HttpGet("{sessionId:guid}/messages")]
    public async Task<IActionResult> Messages(Guid sessionId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var messages = await _db.AgentChatMessages
            .Where(x => x.UserId == userId && x.SessionId == sessionId)
            .OrderBy(x => x.CreatedAt)
            .Select(x => new { x.Id, x.Role, x.Content, x.CreatedAt })
            .ToListAsync(ct);
        return Ok(messages);
    }

    [HttpDelete("{sessionId:guid}")]
    public async Task<IActionResult> Delete(Guid sessionId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var removedSession = await _db.AgentChatSessions
            .Where(x => x.SessionId == sessionId && x.UserId == userId)
            .ExecuteDeleteAsync(ct);
        if (removedSession == 0)
        {
            return NotFound();
        }

        await _db.AgentChatMessages.Where(x => x.UserId == userId && x.SessionId == sessionId).ExecuteDeleteAsync(ct);
        await _db.AgentSessionSummaries.Where(x => x.SessionId == sessionId).ExecuteDeleteAsync(ct);
        return NoContent();
    }
}

[ApiController]
[Authorize]
[Route("api/knowledge")]
public sealed class AgentKnowledgeController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IEmbeddingService _embedding;

    public AgentKnowledgeController(ApplicationDbContext db, IEmbeddingService embedding)
    {
        _db = db;
        _embedding = embedding;
    }

    [HttpPost("upload")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> Upload([FromForm] IFormFile file, [FromQuery] string? agentId, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
        {
            return BadRequest("Empty file.");
        }

        var userId = User.GetUserId();
        var text = await ReadFileTextAsync(file, ct);
        if (string.IsNullOrWhiteSpace(text))
        {
            return BadRequest("No text content extracted from file.");
        }

        var normalizedAgentId = string.IsNullOrWhiteSpace(agentId) ? null : agentId.Trim();
        await _db.AgentKnowledgeChunks
            .Where(x => x.UserId == userId && x.AgentId == normalizedAgentId && x.FileName == file.FileName)
            .ExecuteDeleteAsync(ct);

        var chunks = ChunkText(text);
        for (var i = 0; i < chunks.Count; i++)
        {
            _db.AgentKnowledgeChunks.Add(new AgentKnowledgeChunk
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                AgentId = normalizedAgentId,
                FileName = file.FileName,
                ChunkIndex = i,
                Content = chunks[i],
                Embedding = await _embedding.EmbedAsync(chunks[i], ct),
                UploadedAt = DateTime.UtcNow
            });
        }

        await _db.SaveChangesAsync(ct);
        return Ok(new { fileName = file.FileName, indexedChunks = chunks.Count });
    }

    [HttpGet]
    public async Task<IActionResult> List([FromQuery] string? agentId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var query = _db.AgentKnowledgeChunks.Where(x => x.UserId == userId);
        if (!string.IsNullOrWhiteSpace(agentId))
        {
            query = query.Where(x => x.AgentId == null || x.AgentId == agentId);
        }

        var items = await query
            .GroupBy(x => new { x.FileName, x.AgentId })
            .Select(g => new
            {
                g.Key.FileName,
                g.Key.AgentId,
                ChunkCount = g.Count(),
                UploadedAt = g.Max(x => x.UploadedAt)
            })
            .OrderByDescending(x => x.UploadedAt)
            .ToListAsync(ct);
        return Ok(items);
    }

    [HttpDelete("{fileName}")]
    public async Task<IActionResult> Delete(string fileName, [FromQuery] string? agentId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var normalizedAgentId = string.IsNullOrWhiteSpace(agentId) ? null : agentId.Trim();
        var deleted = await _db.AgentKnowledgeChunks
            .Where(x => x.UserId == userId && x.AgentId == normalizedAgentId && x.FileName == fileName)
            .ExecuteDeleteAsync(ct);
        return deleted > 0 ? NoContent() : NotFound();
    }

    private static async Task<string> ReadFileTextAsync(IFormFile file, CancellationToken ct)
    {
        await using var stream = file.OpenReadStream();
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(ct);
    }

    private static List<string> ChunkText(string text, int maxChars = 1600, int overlapChars = 200)
    {
        var chunks = new List<string>();
        var start = 0;
        while (start < text.Length)
        {
            var len = Math.Min(maxChars, text.Length - start);
            var chunk = text.Substring(start, len).Trim();
            if (!string.IsNullOrWhiteSpace(chunk))
            {
                chunks.Add(chunk);
            }

            if (start + len >= text.Length)
            {
                break;
            }

            start += (maxChars - overlapChars);
        }

        return chunks;
    }
}

public sealed record CreateMemoryRequest(string Fact, string Category, string? AgentId, bool IsGlobal, bool IsPinned = false);
public sealed record UpdateMemoryRequest(string Fact, string Category);
public sealed record ExportedMemoryDto(string? AgentId, string Fact, string Category, bool IsPinned, DateTime UpdatedAt);
public sealed record MemoryBackupPayload(DateTime ExportedAt, List<ExportedMemoryDto> Memories);
