using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Runner;

/// <summary>
/// Sends the queued <see cref="OwnerWrite"/> rows to GitHub as the owner, one at a time in <see cref="OwnerWrite.Id"/>
/// order, because GitHub asks for one user's writes to be made serially. Each row runs in a DI scope of its own.
/// <see cref="OwnerWriteService"/> runs the loop. Rule writes without a valid owner token wait for the next sign-in.
/// </summary>
public sealed partial class OwnerWriteRunner(IServiceScopeFactory scopes, TimeProvider time, ILogger<OwnerWriteRunner> logger)
    : IOwnerWriteSignal, IDisposable
{
    /// <summary>The code of a write a stopped process left running. Whether GitHub took it is not known.</summary>
    public const string Interrupted = "interrupted";

    /// <summary>How many times a rule write is tried while GitHub is unavailable before it fails.</summary>
    public const int MaxAttempts = 5;

    /// <summary>How long a rule write waits after GitHub was unavailable and named no time.</summary>
    public static readonly TimeSpan RetryWait = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _sending = new(1, 1);

    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // A wake is already pending, and one is enough.
        }
    }

    /// <summary>Waits for <see cref="Wake"/>. Returns false when <paramref name="delay"/> runs out first.</summary>
    public async Task<bool> WaitForWakeAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(delay, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        try
        {
            await _wake.WaitAsync(linked.Token);
            return true;
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>Runs the queued rows that are due, one at a time, until none is left. Returns how many it took.</summary>
    public async Task<int> DrainAsync(CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try
        {
            var count = 0;
            while (await NextDueAsync(ct) is { } id)
            {
                if (await RunAsync(id, ct))
                    count++;
            }
            return count;
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Puts every waiting row back in the queue, after a sign-in brought a token. Returns how many.</summary>
    public async Task<int> RequeueWaitingAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.OwnerWrites
            .Where(w => w.Status == OwnerWriteStatus.Waiting)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, OwnerWriteStatus.Queued), ct);
    }

    /// <summary>
    /// When the owner has a stored token, runs the oldest waiting row, and puts the rest back in the queue once it
    /// got past the token. A token GitHub refuses so costs one request per tick and parks only that row again.
    /// </summary>
    public async Task TickAsync(CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try
        {
            long oldest;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var now = time.GetUtcNow();
                if (await db.OwnerWrites
                        .Where(w => w.Status == OwnerWriteStatus.Waiting && w.NotBefore <= now)
                        .OrderBy(w => w.Id)
                        .Select(w => (long?)w.Id)
                        .FirstOrDefaultAsync(ct) is not { } id)
                    return;
                var owner = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<OwnerOptions>>().CurrentValue;
                if (await OwnerAccount.FindUserIdAsync(db, owner, ct) is not { } userId
                    || await scope.ServiceProvider.GetRequiredService<IGitHubUserTokens>().GetAccessTokenAsync(userId, ct) is null)
                    return;
                var moved = await db.OwnerWrites
                    .Where(w => w.Id == id && w.Status == OwnerWriteStatus.Waiting)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, OwnerWriteStatus.Queued), ct);
                if (moved == 0)
                    return;
                oldest = id;
            }

            await RunAsync(oldest, ct);

            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var status = await db.OwnerWrites.Where(w => w.Id == oldest).Select(w => w.Status).SingleAsync(ct);
                if (status == OwnerWriteStatus.Waiting)
                    return;
            }
            await RequeueWaitingAsync(ct);
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Fails the rows a stopped process left running. Runs once at start, before the first drain.</summary>
    public async Task<int> FailInterruptedAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        return await db.OwnerWrites
            .Where(w => w.Status == OwnerWriteStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.Failed)
                .SetProperty(w => w.Code, Interrupted)
                .SetProperty(w => w.FinishedAt, now), ct);
    }

    public void Dispose()
    {
        _wake.Dispose();
        _sending.Dispose();
    }

    private async Task<long?> NextDueAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        return await db.OwnerWrites
            .Where(w => w.Status == OwnerWriteStatus.Queued && w.NotBefore <= now)
            .OrderBy(w => w.Id)
            .Select(w => (long?)w.Id)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>Runs one queued row. False when another drain took it first.</summary>
    private async Task<bool> RunAsync(long id, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();

        // The claim commits on its own before GitHub is called, so a webhook that echoes the write sees the flag.
        var claimed = await db.OwnerWrites
            .Where(w => w.Id == id && w.Status == OwnerWriteStatus.Queued)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.Running)
                .SetProperty(w => w.EchoPending, w => w.BulkRunId == null && (w.Kind == OwnerWriteKind.AddLabel || w.Kind == OwnerWriteKind.Comment)), ct);
        if (claimed == 0)
            return false;
        var write = await db.OwnerWrites.AsNoTracking().SingleAsync(w => w.Id == id, ct);

        // A write that waited for days checks the issue as it is stored now before it calls GitHub.
        var target = await (
            from i in db.Issues
            join r in db.Repositories on i.RepositoryId equals r.Id
            where i.Id == write.IssueId && !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null
            select new { RepositoryId = r.Id, r.FullName, i.Number, i.State, i.Labels }).AsNoTracking().SingleOrDefaultAsync(ct);
        if (target is null)
        {
            await FinishAsync(db, write, OwnerWriteStatus.Failed, GitHubErrors.IssueGone, ct);
            return true;
        }
        var unchanged = write.Kind switch
        {
            OwnerWriteKind.AddLabel => target.Labels.Any(l => string.Equals(l.Name, write.Value, StringComparison.OrdinalIgnoreCase)),
            OwnerWriteKind.RemoveLabel => !target.Labels.Any(l => string.Equals(l.Name, write.Value, StringComparison.OrdinalIgnoreCase)),
            OwnerWriteKind.Close => target.State == IssueState.Closed,
            _ => false,
        };
        if (unchanged)
        {
            await FinishAsync(db, write, OwnerWriteStatus.Unchanged, null, ct);
            return true;
        }

        var owner = services.GetRequiredService<IOptionsMonitor<OwnerOptions>>().CurrentValue;
        services.GetRequiredService<ActingUser>().Override = await OwnerAccount.FindUserIdAsync(db, owner, ct);
        var github = services.GetRequiredService<IGitHubUserClient>();
        Func<IssueWriter, CancellationToken, Task>? store;
        try
        {
            store = write.Kind switch
            {
                OwnerWriteKind.AddLabel => await AddLabelAsync(github, write, target.FullName, target.Number, ct),
                OwnerWriteKind.RemoveLabel => await RemoveLabelAsync(github, write, target.FullName, target.Number, ct),
                OwnerWriteKind.Close => await CloseAsync(github, target.RepositoryId, target.FullName, target.Number, ct),
                OwnerWriteKind.Comment => await CommentAsync(github, write, target.FullName, target.Number, ct),
                _ => throw new InvalidOperationException($"Owner write {write.Id} has an unknown kind."),
            };
        }
        catch (Exception ex) when (GitHubErrors.CodeOf(ex) is { } code)
        {
            LogWriteFailed(logger, write.Id, code);
            await FailAsync(db, write, code, (ex as GitHubUnavailableException)?.RetryAfter, ct);
            return true;
        }

        if (store is null)
            await FinishAsync(db, write, OwnerWriteStatus.Unchanged, null, ct);
        else
            await StoreAsync(services, db, write, store, ct);
        return true;
    }

    private static async Task<Func<IssueWriter, CancellationToken, Task>?> AddLabelAsync(
        IGitHubUserClient github, OwnerWrite write, string fullName, int number, CancellationToken ct)
    {
        var labels = await github.AddLabelAsync(fullName, number, write.Value ?? "", ct);
        return (writer, token) => writer.ReplaceLabelsAsync(write.IssueId, labels, token);
    }

    /// <summary>Null when GitHub says the label was not on the issue.</summary>
    private static async Task<Func<IssueWriter, CancellationToken, Task>?> RemoveLabelAsync(
        IGitHubUserClient github, OwnerWrite write, string fullName, int number, CancellationToken ct)
    {
        if (await github.RemoveLabelAsync(fullName, number, write.Value ?? "", ct) is not { } labels)
            return null;
        return (writer, token) => writer.ReplaceLabelsAsync(write.IssueId, labels, token);
    }

    private static async Task<Func<IssueWriter, CancellationToken, Task>?> CloseAsync(
        IGitHubUserClient github, long repositoryId, string fullName, int number, CancellationToken ct)
    {
        // The writer moves a closed issue's plan item to Done.
        var issue = await github.SetStateAsync(fullName, number, IssueState.Closed, ct);
        return (writer, token) => writer.UpsertIssueAsync(issue, repositoryId, isNew: false, token);
    }

    private static async Task<Func<IssueWriter, CancellationToken, Task>?> CommentAsync(
        IGitHubUserClient github, OwnerWrite write, string fullName, int number, CancellationToken ct)
    {
        var comment = await github.CommentAsync(fullName, number, write.Value ?? "", ct);
        return (writer, token) => writer.UpsertCommentAsync(comment, write.IssueId, isNew: true, token);
    }

    /// <summary>
    /// Stores GitHub's answer and marks the row done in one transaction. A bulk write fires the rules its change
    /// causes. A rule write fires none, so rules never act on their own writes. When the store fails, GitHub took the
    /// write anyway, so the row is done and the webhook or the sync brings the stored issue up to date.
    /// </summary>
    private async Task StoreAsync(
        IServiceProvider services, AppDbContext db, OwnerWrite write, Func<IssueWriter, CancellationToken, Task> store, CancellationToken ct)
    {
        var events = services.GetRequiredService<RuleEvents>();
        var writer = services.GetRequiredService<IssueWriter>();
        var rules = services.GetRequiredService<RuleEngine>();
        try
        {
            await db.RetryOnUniqueViolationAsync(async () =>
            {
                // What a failed try reported is gone with its rollback.
                events.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await store(writer, ct);
                if (write.BulkRunId is null)
                    events.Clear();
                else
                    await rules.FireAsync(ct);
                await MarkDoneAsync(db, write.Id, ct);
                await transaction.CommitAsync(ct);
            });
        }
        catch (Exception ex)
        {
            LogStoreFailed(logger, write.Id, ex.GetType().Name);
            db.ChangeTracker.Clear();
            events.Clear();
            await MarkDoneAsync(db, write.Id, CancellationToken.None);
            if (ex is OperationCanceledException && ct.IsCancellationRequested)
                throw;
        }
    }

    /// <summary>Leaves <see cref="OwnerWrite.EchoPending"/> alone, because the echo may have cleared it meanwhile.</summary>
    private Task<int> MarkDoneAsync(AppDbContext db, long id, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.OwnerWrites
            .Where(w => w.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.Done)
                .SetProperty(w => w.Code, (string?)null)
                .SetProperty(w => w.FinishedAt, now), ct);
    }

    /// <summary>Ends a row that changed nothing on GitHub, so no echo comes and the flag is cleared.</summary>
    private Task<int> FinishAsync(AppDbContext db, OwnerWrite write, OwnerWriteStatus status, string? code, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        return db.OwnerWrites
            .Where(w => w.Id == write.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, status)
                .SetProperty(w => w.Code, code)
                .SetProperty(w => w.EchoPending, false)
                .SetProperty(w => w.FinishedAt, now), ct);
    }

    /// <summary>
    /// A rule write without a token waits, and so does every other queued rule write. A rule write GitHub cannot take
    /// now is tried again later, and the other queued rule writes wait as long, since GitHub's limit holds for all.
    /// A bulk write without a token or with GitHub unavailable stops every queued bulk write. Other failures fail
    /// the row only.
    /// </summary>
    private async Task FailAsync(AppDbContext db, OwnerWrite write, string code, TimeSpan? retryAfter, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var isRule = write.BulkRunId is null;
        if (isRule && code == GitHubErrors.SignInNeeded)
        {
            await db.OwnerWrites
                .Where(w => w.Id == write.Id || (w.Status == OwnerWriteStatus.Queued && w.BulkRunId == null))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.Status, OwnerWriteStatus.Waiting)
                    .SetProperty(w => w.EchoPending, false), ct);
            return;
        }

        if (isRule && code == GitHubErrors.Unavailable && write.Attempts + 1 < MaxAttempts)
        {
            var notBefore = now + (retryAfter ?? RetryWait);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.OwnerWrites
                .Where(w => w.Id == write.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.Status, OwnerWriteStatus.Queued)
                    .SetProperty(w => w.EchoPending, false)
                    .SetProperty(w => w.Attempts, write.Attempts + 1)
                    .SetProperty(w => w.NotBefore, notBefore), ct);
            await db.OwnerWrites
                .Where(w => w.Status == OwnerWriteStatus.Queued && w.BulkRunId == null && w.NotBefore < notBefore)
                .ExecuteUpdateAsync(s => s.SetProperty(w => w.NotBefore, notBefore), ct);
            await transaction.CommitAsync(ct);
            return;
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.OwnerWrites
                .Where(w => w.Id == write.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.Status, OwnerWriteStatus.Failed)
                    .SetProperty(w => w.Code, code)
                    .SetProperty(w => w.EchoPending, false)
                    .SetProperty(w => w.Attempts, code == GitHubErrors.Unavailable ? write.Attempts + 1 : write.Attempts)
                    .SetProperty(w => w.FinishedAt, now), ct);
            if (!isRule && code is GitHubErrors.SignInNeeded or GitHubErrors.Unavailable)
            {
                await db.OwnerWrites
                    .Where(w => w.Status == OwnerWriteStatus.Queued && w.BulkRunId != null)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(w => w.Status, OwnerWriteStatus.NotAttempted)
                        .SetProperty(w => w.Code, code)
                        .SetProperty(w => w.FinishedAt, now), ct);
            }
            await transaction.CommitAsync(ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Owner write {WriteId} failed on GitHub with {Code}")]
    private static partial void LogWriteFailed(ILogger logger, long writeId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub took owner write {WriteId} but the local write failed with {ExceptionType}")]
    private static partial void LogStoreFailed(ILogger logger, long writeId, string exceptionType);
}
