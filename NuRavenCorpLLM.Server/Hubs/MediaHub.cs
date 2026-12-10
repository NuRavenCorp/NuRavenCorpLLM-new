using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace NuRavenCorpLLM.Hubs;

/// <summary>
/// Handles real-time media commands: karaoke, podcast, live stream, and
/// confirmation round-trips used by WiseRavenAiController.
/// Mapped to /hubs/media.
/// </summary>
[Authorize]
public class MediaHub : Hub
{
    private readonly ILogger<MediaHub> _logger;

    public MediaHub(ILogger<MediaHub> logger)
    {
        _logger = logger;
    }

    /// <summary>Dispatch a karaoke command to all group members.</summary>
    public async Task SendKaraokeCommand(string action, string? trackId = null)
    {
        _logger.LogInformation("KaraokeCommand {Action} track={TrackId}", action, trackId);
        await Clients.Group(Context.ConnectionId)
            .SendAsync("KaraokeCommand", new { action, trackId });
    }

    /// <summary>Dispatch a podcast command to the caller.</summary>
    public async Task SendPodcastCommand(string action, string? episodeId = null)
    {
        _logger.LogInformation("PodcastCommand {Action} episode={EpisodeId}", action, episodeId);
        await Clients.Caller.SendAsync("PodcastCommand", new { action, episodeId });
    }

    /// <summary>Dispatch a live-stream command to the caller.</summary>
    public async Task SendLiveCommand(string action, string? streamId = null)
    {
        _logger.LogInformation("LiveCommand {Action} stream={StreamId}", action, streamId);
        await Clients.Caller.SendAsync("LiveCommand", new { action, streamId });
    }

    /// <summary>Ask the client to confirm a pending action before executing it.</summary>
    public async Task RequestConfirmation(string actionId, string message, string feature)
    {
        await Clients.Caller.SendAsync("RequestConfirmation", new
        {
            ActionId = actionId,
            Message = message,
            Feature = feature
        });
    }

    /// <summary>Client confirms or cancels a pending action.</summary>
    public async Task ConfirmAction(string actionId, bool approved)
    {
        _logger.LogInformation("ActionId={ActionId} approved={Approved}", actionId, approved);
        await Clients.Caller.SendAsync("ActionConfirmed", new { actionId, approved });
    }
}
