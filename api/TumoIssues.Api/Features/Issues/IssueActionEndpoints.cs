using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Issues;

public sealed record PlanRequest(long ColumnId, Priority Priority, string? Note);

public sealed record CommentRequest(string Body);

public sealed record StateRequest(IssueState State);

public sealed record LabelsRequest(string[] Labels);

/// <summary>The labels the owner added and removed in the panel. Labels it left alone stay as they are on GitHub.</summary>
public sealed record LabelChangesRequest(string[] Add, string[] Remove);

public sealed class PlanRequestValidator : AbstractValidator<PlanRequest>
{
    public const int MaxNote = 4000;

    public PlanRequestValidator(AppDbContext db)
    {
        RuleFor(r => r.ColumnId).MustAsync((id, ct) => db.BoardColumns.AnyAsync(c => c.Id == id, ct))
            .WithMessage("The column does not exist.");
        RuleFor(r => r.Priority).IsInEnum();
        RuleFor(r => r.Note).MaximumLength(MaxNote);
    }
}

public sealed class CommentRequestValidator : AbstractValidator<CommentRequest>
{
    public const int MaxBody = 65536;

    public CommentRequestValidator() => RuleFor(r => r.Body).NotEmpty().MaximumLength(MaxBody);
}

public sealed class StateRequestValidator : AbstractValidator<StateRequest>
{
    public StateRequestValidator() => RuleFor(r => r.State).IsInEnum();
}

public sealed class LabelsRequestValidator : AbstractValidator<LabelsRequest>
{
    public const int MaxLabels = 100;
    public const int MaxLabelLength = 50;

    public LabelsRequestValidator()
    {
        RuleFor(r => r.Labels).NotNull().Must(l => l is null || l.Length <= MaxLabels).WithMessage($"At most {MaxLabels} labels.");
        RuleForEach(r => r.Labels).NotEmpty().MaximumLength(MaxLabelLength);
    }
}

public sealed class LabelChangesRequestValidator : AbstractValidator<LabelChangesRequest>
{
    public LabelChangesRequestValidator()
    {
        RuleFor(r => r.Add).NotNull();
        RuleFor(r => r.Remove).NotNull();
        RuleFor(r => r).Must(r => r.Add is null || r.Remove is null || r.Add.Length + r.Remove.Length is > 0 and <= LabelsRequestValidator.MaxLabels)
            .WithMessage($"Change from 1 to {LabelsRequestValidator.MaxLabels} labels.");
        RuleForEach(r => r.Add).NotEmpty().MaximumLength(LabelsRequestValidator.MaxLabelLength);
        RuleForEach(r => r.Remove).NotEmpty().MaximumLength(LabelsRequestValidator.MaxLabelLength);
    }
}

