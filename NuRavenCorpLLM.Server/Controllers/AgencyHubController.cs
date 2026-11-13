using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Entities;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Route("api/agency/hub")]
[Authorize]
public class AgencyHubController : ControllerBase
{
    private const string CreatorPrimaryNameKey = "creator.primary_name";
    private const string CreatorRoleKey = "creator.role";
    private const string WiseravenshareKey = "wiseravenshare";

    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _configuration;
    private readonly IHubContext<AgencyHub> _agencyHub;

    public AgencyHubController(
        ApplicationDbContext db,
        IConfiguration configuration,
        IHubContext<AgencyHub> agencyHub)
    {
        _db = db;
        _configuration = configuration;
        _agencyHub = agencyHub;
    }

    [HttpGet("state")]
    public async Task<IActionResult> GetState(CancellationToken ct)
    {
        await EnsureAgencyDefaultsAsync(ct);

        var creatorName = await ResolveSystemIdentityAsync(CreatorPrimaryNameKey, "Arnold Spence", ct);
        var creatorRole = await ResolveSystemIdentityAsync(CreatorRoleKey, "Creator", ct);
        var extensions = await _db.AgencyExtensions
            .AsNoTracking()
            .OrderByDescending(x => x.IsEnabled)
            .ThenBy(x => x.Key)
            .ToListAsync(ct);

        return Ok(new
        {
            creator = new { name = creatorName, role = creatorRole },
            protocols = new
            {
                nameResolutionOrder = new[]
                {
                    "system.creator",
                    "explicit.user.preference",
                    "stored.user.identity_profile",
                    "user.display_name"
                },
                agencyMode = "independent-hub-with-extension-connectors"
            },
            extensions = extensions.Select(ToExtensionDto)
        });
    }

    [HttpGet("extensions")]
    public async Task<IActionResult> GetExtensions(CancellationToken ct)
    {
        await EnsureAgencyDefaultsAsync(ct);
        var extensions = await _db.AgencyExtensions
            .AsNoTracking()
            .OrderBy(x => x.Key)
            .ToListAsync(ct);
        return Ok(extensions.Select(ToExtensionDto));
    }

