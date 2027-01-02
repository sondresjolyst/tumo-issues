using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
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
    private readonly OwnerWriteRequests _queue = new(db, signal, waiter, time);

    /// <summary>
    /// Queues one write and waits up to <see cref="McpToolOptions.WriteWait"/> for it to settle. A comment the agent
    /// already asked for answers with that write instead, see <see cref="OwnerWriteRequests.AddAsync"/>.
    /// </summary>
    public async Task<AgentWriteResult> QueueAsync(OwnerWriteKind kind, long issueId, string? value, CancellationToken ct)
    {
        var queued = await _queue.AddAsync(OwnerWriteOrigin.Agent, issueId, [(kind, value)], ct);
        var state = (await _queue.WaitAsync([.. queued.Select(w => w.Id)], options.Value.WriteWait, ct))[0];
        return Result(state.Id, state.Status, state.Code);
    }

    /// <summary>How an agent's write stands now, or null when no agent write has that ID.</summary>
    public async Task<AgentWriteResult?> GetAsync(long writeId, CancellationToken ct) =>
        await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Id == writeId && w.Origin == OwnerWriteOrigin.Agent)
            .Select(w => new { w.Id, w.Status, w.Code })
            .FirstOrDefaultAsync(ct) is { } row
            ? Result(row.Id, row.Status, row.Code)
            : null;

    private static AgentWriteResult Result(long writeId, OwnerWriteStatus status, string? code) => status switch
    {
        OwnerWriteStatus.Done => new(writeId, "done", null),
        OwnerWriteStatus.Unchanged => new(writeId, "unchanged", null),
        OwnerWriteStatus.Failed or OwnerWriteStatus.NotAttempted => new(writeId, "failed", code),
        OwnerWriteStatus.Waiting => new(writeId, "waitingForSignIn", null),
        _ => new(writeId, "queued", null),
    };
}
