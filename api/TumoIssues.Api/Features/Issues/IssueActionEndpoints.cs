using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Issues;

public sealed record PlanRequest(long ColumnId, Priority Priority, string? Note);

public sealed record CommentRequest(string Body);

public sealed record StateRequest(IssueState State);

public sealed record LabelsRequest(string[] Labels);

/// <summary>The labels the owner added and removed in the panel. Labels it left alone stay as they are on GitHub.</summary>
public sealed record LabelChangesRequest(string[] Add, string[] Remove);

/// <summary>The answer to a change the runner has not sent yet. <see cref="Status"/> is queued or waitingForSignIn.</summary>
public sealed record QueuedDto(string Status);

/// <summary>
/// The answer to a change that went out, when the stored issue cannot show it: <c>alreadyPosted</c> with the issue for
/// a comment posted a moment ago, or <c>done</c> without it while the issue is not stored the way GitHub has it yet.
/// </summary>
public sealed record SentDto(string Status, IssueDetailDto? Issue);

/// <summary>
/// A panel change for the issue that has not reached GitHub, failed, or reached it a moment ago. <see cref="Status"/>
/// is queued, waitingForSignIn, failed or done, and <see cref="Code"/> says why one failed.
/// </summary>
public sealed record PanelWriteDto(long Id, OwnerWriteKind Kind, string? Value, string Status, string? Code, DateTimeOffset CreatedAt);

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
/// What the owner does to an issue. Comments, state and labels go to the owner write runner, which sends them to
/// GitHub as the owner one at a time with the other owner writes and stores GitHub's answer with the rules it fires.
/// The plan never leaves the app.
/// </summary>
public sealed class IssueActionEndpoints : IEndpoint
{
    public const string Queued = "queued";
    public const string WaitingForSignIn = "waitingForSignIn";
    public const string Failed = "failed";
    public const string AlreadyPosted = "alreadyPosted";
    public const string Done = "done";

    /// <summary>A comment that may have reached GitHub although the write failed, so it is not sent again for a while.</summary>
    public const string CommentMayHavePosted = "commentMayHavePosted";

    /// <summary>How long a failed panel change stays listed, unless the owner sends the same change again.</summary>
    public static readonly TimeSpan FailedShown = TimeSpan.FromDays(1);

