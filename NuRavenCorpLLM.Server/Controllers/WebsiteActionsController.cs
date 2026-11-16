using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using NuRavenCorpLLM.Hubs;
using NuRavenCorpLLM.Infrastructure.Data;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Controllers;

[ApiController]
[Authorize]
[Route("api/actions")]
public sealed class WebsiteActionsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly IHubContext<NotificationHub> _notifications;

    public WebsiteActionsController(
        ApplicationDbContext db,
        IHubContext<NotificationHub> notifications)
    {
        _db = db;
        _notifications = notifications;
    }

    [HttpPost("karaoke/search_karaoke_track")]
    public async Task<IActionResult> SearchKaraokeTrack([FromBody] SearchKaraokeTrackRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        var query = (request.Query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            return BadRequest(new { message = "Query is required." });
        }

        var limit = Math.Clamp(request.Limit ?? 20, 1, 50);
        var normalized = query.ToLowerInvariant();

        var tracks = await _db.KaraokeTracks
            .AsNoTracking()
            .Where(x => !x.IsDeleted &&
                        (EF.Functions.ILike(x.Title, $"%{normalized}%") ||
                         (x.Artist != null && EF.Functions.ILike(x.Artist, $"%{normalized}%"))))
            .OrderBy(x => x.Title)
            .Take(limit)
            .Select(x => new
            {
                id = x.Id,
                source = "KaraokeTracks",
                title = x.Title,
                artist = x.Artist,
                url = x.TrackUrl
            })
            .ToListAsync(ct);

        var files = await _db.KaraokeSongFiles
            .AsNoTracking()
            .Where(x => !x.IsDeleted &&
                        (x.IsPublic || x.OwnerUserId == userId) &&
                        (EF.Functions.ILike(x.Title, $"%{normalized}%") ||
                         (x.Artist != null && EF.Functions.ILike(x.Artist, $"%{normalized}%"))))
            .OrderBy(x => x.Title)
            .Take(limit)
            .Select(x => new
            {
                id = x.Id,
                source = "KaraokeSongFiles",
                title = x.Title,
                artist = x.Artist,
                url = x.FileUrl,
                isPublic = x.IsPublic
            })
            .ToListAsync(ct);

        return Ok(new
        {
            query,
            results = tracks.Concat<object>(files).Take(limit).ToArray()
        });
    }

    [HttpPost("karaoke/add_to_queue")]
    public Task<IActionResult> AddToQueue([FromBody] KaraokeQueueRequest request, CancellationToken ct)
        => EmitUserActionAsync("karaoke.add_to_queue", request, ct);

    [HttpPost("karaoke/play_pause_track")]
    public Task<IActionResult> PlayPauseTrack([FromBody] KaraokePlayPauseRequest request, CancellationToken ct)
        => EmitUserActionAsync("karaoke.play_pause_track", request, ct);

    [HttpPost("karaoke/adjust_pitch")]
    public Task<IActionResult> AdjustPitch([FromBody] KaraokeAdjustPitchRequest request, CancellationToken ct)
        => EmitUserActionAsync("karaoke.adjust_pitch", request, ct);

    [HttpPost("podcast/start_recording")]
    public Task<IActionResult> StartRecording([FromBody] PodcastStartRecordingRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.start_recording", request, ct);

    [HttpPost("podcast/stop_recording")]
    public Task<IActionResult> StopRecording([FromBody] PodcastStopRecordingRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.stop_recording", request, ct);

    [HttpPost("podcast/insert_chapter_marker")]
    public Task<IActionResult> InsertChapterMarker([FromBody] PodcastChapterMarkerRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.insert_chapter_marker", request, ct);

    [HttpPost("podcast/play_episode")]
    public Task<IActionResult> PlayEpisode([FromBody] PodcastPlayEpisodeRequest request, CancellationToken ct)
        => EmitUserActionAsync("podcast.play_episode", request, ct);

    [HttpPost("live/toggle_live_stream")]
    public async Task<IActionResult> ToggleLiveStream([FromBody] LiveToggleRequest request, CancellationToken ct)
    {
        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        stream.IsLive = request.IsLive ?? !stream.IsLive;
        stream.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var payload = new
        {
            streamId = stream.Id,
            isLive = stream.IsLive,
            title = stream.StreamTitle
        };

        await _notifications.Clients.Group(NotificationHubGroups.GoLive(stream.Id))
            .SendAsync("liveCommand", new { command = "toggle_live_stream", payload }, ct);
        await _notifications.Clients.Group(NotificationHubGroups.LiveChat(stream.Id))
            .SendAsync("liveCommand", new { command = "toggle_live_stream", payload }, ct);

        return Ok(new { ok = true, streamId = stream.Id, stream.IsLive });
    }

    [HttpPost("live/switch_scene")]
    public async Task<IActionResult> SwitchScene([FromBody] LiveSwitchSceneRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Scene))
        {
            return BadRequest(new { message = "Scene is required." });
        }

        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        stream.Scene = request.Scene.Trim();
        stream.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _notifications.Clients.Group(NotificationHubGroups.GoLive(stream.Id))
            .SendAsync("liveCommand", new
            {
                command = "switch_scene",
                payload = new { streamId = stream.Id, scene = stream.Scene }
            }, ct);

        return Ok(new { ok = true, streamId = stream.Id, stream.Scene });
    }

    [HttpPost("live/mute_mic")]
    public async Task<IActionResult> MuteMic([FromBody] LiveMuteMicRequest request, CancellationToken ct)
    {
        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        stream.MicMuted = request.Muted;
        stream.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        await _notifications.Clients.Group(NotificationHubGroups.GoLive(stream.Id))
            .SendAsync("liveCommand", new
            {
                command = "mute_mic",
                payload = new { streamId = stream.Id, muted = stream.MicMuted }
            }, ct);

        return Ok(new { ok = true, streamId = stream.Id, muted = stream.MicMuted });
    }

    [HttpPost("live/pin_chat_message")]
    public async Task<IActionResult> PinChatMessage([FromBody] LivePinChatMessageRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new { message = "Message is required." });
        }

        var stream = await ResolveOwnedStreamAsync(request.StreamId, ct);
        if (stream is null)
        {
            return NotFound(new { message = "Live stream session not found for this user." });
        }

        await _notifications.Clients.Group(NotificationHubGroups.LiveChat(stream.Id))
            .SendAsync("liveCommand", new
            {
                command = "pin_chat_message",
                payload = new { streamId = stream.Id, message = request.Message.Trim() }
            }, ct);

        return Ok(new { ok = true, streamId = stream.Id });
    }

    private async Task<Entities.LiveStreamSession?> ResolveOwnedStreamAsync(Guid streamId, CancellationToken ct)
    {
        var userId = User.GetUserId();
        return await _db.LiveStreamSessions
            .FirstOrDefaultAsync(x => x.Id == streamId && x.OwnerUserId == userId && !x.IsDeleted, ct);
    }

    private async Task<IActionResult> EmitUserActionAsync(string action, object request, CancellationToken ct)
    {
        var userId = User.GetUserId();
        await _notifications.Clients.Group(NotificationHubGroups.UserChannel(userId))
            .SendAsync("websiteAction", new { action, payload = request, userId }, ct);

        return Ok(new { ok = true, action });
    }

    public sealed record SearchKaraokeTrackRequest(string Query, int? Limit);
    public sealed record KaraokeQueueRequest(string TrackId, string? Title, string? Artist, string? Singer);
    public sealed record KaraokePlayPauseRequest(string TrackId, bool IsPlaying);
    public sealed record KaraokeAdjustPitchRequest(string TrackId, int Semitones);
    public sealed record PodcastStartRecordingRequest(string? SessionId, string? EpisodeTitle);
    public sealed record PodcastStopRecordingRequest(string? SessionId);
    public sealed record PodcastChapterMarkerRequest(string? SessionId, string Title, string? Summary);
    public sealed record PodcastPlayEpisodeRequest(string EpisodeId);
    public sealed record LiveToggleRequest(Guid StreamId, bool? IsLive);
    public sealed record LiveSwitchSceneRequest(Guid StreamId, string Scene);
    public sealed record LiveMuteMicRequest(Guid StreamId, bool Muted);
    public sealed record LivePinChatMessageRequest(Guid StreamId, string Message);
}
