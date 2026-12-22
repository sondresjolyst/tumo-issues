namespace TumoIssues.Api.Runner;

/// <summary>
/// Runs the owner write loop. At start it fails the writes a stopped process left running. Then it sends every
/// queued write, and waits for <see cref="OwnerWriteRunner.Wake"/> or one minute. A minute with no wake is a tick,
/// which tries the waiting writes again when the owner has a GitHub token.
/// </summary>
public sealed partial class OwnerWriteService(OwnerWriteRunner runner, ILogger<OwnerWriteService> logger) : BackgroundService
{
    public static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await GuardAsync(runner.FailInterruptedAsync, stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            await GuardAsync(runner.DrainAsync, stoppingToken);
            if (!await runner.WaitForWakeAsync(TickInterval, stoppingToken))
                await GuardAsync(runner.TickAsync, stoppingToken);
        }
    }

    /// <summary>A failure such as a lost database connection is logged, and the loop tries again at the next tick.</summary>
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

    [LoggerMessage(Level = LogLevel.Error, Message = "The owner write runner failed and tries again later.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