    /// <summary>
    /// How long a panel change that reached GitHub stays listed, so a page that opens after it went out, such as after
    /// a sign-in, still sees it land.
    /// </summary>
    public static readonly TimeSpan DoneShown = TimeSpan.FromMinutes(10);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapPut("/api/issues/{id:long}/plan", PlanAsync).WithValidation<PlanRequest>();
        app.MapPost("/api/issues/{id:long}/comments", CommentAsync).WithValidation<CommentRequest>();
        app.MapPost("/api/issues/{id:long}/state", StateAsync).WithValidation<StateRequest>();
        app.MapPut("/api/issues/{id:long}/labels", LabelsAsync).WithValidation<LabelsRequest>();
        app.MapPost("/api/issues/{id:long}/labels/changes", LabelChangesAsync).WithValidation<LabelChangesRequest>();
        app.MapGet("/api/issues/{id:long}/writes", WritesAsync);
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
        long id, CommentRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options,
        ActionServices services, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        return await QueueAndAnswerAsync(db, queue, options, services, target, id, [(OwnerWriteKind.Comment, request.Body)], ct);
    }

    private static async Task<IResult> StateAsync(
        long id, StateRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options,
        ActionServices services, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        var kind = request.State == IssueState.Closed ? OwnerWriteKind.Close : OwnerWriteKind.Reopen;
        return await QueueAndAnswerAsync(db, queue, options, services, target, id, [(kind, null)], ct);
    }

    /// <summary>
    /// Queues one write per label the owner removed, then one per label added, exactly as sent.
    /// </summary>
    private static async Task<IResult> LabelChangesAsync(
        long id, LabelChangesRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options,
        ActionServices services, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        List<(OwnerWriteKind, string?)> writes =
        [
            .. request.Remove.Select(l => (OwnerWriteKind.RemoveLabel, (string?)l.Trim())),
            .. request.Add.Select(l => (OwnerWriteKind.AddLabel, (string?)l.Trim())),
        ];
        return await QueueAndAnswerAsync(db, queue, options, services, target, id, writes, ct);
    }

    /// <summary>
    /// The whole label set, as an older app sends it. It removes the labels the request leaves out and adds the new
    /// ones, one write each, against the labels as they will be once the panel's label changes still on the way have
    /// gone out. GitHub matches label names ignoring case.
    /// </summary>
    private static async Task<IResult> LabelsAsync(
        long id, LabelsRequest request, AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options,
        ActionServices services, CancellationToken ct)
    {
        if (await FindTargetAsync(db, id, ct) is not { } target)
            return Results.NotFound();
        var labels = (await db.Issues.AsNoTracking().Where(i => i.Id == id).Select(i => i.Labels).SingleAsync(ct))
            .Select(l => l.Name.Trim())
            .ToList();
        var onTheWay = await db.OwnerWrites.AsNoTracking()
            .Where(w => w.Origin == OwnerWriteOrigin.Panel && w.IssueId == id
                && (w.Kind == OwnerWriteKind.AddLabel || w.Kind == OwnerWriteKind.RemoveLabel)
                && (w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting || w.Status == OwnerWriteStatus.Running))
            .OrderBy(w => w.Id)
            .Select(w => new { w.Kind, w.Value })
            .ToListAsync(ct);
        foreach (var write in onTheWay)
        {
            labels.RemoveAll(l => string.Equals(l, write.Value?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (write.Kind == OwnerWriteKind.AddLabel && write.Value is not null)
                labels.Add(write.Value.Trim());
        }
        var wanted = request.Labels.Select(l => l.Trim()).ToList();
        List<(OwnerWriteKind, string?)> writes =
        [
            .. labels.Where(s => !wanted.Contains(s, StringComparer.OrdinalIgnoreCase)).Select(s => (OwnerWriteKind.RemoveLabel, (string?)s)),
            .. wanted.Where(w => !labels.Contains(w, StringComparer.OrdinalIgnoreCase)).Select(w => (OwnerWriteKind.AddLabel, (string?)w)),
        ];
        return await QueueAndAnswerAsync(db, queue, options, services, target, id, writes, ct);
    }

    /// <summary>
    /// Queues the writes for the runner and waits up to <see cref="IssueActionOptions.WriteWait"/> for them. A failure
    /// answers with its code. A write still in the queue answers <c>queued</c> with 202, and one that waits for a
    /// sign-in answers <c>waitingForSignIn</c> with 202. Both go to GitHub later by themselves. When all went through
    /// it answers with the stored issue.
    /// </summary>
    private static async Task<IResult> QueueAndAnswerAsync(
        AppDbContext db, OwnerWriteRequests queue, IOptions<IssueActionOptions> options, ActionServices services, Target target, long id,
        List<(OwnerWriteKind, string?)> writes, CancellationToken ct)
    {
        var queued = await queue.AddAsync(OwnerWriteOrigin.Panel, id, writes, ct);
        var states = await queue.WaitAsync([.. queued.Select(w => w.Id)], options.Value.WriteWait, ct);
        var sent = queued.Zip(states).ToList();
        if (sent.FirstOrDefault(s => s.Second.Status is OwnerWriteStatus.Failed or OwnerWriteStatus.NotAttempted) is { Second: not null } failed)
            return GitHubErrors.ToResult(PanelCode(failed.First.Kind, failed.Second.Code));
        if (states.Any(s => s.Open))
            return Results.Json(new QueuedDto(Queued), statusCode: StatusCodes.Status202Accepted);
        if (states.Any(s => s.Status == OwnerWriteStatus.Waiting))
            return Results.Json(new QueuedDto(WaitingForSignIn), statusCode: StatusCodes.Status202Accepted);
        return await AnswerSentAsync(db, services, target, id, queued, ct);
    }

    /// <summary>
    /// The stored issue after the writes went out. When it does not show them, such as when the store of GitHub's
    /// answer failed or GitHub said a removed label was not on the issue, the issue is read from GitHub again. A
    /// comment it still does not show answers <c>done</c> without the issue, so the page loads it again later.
    /// </summary>
    private static async Task<IResult> AnswerSentAsync(
        AppDbContext db, ActionServices services, Target target, long id, IReadOnlyList<QueuedWrite> writes, CancellationToken ct)
    {
        var detail = await IssueEndpoints.LoadDetailAsync(db, id, ct);
        if (detail is not null && !Shows(detail, writes) && writes.Any(w => w.Kind != OwnerWriteKind.Comment))
        {
            await RefreshFromGitHubAsync(db, services, target, ct);
            detail = await IssueEndpoints.LoadDetailAsync(db, id, ct);
        }
        if (detail is null)
            return Results.Json(new { code = GitHubErrors.IssueGone }, statusCode: StatusCodes.Status404NotFound);
        if (!Shows(detail, writes))
            return Results.Ok(new SentDto(Done, null));
        return writes.Any(w => w.Repeated) ? Results.Ok(new SentDto(AlreadyPosted, detail)) : Results.Ok(detail);
    }

    private static bool Shows(IssueDetailDto detail, IReadOnlyList<QueuedWrite> writes) => writes.All(w => w.Kind switch
    {
        OwnerWriteKind.Comment => detail.Comments.Any(c => OwnerWriteRequests.NormalizeBody(c.Body) == OwnerWriteRequests.NormalizeBody(w.Value)),
        OwnerWriteKind.Close => detail.State == IssueState.Closed,
        OwnerWriteKind.Reopen => detail.State == IssueState.Open,
        OwnerWriteKind.AddLabel => detail.Labels.Any(l => SameLabel(l.Name, w.Value)),
        OwnerWriteKind.RemoveLabel => !detail.Labels.Any(l => SameLabel(l.Name, w.Value)),
        _ => true,
    });

    private static bool SameLabel(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Stores the issue as GitHub has it and fires the rules the stored change reports. When the store of GitHub's
    /// answer failed, those rules have not run yet, and ones that did run have the same event keys. A failure here
    /// leaves the stored issue as it was, and the webhook brings the rest.
    /// </summary>
    private static async Task RefreshFromGitHubAsync(AppDbContext db, ActionServices services, Target target, CancellationToken ct)
    {
        GhIssue? fresh;
        try
        {
            fresh = await services.GitHub.GetIssueAsync(target.FullName, target.Number, ct);
        }
        catch (Exception ex) when (ex is GitHubUnavailableException or GitHubConfigurationException or GitHubRepositoryGoneException)
        {
            return;
        }
        if (fresh is null)
            return;
        try
        {
            var queued = await db.RetryOnUniqueViolationAsync(async () =>
            {
                // What a failed try reported is gone with its rollback.
                services.Events.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                await services.Writer.UpsertIssueAsync(fresh, target.RepositoryId, isNew: false, ct);
                var fired = await services.Rules.FireAsync(ct);
                await transaction.CommitAsync(ct);
                return fired;
            });
            if (queued)
                services.OwnerWrites.Wake();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            services.Events.Clear();
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>A failed comment that GitHub may have taken answers so, because it is not sent again for a while.</summary>
    private static string? PanelCode(OwnerWriteKind kind, string? code) =>
        kind == OwnerWriteKind.Comment && code is GitHubErrors.Unavailable or OwnerWriteRunner.Interrupted ? CommentMayHavePosted : code;

    /// <summary>
    /// The panel's changes for the issue that are still on the way to GitHub, and the ones that failed within
    /// <see cref="FailedShown"/> and were not sent again, and the ones that reached GitHub within <see cref="DoneShown"/>,
    /// oldest first.
    /// </summary>
    private static async Task<IResult> WritesAsync(long id, AppDbContext db, TimeProvider time, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var since = now - FailedShown;
        var doneSince = now - DoneShown;
        var panel = db.OwnerWrites.Where(w => w.Origin == OwnerWriteOrigin.Panel && w.IssueId == id);
        var rows = await panel
            .Where(w => w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting || w.Status == OwnerWriteStatus.Running
                || ((w.Status == OwnerWriteStatus.Done || w.Status == OwnerWriteStatus.Unchanged) && w.FinishedAt >= doneSince)
                || ((w.Status == OwnerWriteStatus.Failed || w.Status == OwnerWriteStatus.NotAttempted) && w.FinishedAt >= since
                    && !panel.Any(later => later.Id > w.Id && later.Kind == w.Kind && later.Value == w.Value)))
            .OrderBy(w => w.Id)
            .AsNoTracking()
            .ToListAsync(ct);
        return Results.Ok(rows.Select(w => new PanelWriteDto(
            w.Id,
            w.Kind,
            w.Value,
            w.Status switch
            {
                OwnerWriteStatus.Waiting => WaitingForSignIn,
                OwnerWriteStatus.Failed or OwnerWriteStatus.NotAttempted => Failed,
                OwnerWriteStatus.Done or OwnerWriteStatus.Unchanged => Done,
                _ => Queued,
            },
            w.Status is OwnerWriteStatus.Failed or OwnerWriteStatus.NotAttempted ? PanelCode(w.Kind, w.Code) : null,
            w.CreatedAt)));
    }

    private sealed record Target(long RepositoryId, string FullName, int Number);
}

/// <summary>What the issue actions need to read an issue from GitHub again, store it and fire its rules.</summary>
public sealed class ActionServices(IGitHubAppClient gitHub, IssueWriter writer, RuleEvents events, RuleEngine rules, IOwnerWriteSignal ownerWrites)
{
    public IGitHubAppClient GitHub => gitHub;
    public IssueWriter Writer => writer;
    public RuleEvents Events => events;
    public RuleEngine Rules => rules;
    public IOwnerWriteSignal OwnerWrites => ownerWrites;
}
