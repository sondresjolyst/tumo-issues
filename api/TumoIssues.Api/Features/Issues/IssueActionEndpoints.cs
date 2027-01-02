using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Features.Issues;

public sealed record PlanRequest(long ColumnId, Priority Priority, string? Note);

public sealed record CommentRequest(string Body);

public sealed record StateRequest(IssueState State);

public sealed record LabelsRequest(string[] Labels);

/// <summary>The answer to a change the runner has not sent yet. <see cref="Status"/> is queued or waitingForSignIn.</summary>
public sealed record QueuedDto(string Status);

/// <summary>The settings of the issue panel's GitHub changes, from the <c>IssueActions</c> section.</summary>
public sealed class IssueActionOptions
{
    /// <summary>How long a comment, state or label change waits for the runner before it answers queued.</summary>
    public TimeSpan WriteWait { get; set; } = TimeSpan.FromSeconds(10);
}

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

/// <summary>
/// What the owner does to an issue. Comments, state and labels go to the owner write runner, which sends them to
/// GitHub as the owner one at a time with the other owner writes and stores GitHub's answer with the rules it fires.
/// The plan never leaves the app.
/// </summary>
public sealed class IssueActionEndpoints : IEndpoint
{
    public const string Queued = "queued";
    public const string WaitingForSignIn = "waitingForSignIn";

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/issues/{id:long}/plan", PlanAsync).WithValidation<PlanRequest>();
        app.MapPost("/api/issues/{id:long}/comments", CommentAsync).WithValidation<CommentRequest>();
        app.MapPost("/api/issues/{id:long}/state", StateAsync).WithValidation<StateRequest>();
        app.MapPut("/api/issues/{id:long}/labels", LabelsAsync).WithValidation<LabelsRequest>();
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
        long id, CommentRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is null)
            return Results.NotFound();
        return await QueueAndAnswerAsync(db, queue, options, id, [(OwnerWriteKind.Comment, request.Body)], ct);
    }

    private static async Task<IResult> StateAsync(
        long id, StateRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is null)
            return Results.NotFound();
        var kind = request.State == IssueState.Closed ? OwnerWriteKind.Close : OwnerWriteKind.Reopen;
        return await QueueAndAnswerAsync(db, queue, options, id, [(kind, null)], ct);
    }

    /// <summary>
    /// Removes the labels the request leaves out and adds the new ones, one write each. GitHub matches label names
    /// ignoring case.
    /// </summary>
    private static async Task<IResult> LabelsAsync(
        long id, LabelsRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is null)
            return Results.NotFound();
        var stored = (await db.Issues.AsNoTracking().Where(i => i.Id == id).Select(i => i.Labels).SingleAsync(ct))
            .Select(l => l.Name.Trim())
            .ToList();
        var wanted = request.Labels.Select(l => l.Trim()).ToList();
        List<(OwnerWriteKind, string?)> writes =
        [
            .. stored.Where(s => !wanted.Contains(s, StringComparer.OrdinalIgnoreCase)).Select(s => (OwnerWriteKind.RemoveLabel, (string?)s)),
            .. wanted.Where(w => !stored.Contains(w, StringComparer.OrdinalIgnoreCase)).Select(w => (OwnerWriteKind.AddLabel, (string?)w)),
        ];
        return await QueueAndAnswerAsync(db, queue, options, id, writes, ct);
    }

    /// <summary>
    /// Queues the writes for the runner and waits up to <see cref="IssueActionOptions.WriteWait"/> for them. When all
    /// went through it answers with the stored issue. A write still in the queue answers <c>queued</c> with 202, and
    /// one that waits for a sign-in answers <c>waitingForSignIn</c> with 202. Both go to GitHub later by themselves.
    /// </summary>
    private static async Task<IResult> QueueAndAnswerAsync(
        AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options, long id,
        List<(OwnerWriteKind, string?)> writes, CancellationToken ct)
    {
        var states = await queue.WaitAsync(await queue.AddAsync(OwnerWriteOrigin.Panel, id, writes, ct), options.Value.WriteWait, ct);
        if (states.Any(s => s.Open))
            return Results.Json(new QueuedDto(Queued), statusCode: StatusCodes.Status202Accepted);
        if (states.FirstOrDefault(s => s.Status is OwnerWriteStatus.Failed or OwnerWriteStatus.NotAttempted) is { } failed)
            return GitHubErrors.ToResult(failed.Code);
        if (states.Any(s => s.Status == OwnerWriteStatus.Waiting))
            return Results.Json(new QueuedDto(WaitingForSignIn), statusCode: StatusCodes.Status202Accepted);
        return await IssueEndpoints.LoadDetailAsync(db, id, ct) is { } detail
            ? Results.Ok(detail)
            : Results.Json(new { code = GitHubErrors.IssueGone }, statusCode: StatusCodes.Status404NotFound);
    }

    private sealed record Target(long RepositoryId, string FullName, int Number);
}
