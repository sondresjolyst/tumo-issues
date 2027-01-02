using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Sync;

/// <summary>
/// Reads from GitHub what the webhooks missed. A run refreshes the installed repositories, then lists each one's
/// issues and comments updated since its last sync. Each repository is synced in a DI scope of its own.
/// </summary>
public sealed partial class CatchUpSync(
    IServiceScopeFactory scopes,
    IGitHubAppClient gitHub,
    IOwnerWriteSignal ownerWrites,
    TimeProvider time,
    ILogger<CatchUpSync> logger)
{
    /// <summary>
    /// How far before the last sync each listing starts, so a clock that differs a little from GitHub's misses nothing.
    /// </summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);

    /// <summary>How long a webhook delivery ID is kept. GitHub redelivers within hours, so a week is plenty.</summary>
    public static readonly TimeSpan DeliveryRetention = TimeSpan.FromDays(7);

    /// <summary>
    /// How long an open pull request that links an open issue stays without an update before the sync looks it up.
    /// A pull request deleted on GitHub sends no webhook and drops out of the listings, so only a lookup finds it gone.
    /// </summary>
    public static readonly TimeSpan QuietPullRequest = TimeSpan.FromDays(1);

    /// <summary>How long rule runs, bulk runs and finished background writes are kept.</summary>
    public static readonly TimeSpan RunRetention = TimeSpan.FromDays(90);

    /// <summary>
    /// Set when GitHub's rate limit stopped the last run. Every repository uses the same limit, so nothing is synced
    /// before this time.
    /// </summary>
    public DateTimeOffset? RateLimitedUntil { get; private set; }

    /// <summary>Syncs every installed repository. GitHub failures and the failure of one repository are logged, not thrown.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        var start = time.GetUtcNow();
        RateLimitedUntil = null;
        await PruneAsync(start, ct);
        await RebuildLinksAsync(ct);
        try
        {
            foreach (var repository in await RefreshRepositoriesAsync(ct) ?? [])
            {
                if (!repository.HasIssues)
                    continue;
                try
                {
                    await SyncAsync(repository, start, ct);
                }
                catch (Exception ex) when (ex is not (GitHubConfigurationException or GitHubUnavailableException) && !ct.IsCancellationRequested)
                {
                    LogRepositoryFailed(logger, repository.FullName, ex.GetType().Name, ex);
                }
            }
        }
        catch (GitHubUnavailableException ex) when (ex.RetryAfter is { } wait)
        {
            RateLimit(wait);
        }
        catch (GitHubConfigurationException ex)
        {
            LogConfiguration(logger, ex.Message);
        }
    }

    private async Task PruneAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cutoff = now - DeliveryRetention;
        await db.WebhookDeliveries.Where(d => d.ReceivedAt < cutoff).ExecuteDeleteAsync(ct);
        var runCutoff = now - RunRetention;
        await db.RuleRuns.Where(r => r.FiredAt < runCutoff).ExecuteDeleteAsync(ct);
        // A bulk run's writes go with it.
        await db.BulkRuns.Where(r => r.CreatedAt < runCutoff).ExecuteDeleteAsync(ct);
        await db.OwnerWrites.Where(w => w.FinishedAt < runCutoff).ExecuteDeleteAsync(ct);
    }

    /// <summary>
    /// An older release that still serves during a deploy stamps the pull requests it writes with its older rules
    /// after this release rebuilt them at start, or stores a new body next to links this release built. Their links
    /// are built again here, and the events that release left out fire. A failure waits for the next run, so the sync
    /// still goes on.
    /// </summary>
    private async Task RebuildLinksAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            if (await PullRequestLinks.RebuildAsync(
                    services.GetRequiredService<AppDbContext>(), ct, events: services.GetRequiredService<RuleEvents>(), rules: services.GetRequiredService<RuleEngine>()))
                ownerWrites.Wake();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            LogRebuildFailed(logger, ex.GetType().Name, ex);
        }
    }

    /// <summary>
    /// Syncs one repository right away, such as one just added to the installation. The repository list is refreshed
    /// first, because the webhook that added it lacks some of its fields. While rate limited it does nothing, and
    /// the next run gives the repository its first sync.
    /// </summary>
    public async Task SyncRepositoryAsync(long repositoryId, CancellationToken ct)
    {
        var start = time.GetUtcNow();
        if (RateLimitedUntil > start)
            return;
        try
        {
            var repositories = await RefreshRepositoriesAsync(ct);
            if (repositories?.FirstOrDefault(r => r.Id == repositoryId) is { HasIssues: true } repository)
                await SyncAsync(repository, start, ct);
        }
        catch (GitHubUnavailableException ex) when (ex.RetryAfter is { } wait)
        {
            RateLimit(wait);
        }
        catch (GitHubConfigurationException ex)
        {
            LogConfiguration(logger, ex.Message);
        }
    }

    private void RateLimit(TimeSpan wait)
    {
        RateLimitedUntil = time.GetUtcNow() + wait;
        LogRateLimited(logger, RateLimitedUntil.Value);
    }

    /// <summary>
    /// Stores the installed repositories, marks the ones no longer installed as removed and clears the mark on the
    /// ones installed again. Returns null when GitHub could not list them. A rate limit is thrown.
    /// </summary>
    private async Task<IReadOnlyList<GhRepository>?> RefreshRepositoriesAsync(CancellationToken ct)
    {
        IReadOnlyList<GhRepository> repositories;
        try
        {
            repositories = await gitHub.ListInstallationRepositoriesAsync(ct);
        }
        catch (GitHubUnavailableException ex) when (ex.RetryAfter is null)
        {
            LogUnavailable(logger, "the installation repositories", ex.Message);
            return null;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<IssueWriter>();
        foreach (var repository in repositories)
            await db.RetryOnUniqueViolationAsync(() => writer.UpsertRepositoryAsync(repository, ct));

        var installed = repositories.Select(r => r.Id).ToList();
        await db.Repositories
            .Where(r => installed.Contains(r.Id) && r.RemovedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RemovedAt, (DateTimeOffset?)null), ct);
        await writer.MarkRepositoriesRemovedAsync(r => !installed.Contains(r.Id), time.GetUtcNow(), ct);

        // Issues turned off and on again leave a gap. Like a reinstalled repository, it gets a first sync then.
        var withoutIssues = repositories.Where(r => !r.HasIssues).Select(r => r.Id).ToList();
        await db.SyncStates
            .Where(s => withoutIssues.Contains(s.RepositoryId) && s.LastSyncedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSyncedAt, (DateTimeOffset?)null), ct);
        return repositories;
    }

    /// <summary>
    /// Syncs issues, then comments, and moves the repository's last sync time to <paramref name="start"/> when both
    /// finished. A first sync lists everything and creates no inbox entries and no rule runs. A rate limit is thrown,
    /// so the run stops.
    /// </summary>
    private async Task SyncAsync(GhRepository repository, DateTimeOffset start, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<IssueWriter>();
        var ruleEvents = scope.ServiceProvider.GetRequiredService<RuleEvents>();
        var rules = scope.ServiceProvider.GetRequiredService<RuleEngine>();

        var lastSyncedAt = await db.SyncStates
            .Where(s => s.RepositoryId == repository.Id)
            .Select(s => s.LastSyncedAt)
            .FirstOrDefaultAsync(ct);
        var since = lastSyncedAt - Overlap;

        // Only what was created in the window goes to the inbox. An older issue or comment that changed since is
        // one the owner has seen in the inbox before, or one from before the first sync.
        bool IsNew(DateTimeOffset createdAt) => since is { } from && createdAt >= from;

        // A first sync stores what is already there, which is not new activity for the rules.
        var fire = since is not null;
        Task StoreAsync(Func<Task> write) => WriteAsync(db, ruleEvents, fire ? rules : null, write, ct);

        try
        {
            // An issue that is new to the app but older than the window, such as one hidden as spam and shown again,
            // has comments from before the window. The comment listing reaches back to its creation to store them.
            var commentsSince = since;
            await foreach (var issue in gitHub.ListIssuesSinceAsync(repository.FullName, since, ct))
            {
                var unknown = since is not null && await writer.FindIssueIdAsync(repository.Id, issue.Number, ct) is null;
                await StoreAsync(() => writer.UpsertIssueAsync(issue, repository.Id, IsNew(issue.CreatedAt), ct));
                if (unknown && issue.CreatedAt < commentsSince)
                    commentsSince = issue.CreatedAt;
            }

            await foreach (var comment in gitHub.ListIssueCommentsSinceAsync(repository.FullName, commentsSince, ct))
            {
                var issueId = await writer.FindIssueIdAsync(repository.Id, comment.IssueNumber, ct);
                if (issueId is null)
                {
                    // The issue is hidden from the listing or was just removed. If it is listed again later, its
                    // update brings it into that window, and the comment with it.
                    LogOrphanComment(logger, comment.Id, repository.FullName, comment.IssueNumber);
                    continue;
                }
                await StoreAsync(() => writer.UpsertCommentAsync(comment, issueId.Value, IsNew(comment.CreatedAt), ct));
            }

            // A quiet open pull request that GitHub no longer has is removed, so it no longer holds back the close rule.
            var quietSince = start - QuietPullRequest;
            var openIssues = db.Issues.Where(i => i.RepositoryId == repository.Id && !i.IsPullRequest && i.State == IssueState.Open);
            var quiet = await db.Issues
                .Where(p => p.RepositoryId == repository.Id && p.IsPullRequest && p.State == IssueState.Open && p.UpdatedAt < quietSince
                    && db.PullRequestLinks.Any(l => l.RepositoryId == p.RepositoryId && l.PullRequestNumber == p.Number
                        && openIssues.Any(i => i.Number == l.IssueNumber)))
                .OrderBy(p => p.Number)
                .Select(p => new { p.Id, p.Number })
                .ToListAsync(ct);
            foreach (var pull in quiet)
            {
                if (await gitHub.GetIssueAsync(repository.FullName, pull.Number, ct) is { } found)
                    await StoreAsync(() => writer.UpsertIssueAsync(found, repository.Id, isNew: false, ct));
                else
                    await StoreAsync(() => writer.RemoveIssueAsync(pull.Id, ct));
            }
        }
        catch (GitHubUnavailableException ex) when (ex.RetryAfter is null)
        {
            LogUnavailable(logger, repository.FullName, ex.Message);
            return;
        }
        catch (GitHubRepositoryGoneException)
        {
            await writer.MarkRepositoriesRemovedAsync(r => r.Id == repository.Id, time.GetUtcNow(), ct);
            LogGone(logger, repository.FullName);
            return;
        }

        await db.RetryOnUniqueViolationAsync(async () =>
        {
            var state = await db.SyncStates.FindAsync([repository.Id], ct);
            if (state is null)
            {
                state = new SyncState { RepositoryId = repository.Id };
                db.SyncStates.Add(state);
            }
            state.LastSyncedAt = start;
            if (lastSyncedAt is null)
                state.FirstSyncedAt = start;
            await db.SaveChangesAsync(ct);
        });
    }

    /// <summary>
    /// Writes one item in a transaction, so an item that needs two saves is stored whole or not at all. The rules it
    /// fires run in the same transaction, or nothing fires when <paramref name="rules"/> is null.
    /// </summary>
    private async Task WriteAsync(AppDbContext db, RuleEvents ruleEvents, RuleEngine? rules, Func<Task> write, CancellationToken ct)
    {
        var queued = await db.RetryOnUniqueViolationAsync(async () =>
        {
            // What a failed try reported is gone with its rollback.
            ruleEvents.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await write();
            var fired = rules is not null && await rules.FireAsync(ct);
            ruleEvents.Clear();
            await transaction.CommitAsync(ct);
            return fired;
        });
        if (queued)
            ownerWrites.Wake();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Rebuilding pull request links failed with {ExceptionType}, so the next run tries again.")]
    private static partial void LogRebuildFailed(ILogger logger, string exceptionType, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub is unavailable for {What}, so the catch-up sync tries again next run: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string what, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub's rate limit stopped the catch-up sync until {Until}.")]
    private static partial void LogRateLimited(ILogger logger, DateTimeOffset until);

    [LoggerMessage(Level = LogLevel.Information, Message = "Repository {Repository} is gone from the GitHub App, so it is marked removed.")]
    private static partial void LogGone(ILogger logger, string repository);

    [LoggerMessage(Level = LogLevel.Error, Message = "The catch-up sync stopped because the GitHub App is not set up: {Reason}")]
    private static partial void LogConfiguration(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Error, Message = "Syncing {Repository} failed with {ExceptionType}, so the run went on with the next repository.")]
    private static partial void LogRepositoryFailed(ILogger logger, string repository, string exceptionType, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Comment {CommentId} in {Repository} is on issue {Number}, which is not stored, so it is skipped.")]
    private static partial void LogOrphanComment(ILogger logger, long commentId, string repository, int number);
}
