using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Sync;

/// <summary>
/// Writes GitHub's view of repositories, issues and comments to the database. The webhooks, the catch-up sync and
/// the owner's actions all write through it. Writing the same data twice changes nothing, and an update older than
/// the stored one is skipped, because GitHub can deliver events out of order. What rules can act on is reported to
/// <see cref="RuleEvents"/>, and the caller decides whether it fires.
/// </summary>
public sealed class IssueWriter(AppDbContext db, BoardRanks ranks, IOptionsMonitor<OwnerOptions> owner, RuleEvents events)
{
    /// <summary>
    /// The <see cref="Issue.LastOtherActivityAt"/> of an issue that only the owner or bots have been active on.
    /// "No reply" holds when <see cref="Issue.LastOtherActivityAt"/> is later than <see cref="Issue.LastOwnerReplyAt"/>
    /// or this value when that is null.
    /// </summary>
    public static readonly DateTimeOffset NoOtherActivity = DateTimeOffset.UnixEpoch;

    /// <summary>Stores a repository or refreshes its name, visibility and archive flag. A removed repository stays removed.</summary>
    public async Task UpsertRepositoryAsync(GhRepository repository, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(repository);
        var stored = await db.Repositories.FindAsync([repository.Id], ct);
        if (stored is null)
        {
            stored = new Repository { Id = repository.Id };
            db.Repositories.Add(stored);
        }
        stored.Name = repository.Name;
        stored.FullName = repository.FullName;
        stored.Private = repository.Private;
        stored.Archived = repository.Archived;
        stored.HtmlUrl = repository.HtmlUrl;
        stored.HasIssues = repository.HasIssues;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Marks the matching repositories removed and forgets their last sync, so one installed again gets a first sync
    /// with no inbox entries instead of the whole gap in the inbox.
    /// </summary>
    public async Task MarkRepositoriesRemovedAsync(Expression<Func<Repository, bool>> which, DateTimeOffset removedAt, CancellationToken ct)
    {
        var removing = db.Repositories.Where(which).Where(r => r.RemovedAt == null);
        await db.SyncStates
            .Where(s => removing.Any(r => r.Id == s.RepositoryId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSyncedAt, (DateTimeOffset?)null), ct);
        await removing.ExecuteUpdateAsync(s => s.SetProperty(r => r.RemovedAt, removedAt), ct);
    }

    /// <summary>
    /// The stored ID of an issue or pull request by its number. Numbers are never reused in a repository, and a pull
    /// request from a <c>pull_request</c> event carries another ID than the same pull request in the issues API.
    /// </summary>
    public async Task<long?> FindIssueIdAsync(long repositoryId, int number, CancellationToken ct) =>
        await db.Issues
            .Where(i => i.RepositoryId == repositoryId && i.Number == number)
            .Select(i => (long?)i.Id)
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Stores an issue or pull request. <paramref name="isNew"/> says it was just opened, so it fires issue opened and
    /// goes to the inbox, whoever opened it.
    /// </summary>
    public async Task UpsertIssueAsync(GhIssue issue, long repositoryId, bool isNew, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(issue);
        var actor = Actor.From(issue.User, owner.CurrentValue);
        var storedId = await FindIssueIdAsync(repositoryId, issue.Number, ct);
        var stored = storedId is null ? null : await db.Issues.FindAsync([storedId.Value], ct);

        if (stored is null)
        {
            stored = new Issue
            {
                Id = issue.Id,
                RepositoryId = repositoryId,
                AuthorId = actor.Id,
                AuthorIsBot = actor.IsBot,
                CreatedAt = issue.CreatedAt,
                LastOtherActivityAt = actor.IsOther ? issue.CreatedAt : NoOtherActivity,
                LastOwnerReplyAt = actor.IsOwner ? issue.CreatedAt : null,
            };
            Apply(stored, issue, actor);
            if (stored.IsPullRequest)
                await ApplyPullRequestAsync(stored, null, wasOpen: true, wasMerged: false, ct);
            if (!stored.IsPullRequest && stored.State == IssueState.Open)
                db.PlanItems.Add(await NewPlanItemAsync(stored.Id, ct));
            db.Issues.Add(stored);
            if (isNew && !stored.IsPullRequest)
                db.InboxEntries.Add(actor.InboxEntry(stored.Id, null, InboxKind.IssueOpened, issue.CreatedAt));
            if (isNew && !stored.IsPullRequest)
                ReportOpened(stored.Id);
        }
        else
        {
            // A comment delivered before its issue's opened event stores the issue without an entry, so the entry
            // is added now. It is checked with a query, because a unique violation would roll back the whole delivery.
            if (isNew && !stored.IsPullRequest && !issue.IsPullRequest
                && !await db.InboxEntries.AnyAsync(e => e.IssueId == stored.Id && e.CommentId == null, ct))
            {
                db.InboxEntries.Add(actor.InboxEntry(stored.Id, null, InboxKind.IssueOpened, issue.CreatedAt));
                await db.SaveChangesAsync(ct);
                // Only with the entry, so a catch-up that lists the issue again does not report it again.
                ReportOpened(stored.Id);
            }

            if (stored.UpdatedAt > issue.UpdatedAt)
                return;
            var wasOpen = stored.State == IssueState.Open;
            var wasMerged = stored.MergedAt is not null;
            var labelsBefore = stored.Labels.Select(l => l.Name).ToList();
            var previous = new StoredBody(stored.Body, stored.UpdatedAt);
            Apply(stored, issue, actor);
            if (stored.IsPullRequest)
                await ApplyPullRequestAsync(stored, previous, wasOpen, wasMerged, ct);
            else
                ReportAddedLabels(stored, labelsBefore);
            if (!stored.IsPullRequest && wasOpen != (stored.State == IssueState.Open))
                await MovePlanItemAsync(stored, ct);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Makes the stored links of a pull request equal to what its body closes now, and records the body they were
    /// built from. Reports the linked issues when the links changed or the pull request closed, and the merge when it
    /// merged. <paramref name="previous"/> is the stored body before this update, or null for a new pull request.
    /// <para>
    /// During a deploy, links that a newer release built are kept, because these rules would read the body the older
    /// way. They still hold when the body did not change. When it did, this release reports nothing, so no rule acts
    /// on links the new body may no longer name, and the newer release's catch-up sync builds them and reports the
    /// events. When this release writes such a pull request before its catch-up sync does, it reports them here.
    /// </para>
    /// </summary>
    private async Task ApplyPullRequestAsync(Issue pull, StoredBody? previous, bool wasOpen, bool wasMerged, CancellationToken ct)
    {
        var fullName = await db.Repositories.Where(r => r.Id == pull.RepositoryId).Select(r => r.FullName).SingleAsync(ct);
        var current = true;
        DateTimeOffset? heldBackSince = null;
        if (previous is not null)
        {
            // The lock only holds back a rebuild at the same moment until the caller commits.
            if (db.Database.CurrentTransaction is null)
                throw new InvalidOperationException("A stored pull request is written inside a transaction.");
            var stamp = await db.Database
                .SqlQuery<LinksStamp>($"SELECT \"LinksVersion\", \"LinksBuiltAt\" FROM \"Issues\" WHERE \"Id\" = {pull.Id} FOR NO KEY UPDATE")
                .SingleAsync(ct);
            current = stamp.LinksVersion <= PullRequestLinks.RulesVersion;
            if (current && stamp.LinksBuiltAt is { } built && built != previous.UpdatedAt)
                heldBackSince = built;
            if (!current)
            {
                var stillHold = previous.Body == pull.Body && (stamp.LinksBuiltAt is null || stamp.LinksBuiltAt == previous.UpdatedAt);
                if (!stillHold)
                    return;
                pull.LinksBuiltAt = pull.UpdatedAt;
            }
        }
        var stored = await db.PullRequestLinks
            .Where(l => l.RepositoryId == pull.RepositoryId && l.PullRequestNumber == pull.Number)
            .ToListAsync(ct);
        var before = stored.Select(l => l.IssueNumber).ToHashSet();
        IReadOnlySet<int> linked = before;
        if (current)
        {
            linked = PullRequestLinks.Replace(db, stored, pull.RepositoryId, fullName, pull.Number, pull.Body);
            pull.LinksVersion = PullRequestLinks.RulesVersion;
            pull.LinksBuiltAt = pull.UpdatedAt;
        }

        if (heldBackSince is not null || !before.SetEquals(linked) || (wasOpen && pull.State == IssueState.Closed))
            events.LinksChanged(pull.RepositoryId, before.Union(linked).Order());

        // A merge stored by an older release after the links it trusted was never reported.
        if (pull.MergedAt is { } mergedAt && (!wasMerged || heldBackSince < mergedAt))
            await PullRequestLinks.ReportMergedAsync(db, events, pull.RepositoryId, pull.Number, pull.Id, linked, ct);
    }

    private sealed record StoredBody(string Body, DateTimeOffset UpdatedAt);

    private sealed class LinksStamp
    {
        public int LinksVersion { get; set; }
        public DateTimeOffset? LinksBuiltAt { get; set; }
    }

    private void ReportOpened(long issueId) =>
        events.Add(new RuleEvent(RuleTrigger.IssueOpened, $"issue-opened:{issueId}", issueId, null, null));

    /// <summary>Reports each label on the issue that was not on it before, ignoring case.</summary>
    private void ReportAddedLabels(Issue issue, IEnumerable<string> before)
    {
        var known = new HashSet<string>(before, StringComparer.OrdinalIgnoreCase);
        foreach (var label in issue.Labels.Select(l => l.Name))
        {
            if (known.Add(label))
            {
                var key = $"label:{issue.Id}:{label.ToLowerInvariant()}:{issue.UpdatedAt.ToUnixTimeMilliseconds()}";
                events.Add(new RuleEvent(RuleTrigger.LabelAdded, key, issue.Id, label, null));
            }
        }
    }

    /// <summary>
    /// Stores the labels GitHub answered after the owner added or removed one. The answer has no update time, so the
    /// issue keeps its own and the webhook that follows brings the rest. An issue that is no longer stored is skipped.
    /// </summary>
    public async Task ReplaceLabelsAsync(long issueId, IReadOnlyList<GhLabel> labels, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(labels);
        if (await db.Issues.FindAsync([issueId], ct) is not { } stored)
            return;
        var before = stored.Labels.Select(l => l.Name).ToList();
        stored.Labels = labels.Select(l => new IssueLabel { Name = l.Name, Color = l.Color }).ToList();
        if (!stored.IsPullRequest)
            ReportAddedLabels(stored, before);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Stores a comment. <paramref name="isNew"/> says it was just written, so it fires comment created and, unless the
    /// owner wrote it, goes to the inbox.
    /// </summary>
    public async Task UpsertCommentAsync(GhComment comment, long issueId, bool isNew, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(comment);
        var issue = await db.Issues.FindAsync([issueId], ct)
            ?? throw new InvalidOperationException($"Issue {issueId} is not stored, so its comment cannot be.");
        var actor = Actor.From(comment.User, owner.CurrentValue);
        var stored = await db.Comments.FindAsync([comment.Id], ct);

        if (stored is null)
        {
            db.Comments.Add(new Comment
            {
                Id = comment.Id,
                IssueId = issueId,
                AuthorId = actor.Id,
                AuthorLogin = actor.Login,
                AuthorIsBot = actor.IsBot,
                Body = comment.Body ?? "",
                CreatedAt = comment.CreatedAt,
                UpdatedAt = comment.UpdatedAt,
            });
            if (actor.IsOwner && (issue.LastOwnerReplyAt is null || issue.LastOwnerReplyAt < comment.CreatedAt))
                issue.LastOwnerReplyAt = comment.CreatedAt;
            if (actor.IsOther && issue.LastOtherActivityAt < comment.CreatedAt)
                issue.LastOtherActivityAt = comment.CreatedAt;
            if (isNew && !actor.IsOwner && !issue.IsPullRequest)
                db.InboxEntries.Add(actor.InboxEntry(issueId, comment.Id, InboxKind.CommentCreated, comment.CreatedAt));
            if (isNew && !issue.IsPullRequest)
                events.Add(new RuleEvent(RuleTrigger.CommentCreated, $"comment:{comment.Id}", issueId, null, comment.Id));
        }
        else
        {
            if (stored.UpdatedAt > comment.UpdatedAt)
                return;
            stored.Body = comment.Body ?? "";
            stored.AuthorLogin = actor.Login;
            stored.UpdatedAt = comment.UpdatedAt;
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Deletes a comment and sets the issue's last owner reply and last other activity again from what is left, the
    /// way they were first set. A comment that is not stored changes nothing.
    /// </summary>
    public async Task DeleteCommentAsync(long commentId, CancellationToken ct)
    {
        var issueId = await db.Comments.Where(c => c.Id == commentId).Select(c => (long?)c.IssueId).FirstOrDefaultAsync(ct);
        await db.Comments.Where(c => c.Id == commentId).ExecuteDeleteAsync(ct);
        if (issueId is null || await db.Issues.FindAsync([issueId.Value], ct) is not { } issue)
            return;

        var ownerOptions = owner.CurrentValue;
        var comments = await db.Comments
            .Where(c => c.IssueId == issue.Id)
            .Select(c => new { c.AuthorId, c.AuthorIsBot, c.CreatedAt })
            .ToListAsync(ct);
        var issueByOwner = ownerOptions.IsOwner(issue.AuthorId);
        var issueByOther = !issueByOwner && !issue.AuthorIsBot;

        var lastOther = comments.Where(c => !ownerOptions.IsOwner(c.AuthorId) && !c.AuthorIsBot).Select(c => c.CreatedAt).DefaultIfEmpty(NoOtherActivity).Max();
        if (issueByOther && issue.CreatedAt > lastOther)
            lastOther = issue.CreatedAt;
        var lastOwner = comments.Where(c => ownerOptions.IsOwner(c.AuthorId)).Select(c => (DateTimeOffset?)c.CreatedAt).Max();
        if (issueByOwner && (lastOwner is null || issue.CreatedAt > lastOwner))
            lastOwner = issue.CreatedAt;

        issue.LastOtherActivityAt = lastOther;
        issue.LastOwnerReplyAt = lastOwner;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Deletes an issue or pull request that is gone from GitHub, with its comments, inbox entries and plan item. A
    /// pull request's links go with it, and the issues it linked are reported, so the close rule looks at them again.
    /// </summary>
    public async Task RemoveIssueAsync(long issueId, CancellationToken ct)
    {
        // The row before its links, in the order a pull request write and a rebuild take them, so the two never deadlock.
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Issues\" WHERE \"Id\" = {issueId} FOR UPDATE", ct);
        var pull = await db.Issues.Where(i => i.Id == issueId && i.IsPullRequest)
            .Select(i => new { i.RepositoryId, i.Number })
            .SingleOrDefaultAsync(ct);
        if (pull is not null)
        {
            var links = db.PullRequestLinks.Where(l => l.RepositoryId == pull.RepositoryId && l.PullRequestNumber == pull.Number);
            var linked = await links.Select(l => l.IssueNumber).Order().ToListAsync(ct);
            await links.ExecuteDeleteAsync(ct);
            if (linked.Count > 0)
                events.LinksChanged(pull.RepositoryId, linked);
        }
        await db.Issues.Where(i => i.Id == issueId).ExecuteDeleteAsync(ct);
    }

    private static void Apply(Issue stored, GhIssue issue, Actor actor)
    {
        stored.Number = issue.Number;
        stored.Title = issue.Title;
        stored.Body = issue.Body ?? "";
        stored.State = string.Equals(issue.State, "closed", StringComparison.OrdinalIgnoreCase) ? IssueState.Closed : IssueState.Open;
        stored.StateReason = issue.StateReason;
        stored.AuthorLogin = actor.Login;
        stored.IsPullRequest = stored.IsPullRequest || issue.IsPullRequest;
        stored.MergedAt = issue.PullRequest?.MergedAt;
        stored.Labels = issue.Labels.Select(l => new IssueLabel { Name = l.Name, Color = l.Color }).ToList();
        stored.UpdatedAt = issue.UpdatedAt;
        stored.ClosedAt = issue.ClosedAt;
        stored.HtmlUrl = issue.HtmlUrl;
    }

    /// <summary>
    /// Closing moves the plan item to the top of the Done column and keeps the column it left. Reopening moves it to
    /// the top of that column, or of the Inbox column, unless the owner already moved it out of Done while it was closed.
    /// </summary>
    private async Task MovePlanItemAsync(Issue issue, CancellationToken ct)
    {
        var plan = await db.PlanItems.FindAsync([issue.Id], ct);
        var doneId = await ColumnIdAsync(BoardColumnRole.Done, ct);
        if (issue.State == IssueState.Closed)
        {
            if (plan is not null && plan.ColumnId != doneId)
            {
                var rank = await ranks.TopOfAsync(doneId, ct);
                plan.PreviousColumnId = plan.ColumnId;
                plan.ColumnId = doneId;
                plan.Rank = rank;
            }
            return;
        }

        if (plan is null)
        {
            db.PlanItems.Add(await NewPlanItemAsync(issue.Id, ct));
            return;
        }
        if (plan.ColumnId == doneId)
        {
            var target = plan.PreviousColumnId is { } previous && previous != doneId
                ? previous
                : await ColumnIdAsync(BoardColumnRole.Inbox, ct);
            plan.Rank = await ranks.TopOfAsync(target, ct);
            plan.ColumnId = target;
        }
        plan.PreviousColumnId = null;
    }

    /// <summary>A plan item at the top of the Inbox column.</summary>
    private async Task<PlanItem> NewPlanItemAsync(long issueId, CancellationToken ct)
    {
        var inboxId = await ColumnIdAsync(BoardColumnRole.Inbox, ct);
        return new PlanItem { IssueId = issueId, ColumnId = inboxId, Priority = Priority.Normal, Rank = await ranks.TopOfAsync(inboxId, ct) };
    }

    /// <summary>The column with the role. The columns are found by role, so renaming them changes nothing here.</summary>
    private Task<long> ColumnIdAsync(BoardColumnRole role, CancellationToken ct) =>
        db.BoardColumns.Where(c => c.Role == role).Select(c => c.Id).SingleAsync(ct);

    /// <summary>Who did something. GitHub shows a deleted account as a null user.</summary>
    private sealed record Actor(long Id, string Login, bool IsBot, bool IsOwner)
    {
        /// <summary>A person who is neither the owner nor a bot.</summary>
        public bool IsOther => !IsOwner && !IsBot;

        public static Actor From(GhUser? user, OwnerOptions owner) => user is null
            ? new Actor(0, "ghost", false, false)
            : new Actor(user.Id, user.Login, string.Equals(user.Type, "Bot", StringComparison.Ordinal), owner.IsOwner(user.Id));

        public InboxEntry InboxEntry(long issueId, long? commentId, InboxKind kind, DateTimeOffset occurredAt) => new()
        {
            IssueId = issueId,
            CommentId = commentId,
            Kind = kind,
            ActorId = Id,
            ActorLogin = Login,
            ActorIsBot = IsBot,
            OccurredAt = occurredAt,
        };
    }
}
