using System.Threading.Channels;

namespace NeurocentricAI.Api.Ingestion;

public sealed record IngestionJob(Guid DocumentId);

public sealed class IngestionQueue
{
    private readonly Channel<IngestionJob> _channel =
        Channel.CreateBounded<IngestionJob>(new BoundedChannelOptions(1000)
        {
            FullMode = BoundedChannelFullMode.Wait
        });

    public ValueTask EnqueueAsync(IngestionJob job, CancellationToken ct)
        => _channel.Writer.WriteAsync(job, ct);

    public IAsyncEnumerable<IngestionJob> ReadAllAsync(CancellationToken ct)
        => _channel.Reader.ReadAllAsync(ct);
}
