using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Features.Rules;

public sealed class RuleRequestValidator : AbstractValidator<RuleRequest>
{
    public const int MaxName = 80;
    public const int MaxActions = 5;
    public const int MaxRepositories = 50;
    public const int MaxLabels = 20;
    public const int MaxText = 200;

    public RuleRequestValidator(AppDbContext db)
    {
        RuleFor(r => r.Name).Must(n => n?.Trim().Length is >= 1 and <= MaxName)
            .WithMessage($"The name must be 1 to {MaxName} characters.");
        RuleFor(r => r.Trigger).IsInEnum();
        RuleFor(r => r.TriggerLabel).Null().When(r => r.Trigger != RuleTrigger.LabelAdded)
            .WithMessage("Only a label added rule waits for a label.");
        RuleFor(r => r.TriggerLabel).NotEmpty().MaximumLength(LabelsRequestValidator.MaxLabelLength)
            .When(r => r.Trigger == RuleTrigger.LabelAdded && r.TriggerLabel is not null);

        RuleFor(r => r.Conditions).NotNull();
        When(r => r.Conditions is not null, () =>
        {
            RuleFor(r => r.Conditions.RepositoryIds).NotNull().Must(ids => ids is null || ids.Length <= MaxRepositories)
                .WithMessage($"At most {MaxRepositories} repositories.");
            RuleFor(r => r.Conditions.Author).IsInEnum();
            RuleFor(r => r.Conditions.Labels).NotNull().Must(l => l is null || l.Length <= MaxLabels)
                .WithMessage($"At most {MaxLabels} labels.");
            RuleForEach(r => r.Conditions.Labels).NotEmpty().MaximumLength(LabelsRequestValidator.MaxLabelLength);
            RuleFor(r => r.Conditions.Text).MaximumLength(MaxText);
        });

        RuleFor(r => r.Actions).NotNull().Must(a => a is null || a.Length is >= 1 and <= MaxActions)
            .WithMessage($"A rule takes 1 to {MaxActions} actions.");
        RuleForEach(r => r.Actions).NotNull().ChildRules(action =>
        {
            action.RuleFor(a => a.Kind).IsInEnum();
            action.RuleFor(a => a.Label).NotEmpty().MaximumLength(LabelsRequestValidator.MaxLabelLength)
                .When(a => a.Kind is RuleActionKind.AddLabel or RuleActionKind.RemoveLabel);
            action.RuleFor(a => a.ColumnId)
                .MustAsync((id, ct) => id is { } columnId ? db.BoardColumns.AnyAsync(c => c.Id == columnId, ct) : Task.FromResult(false))
                .When(a => a.Kind == RuleActionKind.MoveToColumn)
                .WithMessage("The column does not exist.");
            action.RuleFor(a => a.SavedReplyId)
                .MustAsync((id, ct) => id is { } replyId ? db.SavedReplies.AnyAsync(r => r.Id == replyId, ct) : Task.FromResult(false))
                .When(a => a.Kind == RuleActionKind.PostSavedReply)
                .WithMessage("The saved reply does not exist.");
        });
    }
}

/// <summary>
/// The owner's rules. Built-in rules can be switched off but not changed or deleted. Saves check the columns and
/// saved replies they name under the column lock, so a column cannot be deleted between the check and the save.
/// </summary>
public sealed class RuleEndpoints : IEndpoint
{
    /// <summary>The unique index on lower("Name"), made in the migration's SQL.</summary>
    private const string NameIndex = "IX_Rules_Name_Lower";

    /// <summary>The code of a write that did not run because its rule was switched off or deleted.</summary>
    public const string RuleOff = "ruleOff";

    /// <summary>The code of a rule change refused because the rule's GitHub write was still being sent.</summary>
    public const string RuleBusy = "ruleBusy";

    /// <summary>The code of a write that did not run because its rule was changed after it was queued.</summary>
    public const string RuleChanged = "ruleChanged";

