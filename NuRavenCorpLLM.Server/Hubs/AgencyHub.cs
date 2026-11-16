using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Hubs;

public static class AgencyHubGroups
{
    public const string Agency = "agency";

    public static string UserIdentity(Guid userId) => $"agency-user-identity:{userId:D}";
}

[Authorize]
public class AgencyHub : Hub
{
    public Task JoinAgency() => Groups.AddToGroupAsync(Context.ConnectionId, AgencyHubGroups.Agency);

    public Task LeaveAgency() => Groups.RemoveFromGroupAsync(Context.ConnectionId, AgencyHubGroups.Agency);

    public Task JoinMyIdentity()
    {
        var userId = Context.User?.GetUserId() ?? Guid.Empty;
        if (userId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return Groups.AddToGroupAsync(Context.ConnectionId, AgencyHubGroups.UserIdentity(userId));
    }
}
