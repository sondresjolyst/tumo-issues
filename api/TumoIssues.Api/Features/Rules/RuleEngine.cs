using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;

namespace TumoIssues.Api.Features.Rules;

/// <summary>
/// Runs the owner's rules on what <see cref="RuleEvents"/> collected. Moves and triage apply at once. GitHub actions
/// are queued as <see cref="OwnerWrite"/> rows for the runner. The caller fires inside the transaction that stored
/// the change, so the change and the rule runs it causes commit together.
/// </summary>
public sealed class RuleEngine(
    AppDbContext db,
    RuleEvents events,
    BoardRanks ranks,
    TimeProvider time,
    IOptionsMonitor<OwnerOptions> owner,
    CloseRule closeRule)
{
    /// <summary>How long after a rule write finished its echo by webhook is still recognised.</summary>
    public static readonly TimeSpan EchoWindow = TimeSpan.FromMinutes(10);

    private bool _locked;

    /// <summary>Runs the rules for the collected events and empties the collector. True when GitHub writes were queued.</summary>
    public async Task<bool> FireAsync(CancellationToken ct)
    {
        if (events.IsEmpty)
            return false;
        _locked = false;
        var fired = events.Events.ToList();
        var links = events.Links.ToList();
        events.Clear();

        var now = time.GetUtcNow();
        var queued = false;
        List<Rule>? rules = null;
        var keys = new HashSet<(long RuleId, string Key)>();
        foreach (var e in fired)
        {
            if (await IsEchoAsync(e, now, ct))
                continue;
            // Locked for share until the caller commits, so an edit, switch or delete of a rule waits for the writes
            // this run queues under the rule as it is now, and then ends them.
            rules ??= await db.Rules
                .FromSql($"SELECT * FROM \"Rules\" WHERE \"Enabled\" AND NOT \"IsBuiltIn\" ORDER BY \"Id\" FOR SHARE")
                .AsNoTracking()
                .ToListAsync(ct);
            if (!rules.Any(r => r.Trigger == e.Trigger) || await SubjectOfAsync(e, ct) is not { } subject)
                continue;
            foreach (var rule in rules.Where(r => r.Trigger == e.Trigger && Matches(r, e, subject)))
            {
                // A repeated event, such as the same label added again, is skipped. The unique index only guards races.
                if (!keys.Add((rule.Id, e.Key)) || await db.RuleRuns.AnyAsync(r => r.RuleId == rule.Id && r.EventKey == e.Key, ct))
                    continue;
                queued |= await RunAsync(rule, e, subject, now, ct);
            }
        }

        foreach (var link in links)
            queued |= await closeRule.EvaluateAsync(link.RepositoryId, link.IssueNumber, ct);
        await db.SaveChangesAsync(ct);
        return queued;
    }

    /// <summary>
    /// True when the event is a rule's own label or comment coming back by webhook. The write's flag is cleared, so
    /// only the first echo is dropped.
    /// </summary>
    private async Task<bool> IsEchoAsync(RuleEvent e, DateTimeOffset now, CancellationToken ct)
    {
        if (e.Answered)
            return false;
        OwnerWriteKind kind;
        Func<string?, bool> same;
        if (e.Trigger == RuleTrigger.LabelAdded && e.Label is { } label)
        {
            kind = OwnerWriteKind.AddLabel;
            same = value => SameLabel(value, label);
        }
        else if (e.Trigger == RuleTrigger.CommentCreated && e.CommentId is { } commentId
            && await db.Comments.FindAsync([commentId], ct) is { } comment && owner.CurrentValue.IsOwner(comment.AuthorId))
        {
            kind = OwnerWriteKind.Comment;
            var body = NormalizeBody(comment.Body);
            same = value => NormalizeBody(value) == body;
        }
        else
        {
            return false;
        }

        var since = now - EchoWindow;
        var pending = (await db.OwnerWrites
            .Where(w => w.IssueId == e.IssueId && w.Kind == kind && w.EchoPending && (w.Status == OwnerWriteStatus.Running || w.FinishedAt >= since))
            .OrderBy(w => w.Id)
            .ToListAsync(ct)).Where(w => same(w.Value)).ToList();
        var echo = pending.FirstOrDefault(w => w.Origin == OwnerWriteOrigin.Rule);
        // The same change by a bulk or agent write that may have reached GitHub is theirs, even when its webhook comes
        // before their answer is stored. Each such write claims one event. A rule write still running, or one that
        // ended after it, is the likelier source, so its echo goes first.
        var own = pending.FirstOrDefault(w => w.Origin != OwnerWriteOrigin.Rule);
        if (own is not null && !(echo is not null && (echo.Status == OwnerWriteStatus.Running || echo.FinishedAt > own.FinishedAt)))
        {
            own.EchoPending = false;
            return false;
        }
        if (echo is null)
            return false;
        echo.EchoPending = false;
        return true;
    }

    private static string NormalizeBody(string? body) => (body ?? "").ReplaceLineEndings("\n").Trim();

    private static bool SameLabel(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The issue a rule acts on and what its conditions read, or null when the issue is not one the owner sees. A
    /// merged pull request without links is its own subject, and nothing is done to it.
    /// </summary>
    private async Task<Subject?> SubjectOfAsync(RuleEvent e, CancellationToken ct)
    {
        var onPullRequest = e.Trigger == RuleTrigger.PullRequestMerged && e.PullRequestId == e.IssueId;
        var target = onPullRequest
            ? await db.Issues.FindAsync([e.IssueId], ct)
            : await Visibility.ListedIssues(db).FirstOrDefaultAsync(i => i.Id == e.IssueId, ct);
        if (target is null)
            return null;
        var repoName = await db.Repositories.Where(r => r.Id == target.RepositoryId).Select(r => r.Name).SingleAsync(ct);

        switch (e.Trigger)
        {
            case RuleTrigger.CommentCreated:
                if (await db.Comments.FindAsync([e.CommentId], ct) is not { } comment)
                    return null;
                return new Subject(target, repoName, !onPullRequest, comment.AuthorId, comment.AuthorIsBot, target.Labels, target.Title, comment.Body);
            case RuleTrigger.PullRequestMerged:
                if (await db.Issues.FindAsync([e.PullRequestId], ct) is not { } pull)
                    return null;
                return new Subject(target, repoName, !onPullRequest, pull.AuthorId, pull.AuthorIsBot, pull.Labels, pull.Title, pull.Body);
            default:
                return new Subject(target, repoName, true, target.AuthorId, target.AuthorIsBot, target.Labels, target.Title, target.Body);
        }
    }

    private bool Matches(Rule rule, RuleEvent e, Subject subject)
    {
        if (e.Trigger == RuleTrigger.LabelAdded && !string.IsNullOrWhiteSpace(rule.TriggerLabel) && !SameLabel(rule.TriggerLabel, e.Label))
            return false;
        var conditions = rule.Conditions;
        if (conditions.RepositoryIds is { Length: > 0 } repositories && !repositories.Contains(subject.Target.RepositoryId))
            return false;
        if (conditions.Author is { } author && author != AuthorOf(subject))
            return false;
        if (conditions.Labels is { Length: > 0 } labels && !labels.Any(l => subject.Labels.Any(x => SameLabel(l, x.Name))))
            return false;
        if (conditions.Text?.Trim() is { Length: > 0 } text
            && !subject.Title.Contains(text, StringComparison.OrdinalIgnoreCase)
            && !subject.Body.Contains(text, StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private AuthorKind AuthorOf(Subject subject) =>
        owner.CurrentValue.IsOwner(subject.AuthorId) ? AuthorKind.Owner
        : subject.AuthorIsBot ? AuthorKind.Bot
        : AuthorKind.Person;

    /// <summary>Logs one run of the rule and takes its actions. True when it queued GitHub writes.</summary>
    private async Task<bool> RunAsync(Rule rule, RuleEvent e, Subject subject, DateTimeOffset now, CancellationToken ct)
    {
        var run = new RuleRun
        {
            RuleId = rule.Id,
            EventKey = e.Key,
            IssueId = subject.Target.Id,
            RepoName = subject.RepoName,
            Number = subject.Target.Number,
            FiredAt = now,
        };
        var writes = new List<(RuleRunStep Step, OwnerWrite Write)>();
        var notBefore = subject.Acts ? await OwnerWriteRequests.QueueTimeAsync(db, now, ct) : now;
        if (subject.Acts)
        {
            foreach (var (action, position) in rule.Actions.Select((a, i) => (a, i)))
            {
                var step = new RuleRunStep { Kind = action.Kind };
                run.Steps.Add(step);
                switch (action.Kind)
                {
                    case RuleActionKind.AddLabel or RuleActionKind.RemoveLabel:
                        step.Value = action.Label?.Trim();
                        writes.Add((step, Write(action.Kind == RuleActionKind.AddLabel ? OwnerWriteKind.AddLabel : OwnerWriteKind.RemoveLabel, step.Value)));
                        break;
                    case RuleActionKind.Close:
                        writes.Add((step, Write(OwnerWriteKind.Close, null)));
                        break;
                    case RuleActionKind.PostSavedReply:
                        await LockOnceAsync(ct);
                        if (await db.SavedReplies.AsNoTracking().FirstOrDefaultAsync(r => r.Id == action.SavedReplyId, ct) is { } reply)
                        {
                            step.Value = reply.Title;
                            writes.Add((step, Write(OwnerWriteKind.Comment, reply.Body)));
                        }
                        else
                        {
                            Fail(step, "savedReplyGone");
                        }
                        break;
                    case RuleActionKind.MoveToColumn:
                        await MoveAsync(subject.Target.Id, action.ColumnId, step, ct);
                        break;
                    case RuleActionKind.MarkTriaged:
                        await TriageAsync(e, step, now, ct);
                        break;
                }

                OwnerWrite Write(OwnerWriteKind kind, string? value)
                {
                    step.Status = nameof(OwnerWriteStatus.Queued);
                    var write = new OwnerWrite
                    {
                        Kind = kind,
                        IssueId = subject.Target.Id,
                        Value = value,
                        Status = OwnerWriteStatus.Queued,
                        Origin = OwnerWriteOrigin.Rule,
                        Position = position,
                        CreatedAt = now,
                        NotBefore = notBefore,
                    };
                    db.OwnerWrites.Add(write);
                    return write;
                }
            }
        }

        db.RuleRuns.Add(run);
        await db.SaveChangesAsync(ct);
        if (writes.Count == 0)
            return false;
        foreach (var (step, write) in writes)
        {
            write.RuleRunId = run.Id;
            step.OwnerWriteId = write.Id;
        }
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Moves the card to the top of the column. A column deleted since the rule was saved fails the step only.</summary>
    private async Task MoveAsync(long issueId, long? columnId, RuleRunStep step, CancellationToken ct)
    {
        await LockOnceAsync(ct);
        if (columnId is not { } id || await db.BoardColumns.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct) is not { } column)
        {
            Fail(step, "columnGone");
            return;
        }
        step.Value = column.Name;
        var plan = await db.PlanItems.FindAsync([issueId], ct);
        if (plan?.ColumnId == id)
        {
            step.Status = nameof(OwnerWriteStatus.Unchanged);
            return;
        }
        var rank = await ranks.TopOfAsync(id, ct);
        if (plan is null)
        {
            plan = new PlanItem { IssueId = issueId };
            db.PlanItems.Add(plan);
        }
        plan.ColumnId = id;
        plan.PreviousColumnId = null;
        plan.Rank = rank;
        step.Status = nameof(OwnerWriteStatus.Done);
    }

    /// <summary>
    /// Triages the entry the event made, so an older entry on the same issue stays in the inbox. Events without an
    /// entry of their own triage every entry of the issue, as triage from the lists does.
    /// </summary>
    private async Task TriageAsync(RuleEvent e, RuleRunStep step, DateTimeOffset now, CancellationToken ct)
    {
        var entries = db.InboxEntries.Where(x => x.IssueId == e.IssueId && x.TriagedAt == null);
        entries = e.Trigger switch
        {
            RuleTrigger.IssueOpened => entries.Where(x => x.CommentId == null),
            RuleTrigger.CommentCreated => entries.Where(x => x.CommentId == e.CommentId),
            _ => entries,
        };
        var untriaged = await entries.ToListAsync(ct);
        foreach (var entry in untriaged)
            entry.TriagedAt = now;
        step.Status = untriaged.Count > 0 ? nameof(OwnerWriteStatus.Done) : nameof(OwnerWriteStatus.Unchanged);
    }

    private static void Fail(RuleRunStep step, string code)
    {
        step.Status = nameof(OwnerWriteStatus.Failed);
        step.Code = code;
    }

    /// <summary>
    /// Takes the lock that column and saved reply deletes take, so the one a step uses stays until the transaction
    /// commits.
    /// </summary>
    private async Task LockOnceAsync(CancellationToken ct)
    {
        if (_locked)
            return;
        await ColumnEndpoints.LockAsync(db, ct);
        _locked = true;
    }

    /// <summary>
    /// The issue a run acts on and what the conditions read. <see cref="Acts"/> is false for a merged pull request
    /// that links no issue.
    /// </summary>
    private sealed record Subject(
        Issue Target, string RepoName, bool Acts, long AuthorId, bool AuthorIsBot, IReadOnlyList<IssueLabel> Labels, string Title, string Body);
}