/// <summary>
/// What the owner does to an issue. Comments, state and labels go to GitHub as the owner, and GitHub's answer is
/// stored right away so the page shows it before the webhook arrives, together with the rules it fires. The plan
/// never leaves the app.
/// </summary>
public sealed partial class IssueActionEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/issues/{id:long}/plan", PlanAsync).WithValidation<PlanRequest>();
        app.MapPost("/api/issues/{id:long}/comments", CommentAsync).WithValidation<CommentRequest>();
        app.MapPost("/api/issues/{id:long}/state", StateAsync).WithValidation<StateRequest>();
        app.MapPut("/api/issues/{id:long}/labels", LabelsAsync).WithValidation<LabelsRequest>();
        app.MapPost("/api/issues/{id:long}/labels/changes", LabelChangesAsync).WithValidation<LabelChangesRequest>();
    }

    /// <summary>The issue's repository and number, null for a pull request, a deleted issue or one in a removed repository.</summary>
    private static Task<Target?> FindTargetAsync(AppDbContext db, long id, CancellationToken ct) => (
        from i in db.Issues
        join r in db.Repositories on i.RepositoryId equals r.Id
        where i.Id == id && !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null
        select new Target(r.Id, r.FullName, i.Number)).SingleOrDefaultAsync(ct);

    private static async Task<IResult> PlanAsync(long id, PlanRequest request, AppDbContext db, BoardRanks ranks, CancellationToken ct)
    {
        var saved = await SavePlanAsync(db, ranks, id, request, ct);
        return saved.Value is { } plan ? Results.Ok(plan) : Outcome.Refusal(saved.Code!);
    }

    /// <summary>
    /// Saves the plan of a valid <paramref name="request"/>. A new card or a changed column goes to the top of the
    /// column, and an empty note clears it. Refuses with <c>notFound</c> for an issue that is not listed and
    /// <c>planConflict</c> when the plan or its column changed at the same moment.
    /// </summary>
    public static async Task<Outcome<PlanDto>> SavePlanAsync(AppDbContext db, BoardRanks ranks, long issueId, PlanRequest request, CancellationToken ct)
    {
        if (await FindTargetAsync(db, issueId, ct) is null)
            return Outcome<PlanDto>.Fail(Outcome.NotFound);

        var plan = await db.PlanItems.SingleOrDefaultAsync(p => p.IssueId == issueId, ct);
        // A new plan item counts as a changed column, so both go to the top of the chosen column.
        if (plan is null || plan.ColumnId != request.ColumnId)
        {
            var rank = await ranks.TopOfAsync(request.ColumnId, ct);
            if (plan is null)
            {
                plan = new PlanItem { IssueId = issueId };
                db.PlanItems.Add(plan);
            }
            plan.PreviousColumnId = null;
            plan.ColumnId = request.ColumnId;
            plan.Rank = rank;
        }
        plan.Priority = request.Priority;
        plan.Note = string.IsNullOrEmpty(request.Note) ? null : request.Note;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || UniqueViolationRetry.ConstraintOf(ex) is not null)
        {
            // The plan changed meanwhile, or its first save raced with the sync adding the same plan, so the owner saves again.
            return Outcome<PlanDto>.Fail(Outcome.PlanConflict);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.IsForeignKeyViolation(ex))
        {
            // The column was deleted meanwhile, so the owner saves again.
            return Outcome<PlanDto>.Fail(Outcome.PlanConflict);
        }
        return Outcome<PlanDto>.Ok(new PlanDto(plan.ColumnId, plan.PreviousColumnId, plan.Priority, plan.Note, plan.Rank));
    }

    private static async Task<IResult> CommentAsync(
        long id, CommentRequest request, AppDbContext db, IGitHubUserClient github, IssueWriter writer,
        RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites, ILogger<IssueActionEndpoints> logger, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        GhComment comment;
        try
        {
            comment = await github.CommentAsync(target.FullName, target.Number, request.Body, ct);
        }
        catch (Exception ex) when (GitHubErrors.ToResult(ex) is { } result)
        {
            return result;
        }

        try
        {
            await StoreAsync(db, events, rules, ownerWrites, () => writer.UpsertCommentAsync(comment, id, isNew: true, ct),
                e => e.CommentId == comment.Id, ct);
            var stored = await db.Comments
                .Where(c => c.Id == comment.Id)
                .Select(c => new CommentDto(c.Id, c.AuthorLogin, c.AuthorIsBot, c.Body, c.CreatedAt))
                .SingleAsync(ct);
            return Results.Json(stored, statusCode: StatusCodes.Status201Created);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // GitHub's own answer is the comment, so the shape stays the same when the store failed.
            var answered = Results.Json(
                new CommentDto(comment.Id, comment.User?.Login ?? "ghost", string.Equals(comment.User?.Type, "Bot", StringComparison.Ordinal), comment.Body ?? "", comment.CreatedAt),
                statusCode: StatusCodes.Status201Created);
            return await AfterLocalFailureAsync(ex, id, db, logger, _ => answered, ct);
        }
    }

    private static async Task<IResult> StateAsync(
        long id, StateRequest request, AppDbContext db, IGitHubUserClient github, IssueWriter writer,
        RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites, ILogger<IssueActionEndpoints> logger, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        GhIssue issue;
        try
        {
            issue = await github.SetStateAsync(target.FullName, target.Number, request.State, ct);
        }
        catch (Exception ex) when (GitHubErrors.ToResult(ex) is { } result)
        {
            return result;
        }
        return await StoreAndReadAsync(issue, target, id, db, writer, events, rules, ownerWrites, logger, _ => false, ct);
    }

    private static async Task<IResult> LabelsAsync(
        long id, LabelsRequest request, AppDbContext db, IGitHubUserClient github, IssueWriter writer,
        RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites, ILogger<IssueActionEndpoints> logger, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        GhIssue issue;
        try
        {
            issue = await github.SetLabelsAsync(target.FullName, target.Number, request.Labels, ct);
        }
        catch (Exception ex) when (GitHubErrors.ToResult(ex) is { } result)
        {
            return result;
        }
        return await StoreAndReadAsync(issue, target, id, db, writer, events, rules, ownerWrites, logger,
            e => e.Trigger == RuleTrigger.LabelAdded && request.Labels.Any(l => string.Equals(l.Trim(), e.Label?.Trim(), StringComparison.OrdinalIgnoreCase)), ct);
    }

    /// <summary>
    /// Removes, then adds, each named label on GitHub, and stores the labels GitHub answers last. When GitHub refuses
    /// one, the labels it answered for the changes before it are stored before the refusal is answered.
    /// </summary>
    private static async Task<IResult> LabelChangesAsync(
        long id, LabelChangesRequest request, AppDbContext db, IGitHubUserClient github, IssueWriter writer,
        RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites, ILogger<IssueActionEndpoints> logger, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        IReadOnlyList<GhLabel>? labels = null;
        IResult? refused = null;
        try
        {
            foreach (var label in request.Remove)
                labels = await github.RemoveLabelAsync(target.FullName, target.Number, label.Trim(), ct) ?? labels;
            foreach (var label in request.Add)
                labels = await github.AddLabelAsync(target.FullName, target.Number, label.Trim(), ct);
        }
        catch (Exception ex) when (GitHubErrors.ToResult(ex) is { } result)
        {
            if (labels is null)
                return result;
            refused = result;
        }
        try
        {
            if (labels is not null)
            {
                await StoreAsync(db, events, rules, ownerWrites, () => writer.ReplaceLabelsAsync(id, labels, ct),
                    e => e.Trigger == RuleTrigger.LabelAdded && request.Add.Any(l => string.Equals(l.Trim(), e.Label?.Trim(), StringComparison.OrdinalIgnoreCase)), ct);
            }
            if (refused is not null)
                return refused;
            return await IssueEndpoints.LoadDetailAsync(db, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return refused ?? await AfterLocalFailureAsync(ex, id, db, logger, detail => Results.Ok(detail), ct);
        }
    }

    private static async Task<IResult> StoreAndReadAsync(
        GhIssue issue, Target target, long id, AppDbContext db, IssueWriter writer, RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites,
        ILogger<IssueActionEndpoints> logger, Predicate<RuleEvent> own, CancellationToken ct)
    {
        try
        {
            await StoreAsync(db, events, rules, ownerWrites, () => writer.UpsertIssueAsync(issue, target.RepositoryId, isNew: false, ct), own, ct);
            return await IssueEndpoints.LoadDetailAsync(db, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await AfterLocalFailureAsync(ex, id, db, logger, detail => Results.Ok(detail), ct);
        }
    }

    /// <summary>
    /// Stores GitHub's answer and runs the rules it fires in one transaction, then wakes the runner when they queued
    /// GitHub writes. The owner's own change, picked by <paramref name="own"/>, is never taken as a rule write's echo.
    /// </summary>
    private static async Task StoreAsync(
        AppDbContext db, RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites, Func<Task> store, Predicate<RuleEvent> own, CancellationToken ct)
    {
        var queued = await db.RetryOnUniqueViolationAsync(async () =>
        {
            // What a failed try reported is gone with its rollback.
            events.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await store();
            events.MarkAnswered(own);
            var fired = await rules.FireAsync(ct);
            await transaction.CommitAsync(ct);
            return fired;
        });
        if (queued)
            ownerWrites.Wake();
    }

    /// <summary>
    /// GitHub took the action but the local write failed, for example because a webhook removed the issue at the same
    /// moment. The webhook or the sync brings the rest up to date, so the answer is built from the stored issue, or is 404 when it is gone.
    /// </summary>
    private static async Task<IResult> AfterLocalFailureAsync(
        Exception failure, long id, AppDbContext db, ILogger<IssueActionEndpoints> logger, Func<IssueDetailDto, IResult> answer, CancellationToken ct)
    {
        LogLocalWriteFailed(logger, failure.GetType().Name);
        db.ChangeTracker.Clear();
        return await IssueEndpoints.LoadDetailAsync(db, id, ct) is { } detail
            ? answer(detail)
            : Results.Json(new { code = "issueGone" }, statusCode: StatusCodes.Status404NotFound);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub took an owner action but the local write failed with {ExceptionType}")]
    private static partial void LogLocalWriteFailed(ILogger logger, string exceptionType);

    private sealed record Target(long RepositoryId, string FullName, int Number);
}
