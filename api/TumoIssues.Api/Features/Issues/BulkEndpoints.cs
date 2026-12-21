using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Issues;

/// <summary>One action for many issues. <see cref="Label"/> is for the label actions, <see cref="ColumnId"/> for a move.</summary>
public sealed record BulkRequest(long[] IssueIds, string Action, string? Label, long? ColumnId);

public enum BulkOutcome { Done, Unchanged, Failed, NotAttempted }

/// <summary>What happened to one issue. <see cref="Code"/> says why it failed or was not attempted.</summary>
public sealed record BulkResultDto(long IssueId, BulkOutcome Outcome, string? Code);

public static class BulkActions
{
    public const string AddLabel = "addLabel";
    public const string RemoveLabel = "removeLabel";
    public const string Close = "close";
    public const string Move = "move";
    public const string Triage = "triage";

    public static readonly string[] All = [AddLabel, RemoveLabel, Close, Move, Triage];

    public static bool IsLabel(string? action) => action is AddLabel or RemoveLabel;
}

public sealed class BulkRequestValidator : AbstractValidator<BulkRequest>
{
    public const int MaxIssues = 100;

    public BulkRequestValidator(AppDbContext db)
    {
        RuleFor(r => r.IssueIds).Cascade(CascadeMode.Stop)
            .NotNull()
            .Must(ids => ids.Length is >= 1 and <= MaxIssues).WithMessage($"Choose 1 to {MaxIssues} issues.")
            .Must(ids => ids.Distinct().Count() == ids.Length).WithMessage("Each issue may be chosen once.");
        RuleFor(r => r.Action).Must(a => BulkActions.All.Contains(a)).WithMessage("The action is not known.");
        RuleFor(r => r.Label).NotEmpty().MaximumLength(LabelsRequestValidator.MaxLabelLength).When(r => BulkActions.IsLabel(r.Action));
        RuleFor(r => r.ColumnId).Cascade(CascadeMode.Stop)
            .NotNull()
            .MustAsync((id, ct) => db.BoardColumns.AnyAsync(c => c.Id == id, ct)).WithMessage("The column does not exist.")
            .When(r => r.Action == BulkActions.Move);
    }
}

