using Microsoft.Extensions.Options;

namespace TumoIssues.Api.Sync;

/// <summary>
/// Runs the catch-up sync once at start and then every <see cref="SyncOptions.Interval"/>, or later when GitHub's rate
/// limit asks for it. Between runs it syncs each repository put in the <see cref="SyncQueue"/> right away, and starts
/// the next run at once when the queue holds a request for a full run.
/// </summary>
public sealed partial class CatchUpService(
    CatchUpSync sync,
    SyncQueue queue,
    TimeProvider time,
    IOptionsMonitor<SyncOptions> options,
    ILogger<CatchUpService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            await GuardAsync(sync.RunAsync, stoppingToken);
            var nextRun = time.GetUtcNow() + options.CurrentValue.Interval;
            if (sync.RateLimitedUntil > nextRun)
                nextRun = sync.RateLimitedUntil.Value;
            while (await WaitForQueueAsync(nextRun - time.GetUtcNow(), stoppingToken))
            {
                while (queue.Reader.TryRead(out var repositoryId))
                {
                    if (repositoryId != SyncQueue.WakeUp)
                        await GuardAsync(ct => sync.SyncRepositoryAsync(repositoryId, ct), stoppingToken);
                }
                if (queue.TryTakeFullRunRequest())
                    break;
            }
        }
    }

    /// <summary>Waits for a queued repository. Returns false when <paramref name="delay"/> runs out first.</summary>
    private async Task<bool> WaitForQueueAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        if (delay <= TimeSpan.Zero)
            return false;
        using var timeout = new CancellationTokenSource(delay, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        try
        {
            return await queue.Reader.WaitToReadAsync(linked.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>A failure such as a lost database connection is logged, and the service tries again later.</summary>
    private async Task GuardAsync(Func<CancellationToken, Task> work, CancellationToken stoppingToken)
    {
        try
        {
            await work(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The catch-up sync failed and tries again later.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
