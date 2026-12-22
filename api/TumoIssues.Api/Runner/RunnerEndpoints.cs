using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>A bulk run that still has issues to go. <see cref="Finished"/> counts the issues that are no longer pending.</summary>
public sealed record BulkRunSummaryDto(long Id, string Action, string? Label, int Total, int Finished);

/// <summary>What the background runner has in hand: rule writes that wait for a sign-in and bulk runs in progress.</summary>
public sealed record RunnerStatusDto(int WaitingForSignIn, BulkRunSummaryDto[] ActiveBulkRuns);

public sealed class RunnerEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/runner", GetAsync);

    private static async Task<IResult> GetAsync(AppDbContext db, CancellationToken ct) => Results.Ok(await LoadStatusAsync(db, ct));

    /// <summary>The rule writes waiting for a sign-in and the bulk runs that still have issues to go.</summary>
    public static async Task<RunnerStatusDto> LoadStatusAsync(AppDbContext db, CancellationToken ct)
    {
        var waiting = await db.OwnerWrites.CountAsync(w => w.Status == OwnerWriteStatus.Waiting && w.Origin == OwnerWriteOrigin.Rule, ct);
        var pending = await db.OwnerWrites
            .Where(w => w.BulkRunId != null
                && (w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting || w.Status == OwnerWriteStatus.Running))
            .GroupBy(w => w.BulkRunId!.Value)
            .Select(g => new { RunId = g.Key, Pending = g.Count() })
            .ToDictionaryAsync(x => x.RunId, x => x.Pending, ct);
        var ids = pending.Keys.ToArray();
        var runs = await db.BulkRuns.AsNoTracking().Where(r => ids.Contains(r.Id)).OrderBy(r => r.Id).ToListAsync(ct);
        return new RunnerStatusDto(
            waiting,
            [.. runs.Select(r => new BulkRunSummaryDto(r.Id, r.Action, r.Label, r.Total, Math.Max(0, r.Total - pending[r.Id])))]);
    }
}