    [HttpPut("extensions/wiseravenshare")]
    public async Task<IActionResult> UpsertWiseravenshare([FromBody] UpsertExtensionDto dto, CancellationToken ct)
    {
        await EnsureAgencyDefaultsAsync(ct);
        var entity = await _db.AgencyExtensions.FirstAsync(x => x.Key == WiseravenshareKey, ct);

        entity.IsEnabled = dto.IsEnabled;
        entity.BaseUrl = NormalizeUrl(dto.BaseUrl);
        entity.RouterPath = string.IsNullOrWhiteSpace(dto.RouterPath) ? "/agent/router/execute" : dto.RouterPath.Trim();
        entity.SchemaPath = string.IsNullOrWhiteSpace(dto.SchemaPath) ? "/agent/router/schemas" : dto.SchemaPath.Trim();
        entity.MetadataJson = string.IsNullOrWhiteSpace(dto.MetadataJson) ? null : dto.MetadataJson.Trim();
        entity.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);
        await _agencyHub.Clients.Group(AgencyHubGroups.Agency).SendAsync("extensionUpdated", ToExtensionDto(entity), ct);
        return Ok(ToExtensionDto(entity));
    }

    [HttpPost("extensions/{key}/heartbeat")]
    public async Task<IActionResult> MarkExtensionHealthy(string key, CancellationToken ct)
    {
        var normalizedKey = key.Trim().ToLowerInvariant();
        var extension = await _db.AgencyExtensions.FirstOrDefaultAsync(x => x.Key == normalizedKey, ct);
        if (extension is null)
        {
            return NotFound(new { message = "Extension not found." });
        }

        extension.LastHealthyAt = DateTime.UtcNow;
        extension.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _agencyHub.Clients.Group(AgencyHubGroups.Agency).SendAsync("extensionUpdated", ToExtensionDto(extension), ct);
        return Ok(ToExtensionDto(extension));
    }

    [HttpGet("users/me/identity")]
    public Task<IActionResult> GetMyIdentity(CancellationToken ct) => GetIdentity(User.GetUserId(), ct);

    [HttpPut("users/me/identity")]
    public Task<IActionResult> UpsertMyIdentity([FromBody] UpsertIdentityDto dto, CancellationToken ct)
        => UpsertIdentity(User.GetUserId(), dto, ct);

    [HttpGet("users/{userId:guid}/identity")]
    public async Task<IActionResult> GetIdentity(Guid userId, CancellationToken ct)
    {
        if (userId == Guid.Empty)
        {
            return BadRequest(new { message = "Invalid user ID." });
        }

        var profile = await _db.UserIdentityProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct);
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, ct);
        var resolved = ResolvePreferredName(profile, user);

        return Ok(new
        {
            userId,
            preferredName = profile?.PreferredName,
            legalName = profile?.LegalName,
            alias = profile?.Alias,
            notes = profile?.Notes,
            usePreferredName = profile?.UsePreferredName ?? true,
            displayName = user?.DisplayName,
            resolvedName = resolved.name,
            resolvedSource = resolved.source
        });
    }

    [HttpPut("users/{userId:guid}/identity")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> UpsertIdentity(Guid userId, [FromBody] UpsertIdentityDto dto, CancellationToken ct)
    {
        if (userId == Guid.Empty)
        {
            return BadRequest(new { message = "Invalid user ID." });
        }

        var profile = await _db.UserIdentityProfiles.FirstOrDefaultAsync(x => x.UserId == userId, ct);
        if (profile is null)
        {
            profile = new UserIdentityProfile
            {
                UserId = userId
            };
            _db.UserIdentityProfiles.Add(profile);
        }

        profile.PreferredName = NormalizeOptional(dto.PreferredName);
        profile.LegalName = NormalizeOptional(dto.LegalName);
        profile.Alias = NormalizeOptional(dto.Alias);
        profile.Notes = NormalizeOptional(dto.Notes);
        profile.UsePreferredName = dto.UsePreferredName;
        profile.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        await _agencyHub.Clients.Group(AgencyHubGroups.UserIdentity(userId))
            .SendAsync("identityUpdated", new
            {
                userId,
                preferredName = profile.PreferredName,
                usePreferredName = profile.UsePreferredName
            }, ct);

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, ct);
        var resolved = ResolvePreferredName(profile, user);
        return Ok(new
        {
            userId,
            preferredName = profile.PreferredName,
            legalName = profile.LegalName,
            alias = profile.Alias,
            notes = profile.Notes,
            usePreferredName = profile.UsePreferredName,
            resolvedName = resolved.name,
            resolvedSource = resolved.source
        });
    }

    [HttpGet("users/{userId:guid}/resolve-name")]
    public async Task<IActionResult> ResolveName(Guid userId, [FromQuery] string? explicitPreferredName, CancellationToken ct)
    {
        var creatorName = await ResolveSystemIdentityAsync(CreatorPrimaryNameKey, "Arnold Spence", ct);
        if (!string.IsNullOrWhiteSpace(explicitPreferredName))
        {
            return Ok(new { creator = creatorName, resolvedName = explicitPreferredName.Trim(), source = "explicit.user.preference" });
        }

        var profile = await _db.UserIdentityProfiles.AsNoTracking().FirstOrDefaultAsync(x => x.UserId == userId, ct);
        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == userId, ct);
        var resolved = ResolvePreferredName(profile, user);

        return Ok(new
        {
            creator = creatorName,
            resolvedName = resolved.name,
            source = resolved.source
        });
    }

    private async Task EnsureAgencyDefaultsAsync(CancellationToken ct)
    {
        var creatorName = await _db.SystemIdentityRecords.FirstOrDefaultAsync(x => x.Key == CreatorPrimaryNameKey, ct);
        if (creatorName is null)
        {
            _db.SystemIdentityRecords.Add(new SystemIdentityRecord
            {
                Key = CreatorPrimaryNameKey,
                Value = "Arnold Spence",
                Description = "Primary creator identity used at highest-priority memory resolution.",
                IsLocked = true
            });
        }

        var creatorRole = await _db.SystemIdentityRecords.FirstOrDefaultAsync(x => x.Key == CreatorRoleKey, ct);
        if (creatorRole is null)
        {
            _db.SystemIdentityRecords.Add(new SystemIdentityRecord
            {
                Key = CreatorRoleKey,
                Value = "Creator",
                Description = "Role label for creator identity.",
                IsLocked = true
            });
        }

        var wiseravenshare = await _db.AgencyExtensions.FirstOrDefaultAsync(x => x.Key == WiseravenshareKey, ct);
        if (wiseravenshare is null)
        {
            var configuredUrl = NormalizeUrl(_configuration["AgencyExtensions:Wiseravenshare:BaseUrl"])
                ?? "https://wiseravenshare.com";
            _db.AgencyExtensions.Add(new AgencyExtension
            {
                Key = WiseravenshareKey,
                DisplayName = "Wiseravenshare",
                BaseUrl = configuredUrl,
                RouterPath = "/agent/router/execute",
                SchemaPath = "/agent/router/schemas",
                IsEnabled = true,
                IsAgencyExtension = true
            });
        }

        if (_db.ChangeTracker.HasChanges())
        {
            await _db.SaveChangesAsync(ct);
        }
    }

    private async Task<string> ResolveSystemIdentityAsync(string key, string fallbackValue, CancellationToken ct)
    {
        var record = await _db.SystemIdentityRecords.AsNoTracking().FirstOrDefaultAsync(x => x.Key == key, ct);
        return string.IsNullOrWhiteSpace(record?.Value) ? fallbackValue : record.Value;
    }

    private static object ToExtensionDto(AgencyExtension entity) => new
    {
        entity.Key,
        entity.DisplayName,
        entity.BaseUrl,
        entity.RouterPath,
        entity.SchemaPath,
        entity.IsEnabled,
        entity.IsAgencyExtension,
        entity.LastHealthyAt,
        entity.MetadataJson
    };

    private static string? NormalizeUrl(string? value)
    {
        var normalized = NormalizeOptional(value);
        return normalized?.TrimEnd('/');
    }

    private static string? NormalizeOptional(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    private static (string name, string source) ResolvePreferredName(UserIdentityProfile? profile, User? user)
    {
        if (profile is { UsePreferredName: true } && !string.IsNullOrWhiteSpace(profile.PreferredName))
        {
            return (profile.PreferredName.Trim(), "stored.user.identity_profile");
        }

        if (!string.IsNullOrWhiteSpace(user?.DisplayName))
        {
            return (user.DisplayName.Trim(), "user.display_name");
        }

        return ("there", "fallback.default");
    }

    public sealed record UpsertIdentityDto(
        string? PreferredName,
        string? LegalName,
        string? Alias,
        string? Notes,
        bool UsePreferredName = true);

    public sealed record UpsertExtensionDto(
        bool IsEnabled,
        string? BaseUrl,
        string? RouterPath,
        string? SchemaPath,
        string? MetadataJson);
}
