using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace NeurocentricAI.Api.Routing;

public sealed class RoutingChatClient(
    IModelRouter router,
    IChatClient general,
    IChatClient code) : IChatClient
{
    private IChatClient Pick(IEnumerable<ChatMessage> messages)
        => router.Route(messages) == ModelTarget.Code ? code : general;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => Pick(messages).GetResponseAsync(messages, options, cancellationToken);

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var update in Pick(messages).GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => general.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        general.Dispose();
        code.Dispose();
    }
}
