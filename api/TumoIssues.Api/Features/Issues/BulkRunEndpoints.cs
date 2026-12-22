using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Issues;

/// <summary>The progress and per-issue results of a bulk GitHub action that runs in the background.</summary>
public sealed class BulkRunEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/bulk-runs/{id:long}", GetAsync);

    private static async Task<IResult> GetAsync(long id, AppDbContext db, CancellationToken ct)
    {
        if (await db.BulkRuns.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct) is not { } run)
            return Results.NotFound();
        var writes = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.BulkRunId == id)
            .OrderBy(w => w.Position)
            .ToListAsync(ct);
        return Results.Ok(Dto(run, writes));
    }

    /// <summary>The run with one result per issue, in request order.</summary>
    public static BulkRunDto Dto(BulkRun run, IEnumerable<OwnerWrite> writes)
    {
        BulkResultDto[] results = [.. writes.OrderBy(w => w.Position).Select(w => new BulkResultDto(w.IssueId, Outcome(w.Status), w.Code))];
        return new BulkRunDto(run.Id, run.Action, run.Total, results.Count(r => r.Outcome != BulkOutcome.Pending), results);
    }

    private static BulkOutcome Outcome(OwnerWriteStatus status) => status switch
    {
        OwnerWriteStatus.Done => BulkOutcome.Done,
        OwnerWriteStatus.Unchanged => BulkOutcome.Unchanged,
        OwnerWriteStatus.Failed => BulkOutcome.Failed,
        OwnerWriteStatus.NotAttempted => BulkOutcome.NotAttempted,
        _ => BulkOutcome.Pending,
    };
}
