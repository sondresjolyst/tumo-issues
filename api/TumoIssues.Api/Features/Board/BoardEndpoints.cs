using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Board;

public sealed record BoardCardDto(
    long IssueId, long RepositoryId, string RepoName, int Number, string Title, IssueState State, Priority Priority,
    IssueLabelDto[] Labels, string AuthorLogin, bool AuthorIsBot, string Rank);

public sealed record BoardLaneDto(long Id, string Name, BoardColumnRole Role, int Total, BoardCardDto[] Cards);

public sealed record BoardDto(BoardLaneDto[] Columns, int OpenCount, int RepoCount);

/// <summary>Where the owner dropped a card: between the two cards they saw, null at a column end.</summary>
public sealed record CardMoveRequest(long ColumnId, long? AboveIssueId, long? BelowIssueId);

/// <summary>The board: open planned issues by column, and the owner's drag and drop moves.</summary>
public sealed class BoardEndpoints : IEndpoint
{
    /// <summary>How long a closed issue stays on the board in the Done column.</summary>
    public static readonly TimeSpan ClosedShownFor = TimeSpan.FromDays(14);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/board", GetAsync).WithValidation<IssueFilterQuery>();
        app.MapPut("/api/board/cards/{issueId:long}", MoveAsync);
    }

    private static async Task<IResult> GetAsync([AsParameters] IssueFilterQuery query, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var closedSince = clock.GetUtcNow() - ClosedShownFor;
        var cards = await (
            from p in db.PlanItems
            join i in IssueFilters.Apply(Visibility.ListedIssues(db), query) on p.IssueId equals i.Id
            join r in db.Repositories on i.RepositoryId equals r.Id
            join c in db.BoardColumns on p.ColumnId equals c.Id
            where i.State == IssueState.Open || (c.Role == BoardColumnRole.Done && i.ClosedAt >= closedSince)
            orderby p.Rank, p.IssueId
            select new
            {
                p.ColumnId,
                i.Id,
                i.RepositoryId,
                RepoName = r.Name,
                i.Number,
                i.Title,
                i.State,
                p.Priority,
                i.Labels,
                i.AuthorLogin,
                i.AuthorIsBot,
                p.Rank,
            }).AsNoTracking().ToListAsync(ct);
        var columns = await db.BoardColumns.AsNoTracking().OrderBy(c => c.Position).ToListAsync(ct);

        var byColumn = cards.ToLookup(c => c.ColumnId, c => new BoardCardDto(
            c.Id, c.RepositoryId, c.RepoName, c.Number, c.Title, c.State, c.Priority,
            c.Labels.Select(l => new IssueLabelDto(l.Name, l.Color)).ToArray(), c.AuthorLogin, c.AuthorIsBot, c.Rank));
        var lanes = columns.Select(c =>
        {
            var lane = byColumn[c.Id].ToArray();
            return new BoardLaneDto(c.Id, c.Name, c.Role, lane.Length, lane);
        }).ToArray();
        var open = cards.Where(c => c.State == IssueState.Open).ToList();
        return Results.Ok(new BoardDto(lanes, open.Count, open.Select(c => c.RepositoryId).Distinct().Count()));
    }

    private static IResult Conflict(string code) => Results.Json(new { code }, statusCode: StatusCodes.Status409Conflict);

    private static async Task<IResult> MoveAsync(long issueId, CardMoveRequest request, AppDbContext db, BoardRanks ranks, CancellationToken ct)
    {
        var target = await (
            from i in db.Issues
            join r in db.Repositories on i.RepositoryId equals r.Id
            where i.Id == issueId && !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null
            select i.Id).AnyAsync(ct);
        if (!target || !await db.BoardColumns.AnyAsync(c => c.Id == request.ColumnId, ct))
            return Results.NotFound();
        if (request.AboveIssueId == issueId || request.BelowIssueId == issueId)
            return Conflict("boardConflict");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            var neighbourIds = new[] { request.AboveIssueId, request.BelowIssueId }.OfType<long>().ToArray();
            var neighbours = await db.PlanItems.Where(p => neighbourIds.Contains(p.IssueId) && p.ColumnId == request.ColumnId).ToListAsync(ct);
            if (neighbours.Count != neighbourIds.Distinct().Count())
                return Conflict("boardConflict");
            var above = neighbours.SingleOrDefault(p => p.IssueId == request.AboveIssueId);
            var below = neighbours.SingleOrDefault(p => p.IssueId == request.BelowIssueId);

            if (await RankBetweenAsync(request.ColumnId, above, below, ranks, ct) is not { } rank)
                return Conflict("boardConflict");

            var plan = await db.PlanItems.SingleOrDefaultAsync(p => p.IssueId == issueId, ct);
            if (plan is null)
            {
                plan = new PlanItem { IssueId = issueId };
                db.PlanItems.Add(plan);
            }
            if (plan.ColumnId != request.ColumnId)
                plan.PreviousColumnId = null;
            plan.ColumnId = request.ColumnId;
            plan.Rank = rank;
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Results.Ok(new PlanDto(plan.ColumnId, plan.PreviousColumnId, plan.Priority, plan.Note, plan.Rank));
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || UniqueViolationRetry.ConstraintOf(ex) is not null)
        {
            // A card changed meanwhile, or the sync added the same plan at the same moment, so the owner moves it again.
            return Conflict("planConflict");
        }
    }

    /// <summary>
    /// A key between the two neighbours, null meaning that end of the column. Equal or crossed keys get the column
    /// ranked again once, and keys still crossed after that mean the owner saw an order that no longer holds.
    /// </summary>
    private static async Task<string?> RankBetweenAsync(long columnId, PlanItem? above, PlanItem? below, BoardRanks ranks, CancellationToken ct)
    {
        if (above is null && below is null)
            return await ranks.BottomOfAsync(columnId, ct);

        if (TryBetween(above, below) is { } rank)
            return rank;
        // The neighbours are tracked, so the fresh keys show up on them.
        await ranks.RebalanceAsync(columnId, ct);
        return TryBetween(above, below);
    }

    private static string? TryBetween(PlanItem? above, PlanItem? below)
    {
        try
        {
            return RankKeys.Between(above?.Rank, below?.Rank);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
