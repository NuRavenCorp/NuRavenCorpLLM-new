// Hubs/MediaAgentHub.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Application.Services.MediaAgent;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Hubs;

[Authorize]
public class MediaAgentHub : Hub
{
    private readonly IMediaAgentService _agent;
    private readonly ILogger<MediaAgentHub> _logger;

    public MediaAgentHub(IMediaAgentService agent, ILogger<MediaAgentHub> logger)
    {
        _agent = agent;
        _logger = logger;
    }

    public static string SessionGroup(string sessionId) => $"media-agent:{sessionId}";

    // Client calls this to subscribe to real-time events for a session.
    public async Task JoinSession(string sessionId)
    {
        var session = _agent.GetSession(sessionId);
        if (session is null)
        {
            await Clients.Caller.SendAsync("error", new { message = "Session not found." });
            return;
        }

        // Only the owning user (or Admin) may subscribe.
        var requestingUserId = Context.User!.GetUserId();
        if (session.UserId != requestingUserId && !Context.User.IsInRole("Admin"))
        {
            await Clients.Caller.SendAsync("error", new { message = "Unauthorized." });
            return;
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, SessionGroup(sessionId));
        await Clients.Caller.SendAsync("joined", new
        {
            sessionId = session.Id,
            platform  = session.Platform.ToString(),
            turnCount = session.TurnCount
        });
    }

    public async Task LeaveSession(string sessionId)
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, SessionGroup(sessionId));
    }

    // Real-time input directly through SignalR (alternative to REST endpoint).
    public async Task SendInput(string sessionId, string input)
    {
        var session = _agent.GetSession(sessionId);
        if (session is null)
        {
            await Clients.Caller.SendAsync("error", new { message = "Session not found." });
            return;
        }

        var requestingUserId = Context.User!.GetUserId();
        if (session.UserId != requestingUserId && !Context.User.IsInRole("Admin"))
        {
            await Clients.Caller.SendAsync("error", new { message = "Unauthorized." });
            return;
        }

        try
        {
            var result = await _agent.RunTurnAsync(sessionId, input);
            await Clients.Group(SessionGroup(sessionId)).SendAsync("agentTurn", new
            {
                sessionId   = result.SessionId,
                text        = result.AssistantText,
                toolResults = result.ToolResults.Select(t => new
                {
                    tool    = t.ToolName,
                    success = t.Success,
                    result  = t.ResultJson,
                    error   = t.ErrorMessage
                }),
                turnCount = result.TurnCount,
                hasError  = result.HasError
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MediaAgentHub.SendInput failed for session {SessionId}", sessionId);
            await Clients.Caller.SendAsync("error", new { message = "Agent turn failed. Please retry." });
        }
    }
}
