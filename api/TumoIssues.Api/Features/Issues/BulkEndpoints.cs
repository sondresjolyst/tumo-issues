using FluentValidation;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Features.Issues;

/// <summary>One action for many issues. <see cref="Label"/> is for the label actions, <see cref="ColumnId"/> for a move.</summary>
public sealed record BulkRequest(long[] IssueIds, string Action, string? Label, long? ColumnId);

/// <summary>What became of one issue. <see cref="Pending"/> is a GitHub write still queued or running.</summary>
public enum BulkOutcome { Done, Unchanged, Failed, NotAttempted, Pending }

/// <summary>What happened to one issue. <see cref="Code"/> says why it failed or was not attempted.</summary>
public sealed record BulkResultDto(long IssueId, BulkOutcome Outcome, string? Code);

/// <summary>
/// A bulk action and its results in request order. <see cref="Id"/> is the background run of a GitHub action, null
/// for a move or triage, which are final at once. <see cref="Finished"/> counts the results that are not pending.
/// </summary>
public sealed record BulkRunDto(long? Id, string Action, int Total, int Finished, BulkResultDto[] Results);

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
    public const int MaxIssues = 1000;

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
/// Bulk actions from the lists. A GitHub action is stored as a <see cref="BulkRun"/> with one <see cref="OwnerWrite"/>
/// per issue, and the runner sends the writes as the owner one at a time. The answer comes at once and the app follows
/// the run. Moves and triage never leave the app, so they are saved together and answered final.
/// </summary>
public sealed class BulkEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) =>
        app.MapPost("/api/issues/bulk", BulkAsync).WithValidation<BulkRequest>();

    private static async Task<IResult> BulkAsync(
        BulkRequest request, AppDbContext db, IOwnerWriteSignal ownerWrites, BoardRanks ranks, TimeProvider clock, CancellationToken ct)
    {
        var started = await StartAsync(request, db, ownerWrites, ranks, clock, ct);
        return started.Value switch
        {
            { Id: { } runId } run => Results.Accepted($"/api/bulk-runs/{runId}", run),
            { } final => Results.Ok(final),
            _ => Outcome.Refusal(started.Code!),
        };
    }

    /// <summary>
    /// Runs a valid <paramref name="request"/>. A GitHub action answers its new run, a move or triage answers final
    /// results. A move refuses with <c>planConflict</c> or <c>boardConflict</c> when the cards or the column changed
    /// at the same moment.
    /// </summary>
    public static async Task<Outcome<BulkRunDto>> StartAsync(
        BulkRequest request, AppDbContext db, IOwnerWriteSignal ownerWrites, BoardRanks ranks, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ids = request.IssueIds;
        var rows = await Visibility.ListedIssues(db)
            .Where(i => ids.Contains(i.Id))
            .Select(i => new { i.Id, i.State, i.Labels })
            .AsNoTracking()
            .ToListAsync(ct);
        var targets = rows.ToDictionary(r => r.Id, r => new Target(r.State, [.. r.Labels.Select(l => l.Name)]));

        return request.Action switch
        {
            BulkActions.Move => await MoveAsync(request, targets, db, ranks, ct),
            BulkActions.Triage => await TriageAsync(request, targets, db, clock, ct),
            _ => await QueueAsync(request, targets, db, ownerWrites, clock, ct),
        };
    }

    /// <summary>
    /// Stores the run with one write per issue in request order. An issue no longer listed fails at once, and one the
    /// stored issue already shows done needs no GitHub call. The runner checks the stored issue again when it gets there.
    /// </summary>
    private static async Task<Outcome<BulkRunDto>> QueueAsync(
        BulkRequest request, Dictionary<long, Target> targets, AppDbContext db, IOwnerWriteSignal ownerWrites, TimeProvider clock,
        CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var run = new BulkRun { Action = request.Action, Label = request.Label, Total = request.IssueIds.Length, CreatedAt = now };
        var kind = request.Action switch
        {
            BulkActions.AddLabel => OwnerWriteKind.AddLabel,
            BulkActions.RemoveLabel => OwnerWriteKind.RemoveLabel,
            _ => OwnerWriteKind.Close,
        };
        var writes = request.IssueIds.Select((id, position) =>
        {
            var (status, code) = !targets.TryGetValue(id, out var target) ? (OwnerWriteStatus.Failed, GitHubErrors.IssueGone)
                : IsUnchanged(request, target) ? (OwnerWriteStatus.Unchanged, null)
                : (OwnerWriteStatus.Queued, (string?)null);
            return new OwnerWrite
            {
                Kind = kind,
                IssueId = id,
                Value = BulkActions.IsLabel(request.Action) ? request.Label : null,
                Status = status,
                Origin = OwnerWriteOrigin.Bulk,
                Code = code,
                Position = position,
                CreatedAt = now,
                NotBefore = now,
                FinishedAt = status == OwnerWriteStatus.Queued ? null : now,
            };
        }).ToList();

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            db.BulkRuns.Add(run);
            await db.SaveChangesAsync(ct);
            foreach (var write in writes)
                write.BulkRunId = run.Id;
            db.OwnerWrites.AddRange(writes);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        if (writes.Any(w => w.Status == OwnerWriteStatus.Queued))
            ownerWrites.Wake();
        return Outcome<BulkRunDto>.Ok(BulkRunEndpoints.Dto(run, writes));
    }

    /// <summary>What the stored issue already shows needs no GitHub call. GitHub matches label names ignoring case.</summary>
    private static bool IsUnchanged(BulkRequest request, Target target) => request.Action switch
    {
        BulkActions.AddLabel => target.Labels.Contains(request.Label!, StringComparer.OrdinalIgnoreCase),
        BulkActions.RemoveLabel => !target.Labels.Contains(request.Label!, StringComparer.OrdinalIgnoreCase),
        _ => target.State == IssueState.Closed,
    };

    /// <summary>The answer to an action that ends within the request, so every result is final.</summary>
    private static Outcome<BulkRunDto> Final(BulkRequest request, BulkResultDto[] results) =>
        Outcome<BulkRunDto>.Ok(new BulkRunDto(null, request.Action, results.Length, results.Length, results));

    /// <summary>
    /// Puts the cards at the top of the column in the order sent and clears the column a closed card left, like a
    /// move in the panel or on the board.
    /// </summary>
    private static async Task<Outcome<BulkRunDto>> MoveAsync(
        BulkRequest request, Dictionary<long, Target> targets, AppDbContext db, BoardRanks ranks, CancellationToken ct)
    {
        var ids = request.IssueIds;
        var columnId = request.ColumnId!.Value;
        var plans = await db.PlanItems.Where(p => ids.Contains(p.IssueId)).ToDictionaryAsync(p => p.IssueId, ct);
        BulkResultDto[] results = [.. ids.Select(id => new BulkResultDto(
            id,
            !targets.ContainsKey(id) ? BulkOutcome.Failed : plans.GetValueOrDefault(id)?.ColumnId == columnId ? BulkOutcome.Unchanged : BulkOutcome.Done,
            targets.ContainsKey(id) ? null : GitHubErrors.IssueGone))];
        var moving = results.Where(r => r.Outcome == BulkOutcome.Done).Select(r => r.IssueId).ToList();
        if (moving.Count == 0)
            return Final(request, results);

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
            return Outcome<BulkRunDto>.Fail(Outcome.PlanConflict);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.IsForeignKeyViolation(ex))
        {
            // The column was deleted meanwhile, so the owner moves them again.
            return Outcome<BulkRunDto>.Fail(Outcome.BoardConflict);
        }
        return Final(request, results);
    }

    /// <summary>Marks every untriaged inbox entry of the issues triaged.</summary>
    private static async Task<Outcome<BulkRunDto>> TriageAsync(
        BulkRequest request, Dictionary<long, Target> targets, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var ids = request.IssueIds;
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
        return Final(request, [.. ids.Select(id => !targets.ContainsKey(id)
            ? new BulkResultDto(id, BulkOutcome.Failed, GitHubErrors.IssueGone)
            : new BulkResultDto(id, untriaged.Contains(id) ? BulkOutcome.Done : BulkOutcome.Unchanged, null))]);
    }

    private sealed record Target(IssueState State, string[] Labels);
}
