using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Board;

/// <summary>A board column with the number of cards in it.</summary>
public sealed record BoardColumnDto(long Id, string Name, BoardColumnRole Role, int Position, int CardCount);

public sealed class ColumnEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/board/columns", ListAsync);

    private static async Task<IResult> ListAsync(AppDbContext db, CancellationToken ct)
    {
        var listed = db.Repositories.Where(r => r.RemovedAt == null && !r.Archived && r.HasIssues).Select(r => r.Id);
        var counts = await (
            from p in db.PlanItems
            join i in db.Issues on p.IssueId equals i.Id
            where !i.IsPullRequest && i.DeletedAt == null && listed.Contains(i.RepositoryId)
            group p by p.ColumnId into g
            select new { ColumnId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.ColumnId, x => x.Count, ct);

        var columns = await db.BoardColumns.OrderBy(c => c.Position).ToListAsync(ct);
        return Results.Ok(columns.Select(c => new BoardColumnDto(c.Id, c.Name, c.Role, c.Position, counts.GetValueOrDefault(c.Id))).ToArray());
    }
}
