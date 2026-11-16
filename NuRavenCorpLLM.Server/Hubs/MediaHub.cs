using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace NuRavenCorpLLM.Hubs;

[Authorize]
public sealed class MediaHub : Hub
{
    public Task ConfirmAction(string actionId, bool approved)
        => Clients.All.SendAsync("ActionConfirmed", new
        {
            actionId,
            approved
        });
}
