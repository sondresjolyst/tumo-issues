using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Features.Mcp;

/// <summary>The settings of the MCP tools, from the <c>McpTools</c> section.</summary>
public sealed class McpToolOptions
{
    /// <summary>How long a GitHub write tool waits for the runner before it answers queued.</summary>
    public TimeSpan WriteWait { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// How an agent's write stands. <see cref="Status"/> is done, unchanged, failed, waitingForSignIn or queued, and
/// <see cref="Code"/> says why a write failed.
/// </summary>
public sealed record AgentWriteResult(long WriteId, string Status, string? Code);

/// <summary>
/// Queues the GitHub writes of the MCP tools as owner writes for the runner, so they go to GitHub as the owner one at
/// a time, and waits a short time for the answer.
/// </summary>
public sealed class AgentWrites(AppDbContext db, IOwnerWriteSignal signal, OwnerWriteWaiter waiter, IOptions<McpToolOptions> options, TimeProvider time)
{
    /// <summary>How long a comment counts as a repeat of the same comment on the same issue.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(10);

    private const string Queued = "queued";

    /// <summary>The first key of the per-issue comment lock, kept apart from other two-key advisory locks.</summary>
    private const int CommentLockNamespace = 7_303_001;

    /// <summary>
    /// Queues one write and waits up to <see cref="McpToolOptions.WriteWait"/> for it to settle. A comment the agent
    /// already asked for answers with that write instead, at any age while it is unsent and for
    /// <see cref="RepeatWindow"/> once it settled, so a retry never posts twice. That includes a comment that failed in
    /// a way GitHub may have taken it. An issue that is no longer listed fails at once.
    /// </summary>
    public async Task<AgentWriteResult> QueueAsync(OwnerWriteKind kind, long issueId, string? value, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (kind != OwnerWriteKind.Comment)
            return await WaitAsync(await AddAsync(kind, issueId, value, now, ct), ct);

        // Two identical calls at once would both miss the other's row. The lock makes the later one wait for the
        // earlier one's commit and then find its row.
        long writeId;
        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({CommentLockNamespace}, {(int)(issueId ^ (issueId >> 32))})", ct);
            writeId = await RepeatedCommentAsync(issueId, value, now, ct) ?? await AddAsync(kind, issueId, value, now, ct);
            await transaction.CommitAsync(ct);
        }
        return await WaitAsync(writeId, ct);
    }

    /// <summary>How an agent's write stands now, or null when no agent write has that ID.</summary>
    public async Task<AgentWriteResult?> GetAsync(long writeId, CancellationToken ct) =>
        await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Id == writeId && w.Origin == OwnerWriteOrigin.Agent)
            .Select(w => new { w.Id, w.Status, w.Code })
            .FirstOrDefaultAsync(ct) is { } row
            ? Result(row.Id, row.Status, row.Code)
            : null;

    private async Task<long?> RepeatedCommentAsync(long issueId, string? body, DateTimeOffset now, CancellationToken ct)
    {
        // A comment that has not been sent yet can wait days for a sign-in, so it matches at any age.
        var since = now - RepeatWindow;
        var recent = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Origin == OwnerWriteOrigin.Agent && w.Kind == OwnerWriteKind.Comment && w.IssueId == issueId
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

    private static string NormalizeBody(string? body) => (body ?? "").ReplaceLineEndings("\n").Trim();

    private async Task<long> AddAsync(OwnerWriteKind kind, long issueId, string? value, DateTimeOffset now, CancellationToken ct)
    {
        var listed = await Visibility.ListedIssues(db).AnyAsync(i => i.Id == issueId, ct);
        var write = new OwnerWrite
        {
            Kind = kind,
            IssueId = issueId,
            Value = value,
            Status = listed ? OwnerWriteStatus.Queued : OwnerWriteStatus.Failed,
            Code = listed ? null : GitHubErrors.IssueGone,
            Origin = OwnerWriteOrigin.Agent,
            CreatedAt = now,
            NotBefore = now,
            FinishedAt = listed ? null : now,
        };
        db.OwnerWrites.Add(write);
        await db.SaveChangesAsync(ct);
        return write.Id;
    }

    /// <summary>
    /// Wakes the runner and waits for the row to settle. The wait is registered before the row is read again, so a
    /// row the runner settles in between is seen either way.
    /// </summary>
    private async Task<AgentWriteResult> WaitAsync(long writeId, CancellationToken ct)
    {
        var timeout = options.Value.WriteWait;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var settled = timeout > TimeSpan.Zero ? waiter.WaitAsync(writeId, timeout, stop.Token) : null;
        try
        {
            signal.Wake();
            var result = await ReadAsync(writeId, ct);
            if (settled is null || result.Status != Queued)
                return result;
            await settled;
            return await ReadAsync(writeId, ct);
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

    private async Task<AgentWriteResult> ReadAsync(long writeId, CancellationToken ct)
    {
        var row = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Id == writeId)
            .Select(w => new { w.Status, w.Code })
            .SingleAsync(ct);
        return Result(writeId, row.Status, row.Code);
    }

    private static AgentWriteResult Result(long writeId, OwnerWriteStatus status, string? code) => status switch
    {
        OwnerWriteStatus.Done => new(writeId, "done", null),
        OwnerWriteStatus.Unchanged => new(writeId, "unchanged", null),
        OwnerWriteStatus.Failed or OwnerWriteStatus.NotAttempted => new(writeId, "failed", code),
        OwnerWriteStatus.Waiting => new(writeId, "waitingForSignIn", null),
        _ => new(writeId, Queued, null),
    };
}
