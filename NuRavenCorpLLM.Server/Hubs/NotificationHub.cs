using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NuRavenCorpLLM.Infrastructure.Security;

namespace NuRavenCorpLLM.Hubs;

public static class NotificationHubGroups
{
    public static string UserChannel(Guid userId) => $"user-actions:{userId:D}";
    public static string GoLive(Guid streamId) => $"go-live:{streamId:D}";
    public static string LiveChat(Guid streamId) => $"live-chat:{streamId:D}";
}

[Authorize]
public sealed class NotificationHub : Hub
{
    public Task JoinUserChannel()
    {
        var userId = Context.User?.GetUserId() ?? Guid.Empty;
        if (userId == Guid.Empty)
        {
            return Task.CompletedTask;
        }

        return Groups.AddToGroupAsync(Context.ConnectionId, NotificationHubGroups.UserChannel(userId));
    }

    public Task JoinGoLive(Guid streamId)
        => Groups.AddToGroupAsync(Context.ConnectionId, NotificationHubGroups.GoLive(streamId));

    public Task JoinLiveChat(Guid streamId)
        => Groups.AddToGroupAsync(Context.ConnectionId, NotificationHubGroups.LiveChat(streamId));
}
