using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Board;

/// <summary>A board column with the number of cards in it.</summary>
public sealed record BoardColumnDto(long Id, string Name, BoardColumnRole Role, int Position, int CardCount);

public sealed record ColumnNameRequest(string Name);

public sealed record ColumnOrderRequest(long[] Ids);

public sealed class ColumnNameRequestValidator : AbstractValidator<ColumnNameRequest>
{
    public const int MaxName = 40;

    public ColumnNameRequestValidator() =>
        RuleFor(r => r.Name).Must(n => n?.Trim().Length is >= 1 and <= MaxName)
            .WithMessage($"The name must be 1 to {MaxName} characters.");
}

public sealed class ColumnOrderRequestValidator : AbstractValidator<ColumnOrderRequest>
{
    public ColumnOrderRequestValidator() =>
        RuleFor(r => r.Ids).NotEmpty().Must(ids => ids is null || ids.Length <= ColumnEndpoints.MaxColumns)
            .WithMessage($"At most {ColumnEndpoints.MaxColumns} columns.");
}

/// <summary>
/// The owner's columns. Every write runs in one transaction behind an advisory lock, so two writes never
/// both see the same positions or the same count.
/// </summary>
public sealed class ColumnEndpoints : IEndpoint
{
    public const int MaxColumns = 12;

