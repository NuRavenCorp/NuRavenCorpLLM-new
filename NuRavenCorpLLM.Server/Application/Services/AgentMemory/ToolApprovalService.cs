using System.Collections.Concurrent;

namespace NuRavenCorpLLM.Application.Services.AgentMemory;

public sealed class ToolApprovalService
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource<bool>> _pending = new();

    public Task<bool> WaitForApprovalAsync(Guid approvalId, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[approvalId] = tcs;

        ct.Register(() =>
        {
            if (_pending.TryRemove(approvalId, out var cancelled))
            {
                cancelled.TrySetCanceled(ct);
            }
        });

        return tcs.Task;
    }

    public bool Resolve(Guid approvalId, bool approved)
    {
        if (_pending.TryRemove(approvalId, out var tcs))
        {
            return tcs.TrySetResult(approved);
        }

        return false;
    }
}
