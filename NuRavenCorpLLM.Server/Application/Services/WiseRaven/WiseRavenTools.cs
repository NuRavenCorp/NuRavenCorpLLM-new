using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Hubs;

namespace NuRavenCorpLLM.Application.Services.WiseRaven;

public sealed class WiseRavenTools
{
    private static readonly HashSet<string> HighRiskPodcastActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "STOP"
    };

    private static readonly HashSet<string> HighRiskLiveActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "END_LIVE"
    };

    private readonly IHubContext<MediaHub> _hub;

    public WiseRavenTools(IHubContext<MediaHub> hub)
    {
        _hub = hub;
    }

    public async Task<string> QueueKaraokeSongAsync(string query, CancellationToken ct = default)
    {
        await _hub.Clients.All.SendAsync("KaraokeCommand", new
        {
            Action = "QUEUE",
            Query = query
        }, ct);

        return $"Queued karaoke track matching '{query}'.";
    }

    public async Task<string> ControlPodcastAsync(string action, string? title = null, CancellationToken ct = default)
    {
        var normalizedAction = NormalizeAction(action);
        if (HighRiskPodcastActions.Contains(normalizedAction))
        {
            var actionId = Guid.NewGuid().ToString("N");
            await _hub.Clients.All.SendAsync("RequestConfirmation", new
            {
                ActionId = actionId,
                Feature = "Podcast",
                Action = normalizedAction,
                Message = "Stop and save the current podcast recording?"
            }, ct);

            return "Confirmation prompt sent to screen before stopping podcast.";
        }

        await _hub.Clients.All.SendAsync("PodcastCommand", new
        {
            Action = normalizedAction,
            Title = title
        }, ct);

        return $"Executed podcast action: {normalizedAction}.";
    }

    public async Task<string> ControlLiveStreamAsync(string action, string? value = null, CancellationToken ct = default)
    {
        var normalizedAction = NormalizeAction(action);
        if (HighRiskLiveActions.Contains(normalizedAction))
        {
            var actionId = Guid.NewGuid().ToString("N");
            await _hub.Clients.All.SendAsync("RequestConfirmation", new
            {
                ActionId = actionId,
                Feature = "Live",
                Action = normalizedAction,
                Message = "Are you sure you want to end the live broadcast?"
            }, ct);

            return "Confirmation prompt sent to screen before ending live stream.";
        }

        await _hub.Clients.All.SendAsync("LiveCommand", new
        {
            Action = normalizedAction,
            Value = value
        }, ct);

        return $"Executed live stream action: {normalizedAction}.";
    }

    private static string NormalizeAction(string action)
        => string.IsNullOrWhiteSpace(action)
            ? string.Empty
            : action.Trim().ToUpperInvariant();
}
