using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Settings;

public sealed record SavedReplyDto(long Id, string Title, string Body, DateTimeOffset UpdatedAt);

public sealed record SavedReplyRequest(string Title, string Body);

public sealed class SavedReplyRequestValidator : AbstractValidator<SavedReplyRequest>
{
    public const int MaxTitle = 80;

    public SavedReplyRequestValidator()
    {
        RuleFor(r => r.Title).Must(t => t?.Trim().Length is >= 1 and <= MaxTitle)
            .WithMessage($"The title must be 1 to {MaxTitle} characters.");
        RuleFor(r => r.Body).NotEmpty().MaximumLength(CommentRequestValidator.MaxBody);
    }
}

/// <summary>The owner's saved replies. Titles are unique ignoring case.</summary>
public sealed class SavedReplyEndpoints : IEndpoint
{
    /// <summary>The unique index on lower("Title"), made in the migration's SQL.</summary>
    private const string TitleIndex = "IX_SavedReplies_Title_Lower";

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/saved-replies", ListAsync);
        app.MapPost("/api/saved-replies", CreateAsync).WithValidation<SavedReplyRequest>();
        app.MapPut("/api/saved-replies/{id:long}", UpdateAsync).WithValidation<SavedReplyRequest>();
        app.MapDelete("/api/saved-replies/{id:long}", DeleteAsync);
    }

    private static SavedReplyDto ToDto(SavedReply r) => new(r.Id, r.Title, r.Body, r.UpdatedAt);

    private static IResult TitleTaken() =>
        Results.Json(new { code = "savedReplyTitleTaken" }, statusCode: StatusCodes.Status409Conflict);

    private static async Task<IResult> ListAsync(AppDbContext db, CancellationToken ct)
    {
        var replies = await db.SavedReplies.AsNoTracking().ToListAsync(ct);
        return Results.Ok(replies.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Id).Select(ToDto));
    }

    private static async Task<IResult> CreateAsync(SavedReplyRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reply = new SavedReply { Title = request.Title.Trim(), Body = request.Body, UpdatedAt = clock.GetUtcNow() };
        db.SavedReplies.Add(reply);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) == TitleIndex)
        {
            return TitleTaken();
        }
        return Results.Json(ToDto(reply), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateAsync(
        long id, SavedReplyRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var reply = await db.SavedReplies.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (reply is null)
            return Results.NotFound();

        reply.Title = request.Title.Trim();
        reply.Body = request.Body;
        reply.UpdatedAt = clock.GetUtcNow();
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) == TitleIndex)
        {
            return TitleTaken();
        }
        return Results.Ok(ToDto(reply));
    }

    /// <summary>
    /// Deletes a saved reply no rule posts. The check runs under the lock rule saves take, so a rule cannot start
    /// using the reply between the check and the delete.
    /// </summary>
    private static async Task<IResult> DeleteAsync(long id, AppDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ColumnEndpoints.LockAsync(db, ct);
        var rule = await db.Rules
            .Where(r => r.Actions.Any(a => a.Kind == RuleActionKind.PostSavedReply && a.SavedReplyId == id))
            .OrderBy(r => r.Id).Select(r => r.Name).FirstOrDefaultAsync(ct);
        if (rule is not null)
            return Results.Json(new { code = "savedReplyInRule", rule }, statusCode: StatusCodes.Status409Conflict);
        if (await db.SavedReplies.Where(r => r.Id == id).ExecuteDeleteAsync(ct) == 0)
            return Results.NotFound();
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }
}
