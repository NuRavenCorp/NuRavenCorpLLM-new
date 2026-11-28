using System.Threading.Channels;

namespace NuRavenCorpLLM.Application.Services.AgentMemory;

public record MemoryWorkItem(
    Guid UserId,
    string AgentId,
    Guid SessionId,
    string UserMessage,
    string AssistantReply);

public interface IMemoryWorkQueue
{
    ValueTask EnqueueAsync(MemoryWorkItem item, CancellationToken ct = default);
    ValueTask<MemoryWorkItem> DequeueAsync(CancellationToken ct);
}

public sealed class MemoryWorkQueue : IMemoryWorkQueue
{
    private readonly Channel<MemoryWorkItem> _channel = Channel.CreateBounded<MemoryWorkItem>(
        new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.Wait });

    public ValueTask EnqueueAsync(MemoryWorkItem item, CancellationToken ct = default)
        => _channel.Writer.WriteAsync(item, ct);

    public ValueTask<MemoryWorkItem> DequeueAsync(CancellationToken ct)
        => _channel.Reader.ReadAsync(ct);
}
