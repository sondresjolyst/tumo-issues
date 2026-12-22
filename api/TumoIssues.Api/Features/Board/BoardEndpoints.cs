using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Board;

public sealed record BoardCardDto(
    long IssueId, long RepositoryId, string RepoName, int Number, string Title, IssueState State, Priority Priority,
    IssueLabelDto[] Labels, string AuthorLogin, bool AuthorIsBot, string Rank, PullRequestProgressDto? PullRequests);

/// <summary>How many of an issue's linked pull requests merged, leaving out those closed without merging.</summary>
public sealed record PullRequestProgressDto(int Merged, int Total);

public sealed record BoardLaneDto(long Id, string Name, BoardColumnRole Role, int Total, BoardCardDto[] Cards);

public sealed record BoardDto(BoardLaneDto[] Columns, int OpenCount, int RepoCount);

/// <summary>
/// Where the owner dropped a card: between the two cards they saw, null at a column end. <c>Top</c> puts it above
/// every card in the column, also the ones a filter hides, and leaves the neighbours out.
/// </summary>
public sealed record CardMoveRequest(long ColumnId, long? AboveIssueId, long? BelowIssueId, bool Top = false);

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

    /// <summary>A planned issue with its column.</summary>
    public sealed class ShownCard
    {
        public required PlanItem Plan { get; init; }

        public required Issue Issue { get; init; }
    }

    /// <summary>
    /// The planned issues the board shows, open ones in any column and closed ones only in the Done column
    /// for <see cref="ClosedShownFor"/>.
    /// </summary>
    public static IQueryable<ShownCard> ShownCards(AppDbContext db, IQueryable<Issue> issues, DateTimeOffset closedSince) =>
        from p in db.PlanItems
        join i in issues on p.IssueId equals i.Id
        join c in db.BoardColumns on p.ColumnId equals c.Id
        where i.State == IssueState.Open || (c.Role == BoardColumnRole.Done && i.ClosedAt >= closedSince)
        select new ShownCard { Plan = p, Issue = i };

    private static async Task<IResult> GetAsync([AsParameters] IssueFilterQuery query, AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await LoadAsync(db, clock, query, ct));

    /// <summary>The board for a valid <paramref name="query"/>: every column in order with its cards by rank.</summary>
    public static async Task<BoardDto> LoadAsync(AppDbContext db, TimeProvider clock, IssueFilterQuery query, CancellationToken ct)
    {
        var closedSince = clock.GetUtcNow() - ClosedShownFor;
        var cards = await (
            from s in ShownCards(db, IssueFilters.Apply(Visibility.ListedIssues(db), query), closedSince)
            join r in db.Repositories on s.Issue.RepositoryId equals r.Id
            orderby s.Plan.Rank, s.Plan.IssueId
            select new
            {
                s.Plan.ColumnId,
                s.Issue.Id,
                s.Issue.RepositoryId,
                RepoName = r.Name,
                s.Issue.Number,
                s.Issue.Title,
                s.Issue.State,
                s.Plan.Priority,
                s.Issue.Labels,
                s.Issue.AuthorLogin,
                s.Issue.AuthorIsBot,
                s.Plan.Rank,
            }).AsNoTracking().ToListAsync(ct);
        var progress = await ProgressAsync(db, cards.Select(c => c.Id).ToArray(), ct);
        var columns = await db.BoardColumns.AsNoTracking().OrderBy(c => c.Position).ToListAsync(ct);

        var byColumn = cards.ToLookup(c => c.ColumnId, c => new BoardCardDto(
            c.Id, c.RepositoryId, c.RepoName, c.Number, c.Title, c.State, c.Priority,
            c.Labels.Select(l => new IssueLabelDto(l.Name, l.Color)).ToArray(), c.AuthorLogin, c.AuthorIsBot, c.Rank, progress.GetValueOrDefault(c.Id)));
        var lanes = columns.Select(c =>
        {
            var lane = byColumn[c.Id].ToArray();
            return new BoardLaneDto(c.Id, c.Name, c.Role, lane.Length, lane);
        }).ToArray();
        var open = cards.Where(c => c.State == IssueState.Open).ToList();
        return new BoardDto(lanes, open.Count, open.Select(c => c.RepositoryId).Distinct().Count());
    }

    /// <summary>Progress for the issues that have a linked pull request open, from one grouped query.</summary>
    private static async Task<Dictionary<long, PullRequestProgressDto>> ProgressAsync(AppDbContext db, long[] issueIds, CancellationToken ct)
    {
        var counts = await LinkedPullRequests.For(db)
            .Where(p => issueIds.Contains(p.IssueId))
            .GroupBy(p => p.IssueId)
            .Select(g => new
            {
                IssueId = g.Key,
                Open = g.Count(p => p.State == IssueState.Open),
                Merged = g.Count(p => p.MergedAt != null),
            })
            .ToListAsync(ct);
        return counts.Where(c => c.Open > 0).ToDictionary(c => c.IssueId, c => new PullRequestProgressDto(c.Merged, c.Open + c.Merged));
    }

    private static async Task<IResult> MoveAsync(long issueId, CardMoveRequest request, AppDbContext db, BoardRanks ranks, CancellationToken ct)
    {
        var moved = await MoveCardAsync(db, ranks, issueId, request, ct);
        return moved.Value is { } plan ? Results.Ok(plan) : Outcome.Refusal(moved.Code!);
    }

    /// <summary>
    /// Puts the issue's card between the two neighbours the owner saw, making a card when it has none. Refuses with
    /// <c>notFound</c> for an unknown issue or column, <c>boardConflict</c> when the neighbours no longer hold and
    /// <c>planConflict</c> when the card changed at the same moment.
    /// </summary>
    public static async Task<Outcome<PlanDto>> MoveCardAsync(AppDbContext db, BoardRanks ranks, long issueId, CardMoveRequest request, CancellationToken ct)
    {
        var target = await (
            from i in db.Issues
            join r in db.Repositories on i.RepositoryId equals r.Id
            where i.Id == issueId && !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null
            select i.Id).AnyAsync(ct);
        if (!target || !await db.BoardColumns.AnyAsync(c => c.Id == request.ColumnId, ct))
            return Outcome<PlanDto>.Fail(Outcome.NotFound);
        if (request.AboveIssueId == issueId || request.BelowIssueId == issueId)
            return Outcome<PlanDto>.Fail(Outcome.BoardConflict);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            if (request.Top)
            {
                var first = await db.PlanItems
                    .Where(p => p.ColumnId == request.ColumnId && p.IssueId != issueId)
                    .OrderBy(p => p.Rank).ThenBy(p => p.IssueId)
                    .Select(p => (long?)p.IssueId)
                    .FirstOrDefaultAsync(ct);
                request = request with { AboveIssueId = null, BelowIssueId = first };
            }
            var neighbourIds = new[] { request.AboveIssueId, request.BelowIssueId }.OfType<long>().ToArray();
            var neighbours = await db.PlanItems.Where(p => neighbourIds.Contains(p.IssueId) && p.ColumnId == request.ColumnId).ToListAsync(ct);
            if (neighbours.Count != neighbourIds.Distinct().Count())
                return Outcome<PlanDto>.Fail(Outcome.BoardConflict);
            var above = neighbours.SingleOrDefault(p => p.IssueId == request.AboveIssueId);
            var below = neighbours.SingleOrDefault(p => p.IssueId == request.BelowIssueId);

            if (await RankBetweenAsync(request.ColumnId, above, below, ranks, ct) is not { } rank)
                return Outcome<PlanDto>.Fail(Outcome.BoardConflict);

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
            return Outcome<PlanDto>.Ok(new PlanDto(plan.ColumnId, plan.PreviousColumnId, plan.Priority, plan.Note, plan.Rank));
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || UniqueViolationRetry.ConstraintOf(ex) is not null)
        {
            // A card changed meanwhile, or the sync added the same plan at the same moment, so the owner moves it again.
            return Outcome<PlanDto>.Fail(Outcome.PlanConflict);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.IsForeignKeyViolation(ex))
        {
            // The column was deleted meanwhile, so the owner sees the board as it is now.
            return Outcome<PlanDto>.Fail(Outcome.BoardConflict);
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