    private static readonly TimeSpan RunsCountedFor = TimeSpan.FromDays(7);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/rules", ListAsync);
        app.MapGet("/api/rules/{id:long}", GetAsync);
        app.MapPost("/api/rules", CreateAsync);
        app.MapGet("/api/rules/{id:long}/runs", RunsAsync);
        app.MapPut("/api/rules/{id:long}", UpdateAsync);
        app.MapPut("/api/rules/{id:long}/enabled", SetEnabledAsync);
        app.MapDelete("/api/rules/{id:long}", DeleteAsync);
    }

    private static IResult Conflict(string code) => Results.Json(new { code }, statusCode: StatusCodes.Status409Conflict);

    private static RuleDto ToDto(Rule r, int runs) => new(
        r.Id,
        r.Name,
        r.Enabled,
        r.IsBuiltIn,
        r.Trigger,
        r.TriggerLabel,
        new RuleConditionsDto(r.Conditions.RepositoryIds, r.Conditions.Author, r.Conditions.Labels, r.Conditions.Text),
        r.Actions.Select(a => new RuleActionDto(a.Kind, a.Label, a.ColumnId, a.SavedReplyId)).ToArray(),
        runs);

    /// <summary>
    /// Checks the name before the save, so a taken name answers 409 without a failed insert in the log. Saves hold
    /// the column lock, so two saves cannot both pass the check. The unique index stays as the guard.
    /// </summary>
    private static Task<bool> NameTakenAsync(AppDbContext db, string name, long? exceptId, CancellationToken ct)
    {
        var lowered = name.Trim().ToLower();
        // Matches the lower("Name") unique index, which a string.Equals call would not translate to.
#pragma warning disable CA1862
        return db.Rules.AnyAsync(r => r.Name.ToLower() == lowered && r.Id != exceptId, ct);
#pragma warning restore CA1862
    }

    private static void Apply(Rule rule, RuleRequest request, DateTimeOffset now)
    {
        rule.Name = request.Name.Trim();
        rule.Enabled = request.Enabled;
        rule.Trigger = request.Trigger;
        rule.TriggerLabel = request.TriggerLabel;
        rule.Conditions = new RuleConditions
        {
            RepositoryIds = request.Conditions.RepositoryIds,
            Author = request.Conditions.Author,
            Labels = request.Conditions.Labels,
            Text = request.Conditions.Text,
        };
        rule.Actions = request.Actions
            .Select(a => new RuleAction { Kind = a.Kind, Label = a.Label, ColumnId = a.ColumnId, SavedReplyId = a.SavedReplyId })
            .ToList();
        rule.UpdatedAt = now;
    }

    /// <summary>What decides when the rule acts and what it does, as text to compare.</summary>
    private static string Behavior(Rule rule) =>
        JsonSerializer.Serialize(new { rule.Trigger, rule.TriggerLabel, rule.Conditions, rule.Actions });

    private static Task<Dictionary<long, int>> RunCountsAsync(AppDbContext db, DateTimeOffset now, long? ruleId, CancellationToken ct)
    {
        var since = now - RunsCountedFor;
        return db.RuleRuns
            .Where(r => r.FiredAt >= since && (ruleId == null || r.RuleId == ruleId))
            .GroupBy(r => r.RuleId)
            .Select(g => new { RuleId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RuleId, x => x.Count, ct);
    }

    private static async Task<RuleDto> DtoAsync(AppDbContext db, Rule rule, DateTimeOffset now, CancellationToken ct) =>
        ToDto(rule, (await RunCountsAsync(db, now, rule.Id, ct)).GetValueOrDefault(rule.Id));

    private static async Task<IResult> ListAsync(AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await LoadAsync(db, clock, ct));

    /// <summary>Every rule, built-in ones first and then by name, with its runs in the last week.</summary>
    public static async Task<RuleDto[]> LoadAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var rules = await db.Rules.AsNoTracking().ToListAsync(ct);
        var runs = await RunCountsAsync(db, now, null, ct);
        return [.. rules
            .OrderByDescending(r => r.IsBuiltIn)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Id)
            .Select(r => ToDto(r, runs.GetValueOrDefault(r.Id)))];
    }

    private static async Task<IResult> GetAsync(long id, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var rule = await db.Rules.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        return rule is null ? Results.NotFound() : Results.Ok(await DtoAsync(db, rule, clock.GetUtcNow(), ct));
    }

    private const int RunsShown = 20;

    private static async Task<IResult> RunsAsync(long id, AppDbContext db, CancellationToken ct)
    {
        if (!await db.Rules.AnyAsync(r => r.Id == id, ct))
            return Results.NotFound();
        var runs = await db.RuleRuns.AsNoTracking()
            .Where(r => r.RuleId == id)
            .OrderByDescending(r => r.FiredAt).ThenByDescending(r => r.Id)
            .Take(RunsShown)
            .ToListAsync(ct);
        var writeIds = runs.SelectMany(r => r.Steps).Select(s => s.OwnerWriteId).OfType<long>().Distinct().ToArray();
        var writes = await db.OwnerWrites.AsNoTracking()
            .Where(w => writeIds.Contains(w.Id))
            .Select(w => new { w.Id, w.Status, w.Code })
            .ToDictionaryAsync(w => w.Id, ct);

        // The close rule keeps its comment text in the step, so the app shows it as a comment.
        var closeRule = id == Rule.CloseRuleId;
        RuleRunStepDto StepDto(RuleRunStep s)
        {
            var isComment = closeRule && s.Kind == RuleActionKind.PostSavedReply;
            return s.OwnerWriteId is { } writeId && writes.TryGetValue(writeId, out var w)
                ? new RuleRunStepDto(s.Kind, s.Value, w.Status.ToString(), w.Code, isComment)
                : new RuleRunStepDto(s.Kind, s.Value, s.Status, s.Code, isComment);
        }

        return Results.Ok(runs.Select(r => new RuleRunDto(r.Id, r.RepoName, r.Number, r.IssueId, r.FiredAt, [.. r.Steps.Select(StepDto)])));
    }

    private static async Task<IResult> CreateAsync(
        RuleRequest request, IValidator<RuleRequest> validator, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ColumnEndpoints.LockAsync(db, ct);
        var validation = await validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
            return validation.ToValidationProblem();

        if (await NameTakenAsync(db, request.Name, null, ct))
            return Conflict("ruleNameTaken");

        var now = clock.GetUtcNow();
        var rule = new Rule { CreatedAt = now };
        Apply(rule, request, now);
        db.Rules.Add(rule);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) == NameIndex)
        {
            return Conflict("ruleNameTaken");
        }
        await transaction.CommitAsync(ct);
        return Results.Json(ToDto(rule, 0), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateAsync(
        long id, RuleRequest request, IValidator<RuleRequest> validator, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockRuleAsync(db, id, ct))
            return Conflict(RuleBusy);
        await ColumnEndpoints.LockAsync(db, ct);
        var rule = await db.Rules.SingleOrDefaultAsync(r => r.Id == id, ct);
        if (rule is null)
            return Results.NotFound();
        if (rule.IsBuiltIn)
            return Conflict("ruleBuiltIn");
        var validation = await validator.ValidateAsync(request, ct);
        if (!validation.IsValid)
            return validation.ToValidationProblem();

        if (await NameTakenAsync(db, request.Name, id, ct))
            return Conflict("ruleNameTaken");

        var now = clock.GetUtcNow();
        var before = Behavior(rule);
        Apply(rule, request, now);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) == NameIndex)
        {
            return Conflict("ruleNameTaken");
        }
        // Writes queued under the old trigger, conditions or actions are not what the rule does now. A new name keeps them.
        if (!rule.Enabled)
            await StopWritesAsync(db, id, RuleOff, now, ct);
        else if (Behavior(rule) != before)
            await StopWritesAsync(db, id, RuleChanged, now, ct);
        await transaction.CommitAsync(ct);
        return Results.Ok(await DtoAsync(db, rule, now, ct));
    }

    private static async Task<IResult> SetEnabledAsync(
        long id, RuleEnabledRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockRuleAsync(db, id, ct))
            return Conflict(RuleBusy);
        var changed = await db.Rules.Where(r => r.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(r => r.Enabled, request.Enabled).SetProperty(r => r.UpdatedAt, now), ct);
        if (changed == 0)
            return Results.NotFound();
        if (!request.Enabled)
            await StopWritesAsync(db, id, RuleOff, now, ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> DeleteAsync(long id, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await LockRuleAsync(db, id, ct))
            return Conflict(RuleBusy);
        var rule = await db.Rules.AsNoTracking().Where(r => r.Id == id).Select(r => new { r.IsBuiltIn }).SingleOrDefaultAsync(ct);
        if (rule is null)
            return Results.NotFound();
        if (rule.IsBuiltIn)
            return Conflict("ruleBuiltIn");
        // Before the delete, which takes the rule's runs with it.
        await StopWritesAsync(db, id, RuleOff, clock.GetUtcNow(), ct);
        await db.Rules.Where(r => r.Id == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    /// <summary>
    /// Locks the rule for the rest of the transaction, first its sends and then its row. A write being sent holds
    /// the send lock, and a rule run holds the row for share until it commits, so the writes they make are done or
    /// there for <see cref="StopWritesAsync"/>. Both come before the column lock, as in a run. False when a send
    /// held the rule longer than <see cref="OwnerWriteRunner.RuleLockWait"/>.
    /// </summary>
    private static async Task<bool> LockRuleAsync(AppDbContext db, long id, CancellationToken ct)
    {
        // Only the wait for the send lock is bounded. The rest of the transaction waits as before.
        var before = await db.Database.SqlQuery<string>($"SELECT current_setting('lock_timeout') AS \"Value\"").SingleAsync(ct);
        var wait = ((long)OwnerWriteRunner.RuleLockWait.TotalMilliseconds).ToString(System.Globalization.CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {wait}, true)", ct);
        try
        {
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({OwnerWriteRunner.RuleLockNamespace}, {(int)id})", ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.LockNotAvailable)
        {
            return false;
        }
        await db.Database.ExecuteSqlAsync($"SELECT set_config('lock_timeout', {before}, true)", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Rules\" WHERE \"Id\" = {id} FOR UPDATE", ct);
        return true;
    }

    /// <summary>
    /// Ends the GitHub writes of the rule that have not run yet, such as those waiting for the owner's next sign-in,
    /// so a rule switched off, changed or deleted writes nothing more under its old version.
    /// </summary>
    private static Task<int> StopWritesAsync(AppDbContext db, long ruleId, string code, DateTimeOffset now, CancellationToken ct)
    {
        var runs = db.RuleRuns.Where(r => r.RuleId == ruleId).Select(r => (long?)r.Id);
        return db.OwnerWrites
            .Where(w => runs.Contains(w.RuleRunId) && (w.Status == OwnerWriteStatus.Queued || w.Status == OwnerWriteStatus.Waiting))
            .ExecuteUpdateAsync(s => s
                .SetProperty(w => w.Status, OwnerWriteStatus.NotAttempted)
                .SetProperty(w => w.Code, code)
                .SetProperty(w => w.EchoPending, false)
                .SetProperty(w => w.FinishedAt, now), ct);
    }
}
