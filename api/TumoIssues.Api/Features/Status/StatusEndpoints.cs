using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Status;

public sealed record StatusDto(DateTimeOffset? LastWebhookAt, DateTimeOffset? LastCatchUpAt);

/// <summary>When the last webhook and the last catch-up sync reached any listed repo, so the app can show stale data.</summary>
public sealed class StatusEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/status", GetAsync);

    private static async Task<IResult> GetAsync(AppDbContext db, CancellationToken ct)
    {
        var states =
            from s in db.SyncStates
            join r in db.Repositories on s.RepositoryId equals r.Id
            where r.RemovedAt == null && !r.Archived && r.HasIssues
            select s;
        var status = await states
            .GroupBy(_ => 1)
            .Select(g => new StatusDto(g.Max(s => s.LastWebhookAt), g.Max(s => s.LastSyncedAt)))
            .SingleOrDefaultAsync(ct);
        return Results.Ok(status ?? new StatusDto(null, null));
    }
}
