using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>How one queued owner write stands.</summary>
public sealed record OwnerWriteState(long Id, OwnerWriteStatus Status, string? Code)
{
    /// <summary>Whether the runner has still to settle it.</summary>
    public bool Open => Status is OwnerWriteStatus.Queued or OwnerWriteStatus.Running;
}

/// <summary>One write that <see cref="OwnerWriteRequests.AddAsync"/> queued, or the earlier one a repeated comment answers with.</summary>
public sealed record QueuedWrite(long Id, OwnerWriteKind Kind, string? Value, bool Repeated);

/// <summary>
/// Queues GitHub writes as owner writes for the runner, so they go to GitHub as the owner one at a time, and waits a
/// short time for them to settle.
/// </summary>
public sealed class OwnerWriteRequests(AppDbContext db, IOwnerWriteSignal signal, OwnerWriteWaiter waiter, TimeProvider time)
{
    /// <summary>How long a comment counts as a repeat of the same comment on the same issue from the same origin.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How often a wait reads the rows again. The runner of another instance can send them, and only the runner in
    /// this process tells the waiter.
    /// </summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>The first key of the per-issue comment lock, kept apart from other two-key advisory locks.</summary>
    private const int CommentLockNamespace = 7_303_001;

    /// <summary>
    /// Queues the writes for one issue in order and returns their IDs. A comment that <paramref name="origin"/>
    /// already asked for answers with that write instead, at any age while it is unsent and for
    /// <see cref="RepeatWindow"/> once it settled, so a retry never posts twice. That includes a comment that failed in
    /// a way GitHub may have taken it. An issue that is no longer listed fails at once. A new write waits as long as a
    /// queued write GitHub asked to wait, so it never goes out ahead of it.
    /// </summary>
    public async Task<IReadOnlyList<QueuedWrite>> AddAsync(
        OwnerWriteOrigin origin, long issueId, IReadOnlyList<(OwnerWriteKind Kind, string? Value)> writes, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(writes);
        var now = time.GetUtcNow();
        var queued = new List<QueuedWrite>(writes.Count);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (writes.Any(w => w.Kind == OwnerWriteKind.Comment))
        {
            // Two identical calls at once would both miss the other's row. The lock makes the later one wait for the
            // earlier one's commit and then find its row.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({CommentLockNamespace}, {(int)(issueId ^ (issueId >> 32))})", ct);
        }
        var listed = await Visibility.ListedIssues(db).AnyAsync(i => i.Id == issueId, ct);
        var notBefore = await QueueTimeAsync(db, now, ct);
        foreach (var (kind, value) in writes)
        {
            if (kind == OwnerWriteKind.Comment && await RepeatedCommentAsync(origin, issueId, value, now, ct) is { } repeated)
            {
                queued.Add(new QueuedWrite(repeated, kind, value, Repeated: true));
                continue;
            }
            var write = new OwnerWrite
            {
                Kind = kind,
                IssueId = issueId,
                Value = value,
                Status = listed ? OwnerWriteStatus.Queued : OwnerWriteStatus.Failed,
                Code = listed ? null : GitHubErrors.IssueGone,
                Origin = origin,
                CreatedAt = now,
                NotBefore = notBefore,
                FinishedAt = listed ? null : now,
            };
            db.OwnerWrites.Add(write);
            await db.SaveChangesAsync(ct);
            queued.Add(new QueuedWrite(write.Id, kind, value, Repeated: false));
        }
        await transaction.CommitAsync(ct);
        return queued;
    }

    /// <summary>
    /// When a new rule, agent or panel write may go out: now, or once a queued write GitHub asked to wait may go. Such
    /// a write is back in the queue with a try counted, and the runner holds back the others as long. A close rule
    /// comment that waits for its close counts no try and holds back nothing.
    /// </summary>
    public static async Task<DateTimeOffset> QueueTimeAsync(AppDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var waitUntil = await db.OwnerWrites
            .Where(w => w.Status == OwnerWriteStatus.Queued && w.Origin != OwnerWriteOrigin.Bulk && w.Attempts > 0)
            .MaxAsync(w => (DateTimeOffset?)w.NotBefore, ct);
        return waitUntil > now ? waitUntil.Value : now;
    }

    private async Task<long?> RepeatedCommentAsync(OwnerWriteOrigin origin, long issueId, string? body, DateTimeOffset now, CancellationToken ct)
    {
        // A comment that has not been sent yet can wait days for a sign-in, so it matches at any age.
        var since = now - RepeatWindow;
        var recent = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Origin == origin && w.Kind == OwnerWriteKind.Comment && w.IssueId == issueId
                && (w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting || w.Status == OwnerWriteStatus.Running
                    || (w.CreatedAt >= since
                        && (w.Status == OwnerWriteStatus.Done || w.Status == OwnerWriteStatus.Unchanged
                            || (w.Status == OwnerWriteStatus.Failed && (w.Code == OwnerWriteRunner.Interrupted || w.Code == GitHubErrors.Unavailable))))))
            .OrderByDescending(w => w.Id)
            .Select(w => new { w.Id, w.Value })
            .ToListAsync(ct);
        var normalized = NormalizeBody(body);
        return recent.FirstOrDefault(w => NormalizeBody(w.Value) == normalized)?.Id;
    }

    /// <summary>A comment body as the repeat check compares it.</summary>
    public static string NormalizeBody(string? body) => (body ?? "").ReplaceLineEndings("\n").Trim();

    /// <summary>
    /// Wakes the runner and waits up to <paramref name="timeout"/> for every row to settle, then returns how each
    /// stands. Each wait is registered before its row is read again, so a row the runner settles in between is seen
    /// either way.
    /// </summary>
    public async Task<IReadOnlyList<OwnerWriteState>> WaitAsync(IReadOnlyList<long> ids, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var deadline = time.GetUtcNow() + timeout;
        signal.Wake();
        var states = new List<OwnerWriteState>(ids.Count);
        foreach (var id in ids)
            states.Add(await WaitOneAsync(id, deadline, ct));
        return states;
    }

    private async Task<OwnerWriteState> WaitOneAsync(long id, DateTimeOffset deadline, CancellationToken ct)
    {
        while (true)
        {
            var left = deadline - time.GetUtcNow();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var settled = left > TimeSpan.Zero ? waiter.WaitAsync(id, left < PollInterval ? left : PollInterval, stop.Token) : null;
            try
            {
                var state = await ReadAsync(id, ct);
                if (settled is null || !state.Open)
                    return state;
                await settled;
            }
            finally
            {
                // A row that settled before the wait, or a read that threw, ends the wait rather than leave it to run out.
                if (settled is { IsCompleted: false })
                {
                    await stop.CancelAsync();
                    try
                    {
                        await settled;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }
    }

    private async Task<OwnerWriteState> ReadAsync(long id, CancellationToken ct)
    {
        var row = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Id == id)
            .Select(w => new { w.Status, w.Code })
            .SingleAsync(ct);
        return new OwnerWriteState(id, row.Status, row.Code);
    }
}