    /// <summary>Held for the length of a column write.</summary>
    private const long LockKey = 7_301_001;

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/board/columns", ListAsync);
        app.MapPost("/api/board/columns", CreateAsync).WithValidation<ColumnNameRequest>();
        app.MapPut("/api/board/columns/order", OrderAsync).WithValidation<ColumnOrderRequest>();
        app.MapPut("/api/board/columns/{id:long}", RenameAsync).WithValidation<ColumnNameRequest>();
        app.MapDelete("/api/board/columns/{id:long}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await ListDtosAsync(db, clock, ct));

    /// <summary>The columns in order with the number of cards the board shows in each.</summary>
    public static async Task<BoardColumnDto[]> ListDtosAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var counts = await (
            from s in BoardEndpoints.ShownCards(db, Visibility.ListedIssues(db), clock.GetUtcNow() - BoardEndpoints.ClosedShownFor)
            group s by s.Plan.ColumnId into g
            select new { ColumnId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.ColumnId, x => x.Count, ct);

        var columns = await db.BoardColumns.AsNoTracking().OrderBy(c => c.Position).ToListAsync(ct);
        return columns.Select(c => new BoardColumnDto(c.Id, c.Name, c.Role, c.Position, counts.GetValueOrDefault(c.Id))).ToArray();
    }

    /// <summary>
    /// Takes the column lock for the rest of the transaction. Rule saves take it too, so a column a rule names
    /// cannot be deleted between the rule's check and its save.
    /// </summary>
    internal static Task<int> LockAsync(AppDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);

    private static Task<bool> NameTakenAsync(AppDbContext db, string name, long? exceptId, CancellationToken ct)
    {
        var lowered = name.ToLower();
        // Matches the lower("Name") unique index, which a string.Equals call would not translate to.
#pragma warning disable CA1862
        return db.BoardColumns.AnyAsync(c => c.Name.ToLower() == lowered && c.Id != exceptId, ct);
#pragma warning restore CA1862
    }

    /// <summary>The name of a rule that moves cards to the column, or null when none does.</summary>
    private static Task<string?> RuleUsingAsync(AppDbContext db, long columnId, CancellationToken ct) =>
        db.Rules.Where(r => r.Actions.Any(a => a.Kind == RuleActionKind.MoveToColumn && a.ColumnId == columnId))
            .OrderBy(r => r.Id).Select(r => r.Name).FirstOrDefaultAsync(ct);

    private static IResult Conflict(string code) => Results.Json(new { code }, statusCode: StatusCodes.Status409Conflict);

    private static async Task<IResult> CreateAsync(ColumnNameRequest request, AppDbContext db, CancellationToken ct)
    {
        var name = request.Name.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var columns = await db.BoardColumns.OrderBy(c => c.Position).ToListAsync(ct);
        if (columns.Count >= MaxColumns)
            return Conflict("columnLimit");
        if (await NameTakenAsync(db, name, null, ct))
            return Conflict("columnNameTaken");

        // The new column takes the place of Done, which moves up behind it.
        var done = columns.Single(c => c.Role == BoardColumnRole.Done);
        var created = new BoardColumn { Name = name, Position = done.Position, Role = BoardColumnRole.None };
        foreach (var column in columns.Where(c => c.Position >= done.Position))
            column.Position++;
        db.BoardColumns.Add(created);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) is not null)
        {
            return Conflict("columnNameTaken");
        }
        await transaction.CommitAsync(ct);
        return Results.Json(new BoardColumnDto(created.Id, created.Name, created.Role, created.Position, 0), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> RenameAsync(long id, ColumnNameRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var name = request.Name.Trim();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var column = await db.BoardColumns.SingleOrDefaultAsync(c => c.Id == id, ct);
        if (column is null)
            return Results.NotFound();
        if (await NameTakenAsync(db, name, id, ct))
            return Conflict("columnNameTaken");

        column.Name = name;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) is not null)
        {
            return Conflict("columnNameTaken");
        }
        await transaction.CommitAsync(ct);
        return Results.Ok((await ListDtosAsync(db, clock, ct)).Single(c => c.Id == id));
    }

    private static async Task<IResult> OrderAsync(ColumnOrderRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var columns = await db.BoardColumns.ToListAsync(ct);
        if (request.Ids.Length != columns.Count || !request.Ids.Order().SequenceEqual(columns.Select(c => c.Id).Order()))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["ids"] = ["The list must name every column exactly once."],
            });
        }

        for (var i = 0; i < request.Ids.Length; i++)
            columns.Single(c => c.Id == request.Ids[i]).Position = i;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(await ListDtosAsync(db, clock, ct));
    }

    private static async Task<IResult> DeleteAsync(long id, long? moveTo, AppDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, ct);
        var columns = await db.BoardColumns.OrderBy(c => c.Position).ToListAsync(ct);
        var column = columns.SingleOrDefault(c => c.Id == id);
        if (column is null)
            return Results.NotFound();
        if (column.Role != BoardColumnRole.None)
            return Conflict("columnLocked");
        if (await RuleUsingAsync(db, id, ct) is { } rule)
            return Results.Json(new { code = "columnInRule", rule }, statusCode: StatusCodes.Status409Conflict);
        if (moveTo is not { } targetId || targetId == id || columns.All(c => c.Id != targetId))
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["moveTo"] = ["Pick another existing column to move the cards to."],
            });
        }

        try
        {
            // The moved cards join the target's own in one run, so the whole column gets fresh evenly spread keys.
            var inTarget = await db.PlanItems.Where(p => p.ColumnId == targetId).OrderBy(p => p.Rank).ThenBy(p => p.IssueId).ToListAsync(ct);
            var moving = await db.PlanItems.Where(p => p.ColumnId == id).OrderBy(p => p.Rank).ThenBy(p => p.IssueId).ToListAsync(ct);
            var keys = RankKeys.Sequence(inTarget.Count + moving.Count);
            var all = inTarget.Concat(moving).ToList();
            for (var i = 0; i < all.Count; i++)
                all[i].Rank = keys[i];
            foreach (var card in moving)
                card.ColumnId = targetId;
            await db.SaveChangesAsync(ct);

            await db.PlanItems.Where(p => p.PreviousColumnId == id).ExecuteUpdateAsync(s => s.SetProperty(p => p.PreviousColumnId, targetId), ct);
            db.BoardColumns.Remove(column);
            var position = 0;
            foreach (var remaining in columns.Where(c => c.Id != id))
                remaining.Position = position++;
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A card changed while its column was being emptied, so the owner deletes again.
            return Conflict("boardConflict");
        }
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }
}
