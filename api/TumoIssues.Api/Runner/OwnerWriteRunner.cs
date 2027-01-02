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
/// <see cref="OwnerWriteService"/> runs the loop. Rule, agent and panel writes without a valid owner token wait for the
/// next sign-in. <see cref="OwnerWriteWaiter"/> hears when a row settles.
/// </summary>
public sealed partial class OwnerWriteRunner(
    IServiceScopeFactory scopes, OwnerWriteWaiter waiter, TimeProvider time, ILogger<OwnerWriteRunner> logger)
    : IOwnerWriteSignal, IDisposable
{
    /// <summary>The code of a write a stopped process left running. Whether GitHub took it is not known.</summary>
    public const string Interrupted = "interrupted";

    /// <summary>The code of a write whose runs kept failing here before GitHub was called.</summary>
    public const string LocalFailure = "localFailure";

    /// <summary>How many runs of a write may fail here before GitHub was called before the write fails.</summary>
    public const int MaxLocalFailures = 10;

    /// <summary>The code of a close rule comment that was not posted because the close it goes with failed.</summary>
    public const string CloseFailed = "closeFailed";

    /// <summary>How many times a rule, agent or panel write is tried while GitHub is unavailable before it fails.</summary>
    public const int MaxAttempts = 5;

    /// <summary>How long a rule, agent or panel write waits after GitHub was unavailable and named no time.</summary>
    public static readonly TimeSpan RetryWait = TimeSpan.FromMinutes(1);

    /// <summary>
    /// The advisory lock family of a rule's sends, keyed by the rule ID. A rule write holds it for share from its
    /// check that the rule is on through its send and stored answer. A switch, edit or delete of the rule takes it
    /// alone, so it waits for a send in progress. It comes before the rule's row, the column lock (7_301_001), the
    /// close rule lock (7_302_001) and the agent comment lock (7_303_001).
    /// </summary>
    public const int RuleLockNamespace = 7_304_001;

    /// <summary>How long a switch, edit or delete of a rule waits for its send in progress: one GitHub request and its stored answer.</summary>
    public static readonly TimeSpan RuleLockWait = GitHubAppServiceCollectionExtensions.RequestTimeout * 2;

    /// <summary>
    /// How long a row may stay running before a runner takes it for one a stopped instance left. It is well above one
    /// run of a row, which waits for its rule lock, a token refresh, the GitHub request and the store of the answer,
    /// and the store can run twice.
    /// </summary>
    public static readonly TimeSpan RunLease = TimeSpan.FromMinutes(3);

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

    /// <summary>
    /// Runs the queued rows that are due, one at a time, until none is left. Returns how many it took. It first fails
    /// the rows a stopped instance left running. A stop lets the row in progress finish and takes no new one, and so
    /// does a lost lock. A row that failed here goes on to the rows behind it, and a row that fails twice in one drain
    /// ends the drain, since it could not be put back.
    /// </summary>
    public async Task<int> DrainAsync(CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try
        {
            await using var sender = await SenderLock.TakeAsync(scopes, logger, ct);
            await FailInterruptedAsync(ct);
            var count = 0;
            var broken = new HashSet<long>();
            try
            {
                while (!ct.IsCancellationRequested && await NextDueAsync(ct) is { } id)
                {
                    var outcome = await RunAsync(id, sender, CancellationToken.None);
                    if (outcome == RunOutcome.Broken && !broken.Add(id))
                        break;
                    if (outcome is not (RunOutcome.Skipped or RunOutcome.Held))
                        count++;
                }
            }
            catch (SenderLockLostException ex)
            {
                LogLockLost(logger, ex);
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
    /// When the owner has a stored token, runs the waiting rows one by one from the oldest until one reaches GitHub.
    /// When GitHub took that one, the rest go back in the queue. A token GitHub refuses so costs one request per
    /// tick and parks only that row again. Rows that end without a GitHub call, such as a label already on, do not
    /// prove the token, so the next one is tried.
    /// </summary>
    public async Task TickAsync(CancellationToken ct)
    {
        await _sending.WaitAsync(ct);
        try
        {
            await using var sender = await SenderLock.TakeAsync(scopes, logger, ct);
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var owner = scope.ServiceProvider.GetRequiredService<IOptionsMonitor<OwnerOptions>>().CurrentValue;
                var tokens = scope.ServiceProvider.GetRequiredService<IGitHubUserTokens>();
                if (await OwnerAccount.FindUserIdAsync(db, owner, tokens, ct) is not { } userId
                    || await tokens.GetAccessTokenAsync(userId, ct) is null)
                    return;
            }

            try
            {
                while (!ct.IsCancellationRequested && await NextWaitingAsync(ct) is { } id)
                {
                    switch (await RunAsync(id, sender, CancellationToken.None))
                    {
                        case RunOutcome.Sent:
                            await RequeueWaitingAsync(ct);
                            return;
                        case RunOutcome.Parked or RunOutcome.Unreached or RunOutcome.Held:
                            return;
                    }
                }
            }
            catch (SenderLockLostException ex)
            {
                LogLockLost(logger, ex);
            }
        }
        finally
        {
            _sending.Release();
        }
    }

    /// <summary>Puts the oldest due waiting row in the queue and returns its ID, or null when none is waiting.</summary>
    private async Task<long?> NextWaitingAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        while (await db.OwnerWrites
                   .Where(w => w.Status == OwnerWriteStatus.Waiting && w.NotBefore <= now)
                   .OrderBy(w => w.Id)
                   .Select(w => (long?)w.Id)
                   .FirstOrDefaultAsync(ct) is { } id)
        {
            if (await db.OwnerWrites
                    .Where(w => w.Id == id && w.Status == OwnerWriteStatus.Waiting)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, OwnerWriteStatus.Queued), ct) == 1)
                return id;
        }
        return null;
    }

    /// <summary>
    /// Fails the rows a stopped process left running, once they have run longer than <see cref="RunLease"/>. An
    /// older release sends without the lock and sets no claim time, so a row it runs gets the time of the first look
    /// and fails only a lease later. The claim time of a row back in the queue is cleared, so it counts from its next
    /// claim.
    /// </summary>
    internal async Task<int> FailInterruptedAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = time.GetUtcNow();
        await db.OwnerWrites
            .Where(w => (w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting) && w.ClaimedAt != null)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.ClaimedAt, (DateTimeOffset?)null), ct);
        await db.OwnerWrites
            .Where(w => w.Status == OwnerWriteStatus.Running && w.ClaimedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.ClaimedAt, now), ct);
        var stale = now - RunLease;
        return await db.OwnerWrites
            .Where(w => w.Status == OwnerWriteStatus.Running && w.ClaimedAt < stale)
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

    /// <summary>How a row ended for the runner.</summary>
    private enum RunOutcome
    {
        /// <summary>Another drain took the row first.</summary>
        Skipped,

        /// <summary>The stored issue settled the row without a GitHub call.</summary>
        NotSent,

        /// <summary>The owner had no valid token, so the row waits.</summary>
        Parked,

        /// <summary>GitHub gave no answer that proves the token, such as a timeout or a 502.</summary>
        Unreached,

        /// <summary>GitHub answered with the owner's token.</summary>
        Sent,

        /// <summary>The row waits for an earlier comment of its rule run, so it was put back without a GitHub call.</summary>
        Held,

        /// <summary>The run failed outside GitHub's answers, and the row is back in the queue or failed.</summary>
        Broken,
    }

    /// <summary>
    /// Runs one queued row. Any failure other than GitHub's own answers still ends the row, so it never stays
    /// running with its echo flag set. A row that never reached GitHub is tried again later. One that may have
    /// reached it fails as interrupted and keeps the flag for the echo.
    /// </summary>
    private async Task<RunOutcome> RunAsync(long id, SenderLock sender, CancellationToken ct)
    {
        // Null while the run has not answered, such as when it threw after ending the row.
        RunOutcome? outcome = null;
        try
        {
            outcome = await RunRowAsync(id, sender, ct);
            return outcome.Value;
        }
        catch (Exception ex) when (ex is not SenderLockLostException && !(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            LogRunFailed(logger, id, ex);
            outcome = RunOutcome.Broken;
            return RunOutcome.Broken;
        }
        finally
        {
            if (outcome != RunOutcome.Skipped)
                await TellWaitersAsync(id, outcome == RunOutcome.Parked);
        }
    }

    /// <summary>
    /// Tells the waiter how the row ended. A row parked for a sign-in also parked the other queued rule, agent and
    /// panel writes, so the waiting agent and panel writes are told too. Their callers read the row after the wait anyway, so a
    /// failure here is only logged.
    /// </summary>
    private async Task TellWaitersAsync(long id, bool parked)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await db.OwnerWrites.AsNoTracking()
                .Where(w => w.Id == id || (parked && (w.Origin == OwnerWriteOrigin.Agent || w.Origin == OwnerWriteOrigin.Panel) && w.Status == OwnerWriteStatus.Waiting))
                .Select(w => new { w.Id, w.Status })
                .ToListAsync(CancellationToken.None);
            foreach (var row in rows.Where(r => r.Status is OwnerWriteStatus.Done or OwnerWriteStatus.Unchanged
                         or OwnerWriteStatus.Failed or OwnerWriteStatus.Waiting))
                waiter.Settled(row.Id, row.Status);
        }
        catch (Exception ex)
        {
            LogTellFailed(logger, id, ex);
        }
    }

    private async Task<RunOutcome> RunRowAsync(long id, SenderLock sender, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<AppDbContext>();

        // The lock lives on the session, so the connection stays open until it is let go.
        var ruleId = await db.OwnerWrites
            .Where(w => w.Id == id && w.Status == OwnerWriteStatus.Queued && w.Origin == OwnerWriteOrigin.Rule)
            .Join(db.RuleRuns, w => w.RuleRunId, r => (long?)r.Id, (w, r) => (long?)r.RuleId)
            .FirstOrDefaultAsync(ct);
        if (ruleId is null)
            return await RunRowLockedAsync(services, db, sender, id, ct);
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock_shared({RuleLockNamespace}, {(int)ruleId.Value})", ct);
            try
            {
                return await RunRowLockedAsync(services, db, sender, id, ct);
            }
            finally
            {
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock_shared({RuleLockNamespace}, {(int)ruleId.Value})", CancellationToken.None);
            }
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<RunOutcome> RunRowLockedAsync(IServiceProvider services, AppDbContext db, SenderLock sender, long id, CancellationToken ct)
    {
        // A rule switched off or deleted ends its writes, but a write queued by a rule transaction that began before
        // the switch, or a close rule comment put back behind its close while the switch ran, can still be queued. It ends here
        // before the claim, so nothing of a rule that is off reaches GitHub.
        var now = time.GetUtcNow();
        var ruleOff = await db.OwnerWrites
            .Where(w => w.Id == id && w.Status == OwnerWriteStatus.Queued && w.Origin == OwnerWriteOrigin.Rule && w.RuleRunId != null
                && !db.RuleRuns.Any(r => r.Id == w.RuleRunId && db.Rules.Any(rule => rule.Id == r.RuleId && rule.Enabled)))
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.NotAttempted)
                .SetProperty(w => w.Code, RuleEndpoints.RuleOff)
                .SetProperty(w => w.EchoPending, false)
                .SetProperty(w => w.FinishedAt, now), ct);
        if (ruleOff == 1)
            return RunOutcome.NotSent;

        // The claim commits on its own before GitHub is called, so a webhook that echoes the write sees the flag.
        // Postgres keeps microseconds, so the claim time is cut to them and can be matched again below.
        var claimedAt = new DateTimeOffset(now.UtcTicks - (now.UtcTicks % 10), TimeSpan.Zero);
        bool claimed;
        try
        {
            claimed = await sender.ClaimAsync(id, claimedAt, ct);
        }
        catch (SenderLockLostException)
        {
            // The claim may have committed before its answer was lost. Back in the queue, the next holder sends it.
            await db.OwnerWrites
                .Where(w => w.Id == id && w.Status == OwnerWriteStatus.Running && w.ClaimedAt == claimedAt)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.Status, OwnerWriteStatus.Queued)
                    .SetProperty(w => w.EchoPending, false)
                    .SetProperty(w => w.ClaimedAt, (DateTimeOffset?)null), CancellationToken.None);
            throw;
        }
        if (!claimed)
            return RunOutcome.Skipped;

        try
        {
            var write = await db.OwnerWrites.AsNoTracking().SingleAsync(w => w.Id == id, ct);
            if (await CloseRuleCommentAsync(db, write, ct) is { } held)
                return held;

            // A write that waited for days checks the issue as it is stored now before it calls GitHub.
            var target = await (
                from i in db.Issues
                join r in db.Repositories on i.RepositoryId equals r.Id
                where i.Id == write.IssueId && !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null
                select new Target(r.Id, r.FullName, i.Number, i.State, i.Labels)).AsNoTracking().SingleOrDefaultAsync(ct);
            if (target is null)
            {
                await FinishAsync(db, write, OwnerWriteStatus.Failed, GitHubErrors.IssueGone, ct);
                return RunOutcome.NotSent;
            }
            var unchanged = write.Kind switch
            {
                OwnerWriteKind.AddLabel => target.Labels.Any(l => SameLabel(l.Name, write.Value)),
                OwnerWriteKind.RemoveLabel => !target.Labels.Any(l => SameLabel(l.Name, write.Value)),
                OwnerWriteKind.Close => target.State == IssueState.Closed,
                OwnerWriteKind.Reopen => target.State == IssueState.Open,
                _ => false,
            };
            if (unchanged)
            {
                await FinishAsync(db, write, OwnerWriteStatus.Unchanged, null, ct);
                return RunOutcome.NotSent;
            }

            var owner = services.GetRequiredService<IOptionsMonitor<OwnerOptions>>().CurrentValue;
            services.GetRequiredService<ActingUser>().Override =
                await OwnerAccount.FindUserIdAsync(db, owner, services.GetRequiredService<IGitHubUserTokens>(), ct);
            var github = services.GetRequiredService<IGitHubUserClient>();
            Answer? answer;
            try
            {
                answer = await SendAsync(github, write, target, ct);
            }
            catch (Exception ex) when (GitHubErrors.CodeOf(ex) is { } code)
            {
                LogWriteFailed(logger, write.Id, code);
                await FailAsync(db, write, code, (ex as GitHubUnavailableException)?.RetryAfter, ct);
                return code switch
                {
                    GitHubErrors.SignInNeeded => RunOutcome.Parked,
                    GitHubErrors.Unavailable when ex is GitHubUnavailableException { RetryAfter: null } => RunOutcome.Unreached,
                    _ => RunOutcome.Sent,
                };
            }

            if (answer is null)
                await FinishAsync(db, write, OwnerWriteStatus.Unchanged, null, ct);
            else
                await StoreAsync(services, db, write, answer, ct);
            return RunOutcome.Sent;
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            db.ChangeTracker.Clear();
            await EndBrokenRunAsync(db, id, services.GetRequiredService<GitHubRequestMarker>().Sent);
            throw;
        }
    }

    /// <summary>
    /// The close rule's comment goes only with its close. It waits while the close of its rule run has not ended, as
    /// when the close is tried again after a break. After a close that GitHub took the comment is sent. A close that
    /// found the issue closed already leaves the comment unchanged, and a failed one leaves it not attempted, so the
    /// issue never stays open with a comment that says it was closed. Null when the write is sent as usual, else how
    /// it ended.
    /// </summary>
    private async Task<RunOutcome?> CloseRuleCommentAsync(AppDbContext db, OwnerWrite write, CancellationToken ct)
    {
        if (write.Kind != OwnerWriteKind.Comment || write.RuleRunId is not { } runId
            || !await db.RuleRuns.AnyAsync(r => r.Id == runId && r.RuleId == Rule.CloseRuleId, ct))
            return null;
        var close = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.RuleRunId == runId && w.Kind == OwnerWriteKind.Close)
            .OrderBy(w => w.Id)
            .Select(w => new { w.Status, w.NotBefore })
            .FirstOrDefaultAsync(ct);
        switch (close?.Status)
        {
            case OwnerWriteStatus.Done:
                // An issue reopened after the close no longer says what the comment says.
                if (await db.Issues.AnyAsync(i => i.Id == write.IssueId && i.State == IssueState.Open, ct))
                {
                    await FinishAsync(db, write, OwnerWriteStatus.Unchanged, null, ct);
                    return RunOutcome.NotSent;
                }
                return null;
            case OwnerWriteStatus.Queued or OwnerWriteStatus.Waiting or OwnerWriteStatus.Running:
                // The comment waits with a close that waits for sign-in, and stays queued otherwise. It looks again
                // when a close that waits for its time is due, otherwise after the usual wait, so a comment saved
                // before its close in an older run never holds the close back by coming first.
                var now = time.GetUtcNow();
                var status = close.Status == OwnerWriteStatus.Waiting ? OwnerWriteStatus.Waiting : OwnerWriteStatus.Queued;
                var notBefore = close.Status != OwnerWriteStatus.Running && close.NotBefore > now ? close.NotBefore : now + RetryWait;
                await db.OwnerWrites
                    .Where(w => w.Id == write.Id && w.Status == OwnerWriteStatus.Running)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(w => w.Status, status)
                        .SetProperty(w => w.EchoPending, false)
                        .SetProperty(w => w.NotBefore, notBefore), ct);
                return RunOutcome.Held;
            case OwnerWriteStatus.Unchanged:
                await FinishAsync(db, write, OwnerWriteStatus.Unchanged, null, ct);
                return RunOutcome.NotSent;
            default:
                await FinishAsync(db, write, OwnerWriteStatus.NotAttempted, CloseFailed, ct);
                return RunOutcome.NotSent;
        }
    }

    /// <summary>
    /// Ends a row whose run failed outside GitHub's answers. Without a GitHub call it goes back to the queue and waits
    /// <see cref="RetryWait"/>, with no try counted, since GitHub never saw it, until it failed so
    /// <see cref="MaxLocalFailures"/> times. After the call started, whether GitHub took it is not known.
    /// </summary>
    private async Task EndBrokenRunAsync(AppDbContext db, long id, bool sent)
    {
        var now = time.GetUtcNow();
        var row = db.OwnerWrites.Where(w => w.Id == id && w.Status == OwnerWriteStatus.Running);
        if (sent)
        {
            await row.ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.Failed)
                .SetProperty(w => w.Code, Interrupted)
                .SetProperty(w => w.FinishedAt, now), CancellationToken.None);
            return;
        }
        var notBefore = now + RetryWait;
        await row.ExecuteUpdateAsync(s => s
            .SetProperty(w => w.Status, w => w.LocalFailures + 1 >= MaxLocalFailures ? OwnerWriteStatus.Failed : OwnerWriteStatus.Queued)
            .SetProperty(w => w.Code, w => w.LocalFailures + 1 >= MaxLocalFailures ? LocalFailure : null)
            .SetProperty(w => w.FinishedAt, w => w.LocalFailures + 1 >= MaxLocalFailures ? now : null)
            .SetProperty(w => w.LocalFailures, w => w.LocalFailures + 1)
            .SetProperty(w => w.EchoPending, false)
            .SetProperty(w => w.NotBefore, notBefore), CancellationToken.None);
    }

    /// <summary>Sends the write. Null when GitHub says a label to remove was not on the issue.</summary>
    private static async Task<Answer?> SendAsync(IGitHubUserClient github, OwnerWrite write, Target target, CancellationToken ct)
    {
        switch (write.Kind)
        {
            case OwnerWriteKind.AddLabel:
                var added = await github.AddLabelAsync(target.FullName, target.Number, write.Value ?? "", ct);
                return new Answer(
                    (writer, token) => writer.ReplaceLabelsAsync(write.IssueId, added, token),
                    e => e.Trigger == RuleTrigger.LabelAdded && SameLabel(e.Label, write.Value));
            case OwnerWriteKind.RemoveLabel:
                if (await github.RemoveLabelAsync(target.FullName, target.Number, write.Value ?? "", ct) is not { } left)
                    return null;
                return new Answer((writer, token) => writer.ReplaceLabelsAsync(write.IssueId, left, token), _ => false);
            case OwnerWriteKind.Close:
                // The writer moves a closed issue's plan item to Done.
                var closed = await github.SetStateAsync(target.FullName, target.Number, IssueState.Closed, ct);
                return new Answer((writer, token) => writer.UpsertIssueAsync(closed, target.RepositoryId, isNew: false, token), _ => false);
            case OwnerWriteKind.Reopen:
                // The writer moves a reopened issue's plan item back to the column it left.
                var reopened = await github.SetStateAsync(target.FullName, target.Number, IssueState.Open, ct);
                return new Answer((writer, token) => writer.UpsertIssueAsync(reopened, target.RepositoryId, isNew: false, token), _ => false);
            case OwnerWriteKind.Comment:
                var comment = await github.CommentAsync(target.FullName, target.Number, write.Value ?? "", ct);
                return new Answer(
                    (writer, token) => writer.UpsertCommentAsync(comment, write.IssueId, isNew: true, token),
                    e => e.Trigger == RuleTrigger.CommentCreated && e.CommentId == comment.Id);
            default:
                throw new InvalidOperationException($"Owner write {write.Id} has an unknown kind.");
        }
    }

    private static bool SameLabel(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Stores GitHub's answer and marks the row done in one transaction, with the rules the stored change fires. A
    /// rule write's own label or comment fires nothing, so rules never act on their own writes, but a change someone
    /// else made just before still does. A bulk, agent or panel write is the owner's own change, so it fires rules. When the
    /// store fails, GitHub took the write anyway, so the row is done and the webhook or the sync brings the stored
    /// issue up to date.
    /// </summary>
    private async Task StoreAsync(IServiceProvider services, AppDbContext db, OwnerWrite write, Answer answer, CancellationToken ct)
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
                await answer.Store(writer, ct);
                // When the answer stored the label or comment, the webhook that echoes it changes nothing stored and
                // fires no event, so no echo is waited for. A bulk, agent or panel write's own change fires from here.
                var storedOwn = write.Origin != OwnerWriteOrigin.Rule || events.RemoveWhere(answer.IsOwn) > 0;
                // A bulk, agent or panel write is never a rule write's echo, even when a failed rule write made the same change.
                if (write.Origin != OwnerWriteOrigin.Rule)
                    events.MarkAnswered(answer.IsOwn);
                await rules.FireAsync(ct);
                await MarkDoneAsync(db, write.Id, ct, noEcho: storedOwn);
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

    /// <summary>
    /// Clears <see cref="OwnerWrite.EchoPending"/> when <paramref name="noEcho"/> says no echo will come. Otherwise
    /// it is left alone, because the echo may have cleared it meanwhile.
    /// </summary>
    private Task<int> MarkDoneAsync(AppDbContext db, long id, CancellationToken ct, bool noEcho = false)
    {
        var now = time.GetUtcNow();
        return db.OwnerWrites
            .Where(w => w.Id == id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.Done)
                .SetProperty(w => w.Code, (string?)null)
                .SetProperty(w => w.EchoPending, w => w.EchoPending && !noEcho)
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
    /// A rule, agent or panel write without a token waits, and so does every other queued one of them. One GitHub
    /// cannot take now is tried again later, and the other queued rule, agent and panel writes wait as long, since GitHub's
    /// limit holds for all.
    /// A bulk write without a token or with GitHub unavailable stops the rest of its own run. Another bulk run keeps
    /// going and gets GitHub's own answer. Other failures fail the row only.
    /// </summary>
    private async Task FailAsync(AppDbContext db, OwnerWrite write, string code, TimeSpan? retryAfter, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var retries = write.Origin != OwnerWriteOrigin.Bulk;
        if (retries && code == GitHubErrors.SignInNeeded)
        {
            await db.OwnerWrites
                .Where(w => w.Id == write.Id || (w.Status == OwnerWriteStatus.Queued && w.Origin != OwnerWriteOrigin.Bulk))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(w => w.Status, OwnerWriteStatus.Waiting)
                    .SetProperty(w => w.EchoPending, false), ct);
            return;
        }

        // Without a rate limit wait, GitHub may have taken the write, such as on a timeout or a 502. A label or a
        // close is safe to send again, a comment would be posted twice.
        var mayHaveWritten = code == GitHubErrors.Unavailable && retryAfter is null;
        if (retries && code == GitHubErrors.Unavailable && write.Attempts + 1 < MaxAttempts
            && !(write.Kind == OwnerWriteKind.Comment && mayHaveWritten))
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
                .Where(w => w.Status == OwnerWriteStatus.Queued && w.Origin != OwnerWriteOrigin.Bulk && w.NotBefore < notBefore)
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
                    .SetProperty(w => w.EchoPending, w => w.EchoPending && mayHaveWritten)
                    .SetProperty(w => w.Attempts, code == GitHubErrors.Unavailable ? write.Attempts + 1 : write.Attempts)
                    .SetProperty(w => w.FinishedAt, now), ct);
            if (write.Origin == OwnerWriteOrigin.Bulk && code is GitHubErrors.SignInNeeded or GitHubErrors.Unavailable)
            {
                await db.OwnerWrites
                    .Where(w => w.Status == OwnerWriteStatus.Queued && w.BulkRunId == write.BulkRunId)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(w => w.Status, OwnerWriteStatus.NotAttempted)
                        .SetProperty(w => w.Code, code)
                        .SetProperty(w => w.FinishedAt, now), ct);
            }
            await transaction.CommitAsync(ct);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The owner write runner lost its lock, so it stops and another instance goes on.")]
    private static partial void LogLockLost(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Owner write {WriteId} failed outside GitHub's answers")]
    private static partial void LogRunFailed(ILogger logger, long writeId, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Owner write {WriteId} failed on GitHub with {Code}")]
    private static partial void LogWriteFailed(ILogger logger, long writeId, string code);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The waiters of owner write {WriteId} could not be told how it ended")]
    private static partial void LogTellFailed(ILogger logger, long writeId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub took owner write {WriteId} but the local write failed with {ExceptionType}")]
    private static partial void LogStoreFailed(ILogger logger, long writeId, string exceptionType);

    private sealed record Target(long RepositoryId, string FullName, int Number, IssueState State, List<IssueLabel> Labels);

    /// <summary>GitHub's answer: how to store it, and which collected event is the write itself.</summary>
    private sealed record Answer(Func<IssueWriter, CancellationToken, Task> Store, Predicate<RuleEvent> IsOwn);
}
