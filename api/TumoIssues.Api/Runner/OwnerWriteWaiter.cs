using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>
/// Lets a caller wait a short time for the runner to settle one write. The runner calls <see cref="Settled"/> when a
/// row becomes done, unchanged, failed or waiting. Only waiters in this process hear it, so a caller reads the row
/// itself after the wait.
/// </summary>
public sealed class OwnerWriteWaiter(TimeProvider time)
{
    private readonly Dictionary<long, List<TaskCompletionSource<OwnerWriteStatus>>> _waiters = [];

    /// <summary>
    /// Waits for the write to settle and returns its status, or null when <paramref name="timeout"/> runs out first.
    /// The wait is registered before the first await, so a write settled right after the call is not missed.
    /// </summary>
    public async Task<OwnerWriteStatus?> WaitAsync(long writeId, TimeSpan timeout, CancellationToken ct)
    {
        var settled = new TaskCompletionSource<OwnerWriteStatus>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_waiters)
        {
            if (!_waiters.TryGetValue(writeId, out var list))
                _waiters[writeId] = list = [];
            list.Add(settled);
        }
        try
        {
            return await settled.Task.WaitAsync(timeout, time, ct);
        }
        catch (TimeoutException)
        {
            return null;
        }
        finally
        {
            lock (_waiters)
            {
                if (_waiters.TryGetValue(writeId, out var list) && list.Remove(settled) && list.Count == 0)
                    _waiters.Remove(writeId);
            }
        }
    }

    public void Settled(long writeId, OwnerWriteStatus status)
    {
        List<TaskCompletionSource<OwnerWriteStatus>>? list;
        lock (_waiters)
        {
            if (!_waiters.Remove(writeId, out list))
                return;
        }
        foreach (var waiter in list)
            waiter.TrySetResult(status);
    }
}
