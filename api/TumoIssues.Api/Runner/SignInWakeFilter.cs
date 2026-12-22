namespace TumoIssues.Api.Runner;

/// <summary>
/// After a sign-in that stored a new GitHub token, puts the waiting writes back in the queue and wakes the runner.
/// The token is stored before the sign-in answers, so the writes are queued before the client reads the answer.
/// </summary>
public sealed partial class SignInWakeFilter(OwnerWriteRunner runner, ILogger<SignInWakeFilter> logger) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(next);
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: StatusCodes.Status200OK })
        {
            try
            {
                await runner.RequeueWaitingAsync(CancellationToken.None);
                runner.Wake();
            }
            catch (Exception ex)
            {
                // The sign-in itself worked, and the runner's next tick puts the writes back.
                LogRequeueFailed(logger, ex);
            }
        }
        return result;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The waiting owner writes could not be queued after a sign-in.")]
    private static partial void LogRequeueFailed(ILogger logger, Exception exception);
}