/// <summary>
/// Bulk actions from the lists. GitHub actions run one issue at a time as the owner, and each success is stored at
/// once, so a later failure never loses it. A failure that would hit every issue stops the run, any other fails that
/// issue only. Moves and triage never leave the app and are saved together.
/// </summary>
public sealed partial class BulkEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/issues/bulk", BulkAsync).WithValidation<BulkRequest>();

    private static async Task<IResult> BulkAsync(
        BulkRequest request, AppDbContext db, IGitHubUserClient github, IssueWriter writer, BoardRanks ranks, TimeProvider clock,
        ILogger<BulkEndpoints> logger, CancellationToken ct)
    {
        var ids = request.IssueIds;
        var rows = await (
            from i in Visibility.ListedIssues(db)
            join r in db.Repositories on i.RepositoryId equals r.Id
            where ids.Contains(i.Id)
            select new { i.Id, RepositoryId = r.Id, r.FullName, i.Number, i.State, i.Labels }).AsNoTracking().ToListAsync(ct);
        var targets = rows.ToDictionary(
            r => r.Id,
            r => new Target(r.Id, r.RepositoryId, r.FullName, r.Number, r.State, [.. r.Labels.Select(l => l.Name)]));

        return request.Action switch
        {
            BulkActions.Move => await MoveAsync(ids, request.ColumnId!.Value, targets, db, ranks, ct),
            BulkActions.Triage => await TriageAsync(ids, targets, db, clock, ct),
            _ => Results.Ok(await RunOnGitHubAsync(request, targets, db, github, writer, logger, ct)),
        };
    }

    private static async Task<List<BulkResultDto>> RunOnGitHubAsync(
        BulkRequest request, Dictionary<long, Target> targets, AppDbContext db, IGitHubUserClient github, IssueWriter writer,
        ILogger<BulkEndpoints> logger, CancellationToken ct)
    {
        var results = new List<BulkResultDto>(request.IssueIds.Length);
        string? stoppedBy = null;
        foreach (var id in request.IssueIds)
        {
            if (stoppedBy is not null)
                results.Add(new BulkResultDto(id, BulkOutcome.NotAttempted, stoppedBy));
            else if (!targets.TryGetValue(id, out var target))
                results.Add(new BulkResultDto(id, BulkOutcome.Failed, GitHubErrors.IssueGone));
            else if (IsUnchanged(request, target))
                results.Add(new BulkResultDto(id, BulkOutcome.Unchanged, null));
            else
            {
                try
                {
                    results.Add(new BulkResultDto(id, await ApplyAsync(request, target, db, github, writer, logger, ct), null));
                }
                catch (Exception ex) when (GitHubErrors.CodeOf(ex) is { } code)
                {
                    results.Add(new BulkResultDto(id, BulkOutcome.Failed, code));
                    // Without a token or with GitHub down or rate limited, every later issue would fail the same way.
                    if (code is GitHubErrors.SignInNeeded or GitHubErrors.Unavailable)
                        stoppedBy = code;
                }
            }
        }
        return results;
    }

    /// <summary>What the stored issue already shows needs no GitHub call. GitHub matches label names ignoring case.</summary>
    private static bool IsUnchanged(BulkRequest request, Target target) => request.Action switch
    {
        BulkActions.AddLabel => target.Labels.Contains(request.Label!, StringComparer.OrdinalIgnoreCase),
        BulkActions.RemoveLabel => !target.Labels.Contains(request.Label!, StringComparer.OrdinalIgnoreCase),
        _ => target.State == IssueState.Closed,
    };

    /// <summary>Sends the action to GitHub and stores its answer. GitHub exceptions reach the caller.</summary>
    private static async Task<BulkOutcome> ApplyAsync(
        BulkRequest request, Target target, AppDbContext db, IGitHubUserClient github, IssueWriter writer,
        ILogger<BulkEndpoints> logger, CancellationToken ct)
    {
        Func<Task> store;
        switch (request.Action)
        {
            case BulkActions.AddLabel:
                var added = await github.AddLabelAsync(target.FullName, target.Number, request.Label!, ct);
                store = () => writer.ReplaceLabelsAsync(target.IssueId, added, ct);
                break;
            case BulkActions.RemoveLabel:
                if (await github.RemoveLabelAsync(target.FullName, target.Number, request.Label!, ct) is not { } left)
                    return BulkOutcome.Unchanged;
                store = () => writer.ReplaceLabelsAsync(target.IssueId, left, ct);
                break;
            default:
                // The writer moves a closed issue's plan item to Done.
                var closed = await github.SetStateAsync(target.FullName, target.Number, IssueState.Closed, ct);
                store = () => db.RetryOnUniqueViolationAsync(() => writer.UpsertIssueAsync(closed, target.RepositoryId, createInbox: false, ct));
                break;
        }

        try
        {
            await store();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // GitHub took the action, so it is done. The webhook or the sync brings the stored issue up to date.
            LogLocalWriteFailed(logger, ex.GetType().Name);
            db.ChangeTracker.Clear();
        }
        return BulkOutcome.Done;
    }

    /// <summary>
    /// Puts the cards at the top of the column in the order sent and clears the column a closed card left, like a
    /// move in the panel or on the board.
    /// </summary>
    private static async Task<IResult> MoveAsync(
        long[] ids, long columnId, Dictionary<long, Target> targets, AppDbContext db, BoardRanks ranks, CancellationToken ct)
    {
        var plans = await db.PlanItems.Where(p => ids.Contains(p.IssueId)).ToDictionaryAsync(p => p.IssueId, ct);
        var results = ids.Select(id => new BulkResultDto(
            id,
            !targets.ContainsKey(id) ? BulkOutcome.Failed : plans.GetValueOrDefault(id)?.ColumnId == columnId ? BulkOutcome.Unchanged : BulkOutcome.Done,
            targets.ContainsKey(id) ? null : GitHubErrors.IssueGone)).ToList();
        var moving = results.Where(r => r.Outcome == BulkOutcome.Done).Select(r => r.IssueId).ToList();
        if (moving.Count == 0)
            return Results.Ok(results);

        try
        {
            // Taken before any card changes, because ranking the column again saves.
            var rank = await ranks.TopOfAsync(columnId, ct);
            for (var n = moving.Count - 1; n >= 0; n--)
            {
                if (!plans.TryGetValue(moving[n], out var plan))
                {
                    plan = new PlanItem { IssueId = moving[n], Priority = Priority.Normal };
                    db.PlanItems.Add(plan);
                }
                plan.ColumnId = columnId;
                plan.PreviousColumnId = null;
                plan.Rank = rank;
                if (n > 0)
                    rank = RankKeys.Between(null, rank);
            }
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || UniqueViolationRetry.ConstraintOf(ex) is not null)
        {
            // A card changed meanwhile, or the sync added the same plan at the same moment, so the owner moves them again.
            return Results.Json(new { code = "planConflict" }, statusCode: StatusCodes.Status409Conflict);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.IsForeignKeyViolation(ex))
        {
            // The column was deleted meanwhile, so the owner moves them again.
            return Results.Json(new { code = "boardConflict" }, statusCode: StatusCodes.Status409Conflict);
        }
        return Results.Ok(results);
    }

    /// <summary>Marks every untriaged inbox entry of the issues triaged.</summary>
    private static async Task<IResult> TriageAsync(
        long[] ids, Dictionary<long, Target> targets, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var listed = ids.Where(targets.ContainsKey).ToArray();
        var untriaged = await db.InboxEntries.WithoutHiddenBots(db)
            .Where(e => listed.Contains(e.IssueId) && e.TriagedAt == null)
            .Select(e => e.IssueId)
            .Distinct()
            .ToListAsync(ct);
        if (untriaged.Count > 0)
        {
            var now = clock.GetUtcNow();
            await db.InboxEntries
                .Where(e => untriaged.Contains(e.IssueId) && e.TriagedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.TriagedAt, now), ct);
        }
        return Results.Ok(ids.Select(id => !targets.ContainsKey(id)
            ? new BulkResultDto(id, BulkOutcome.Failed, GitHubErrors.IssueGone)
            : new BulkResultDto(id, untriaged.Contains(id) ? BulkOutcome.Done : BulkOutcome.Unchanged, null)).ToList());
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "GitHub took a bulk action but the local write failed with {ExceptionType}")]
    private static partial void LogLocalWriteFailed(ILogger logger, string exceptionType);

    private sealed record Target(long IssueId, long RepositoryId, string FullName, int Number, IssueState State, string[] Labels);
}
