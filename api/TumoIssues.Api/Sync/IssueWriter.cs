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
/// the stored one is skipped, because GitHub can deliver events out of order.
/// </summary>
public sealed class IssueWriter(AppDbContext db, BoardRanks ranks, IOptionsMonitor<OwnerOptions> owner)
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

    public async Task UpsertIssueAsync(GhIssue issue, long repositoryId, bool createInbox, CancellationToken ct)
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
                await ReplaceLinksAsync(stored, ct);
            if (!stored.IsPullRequest && stored.State == IssueState.Open)
                db.PlanItems.Add(await NewPlanItemAsync(stored.Id, ct));
            db.Issues.Add(stored);
            if (createInbox && !actor.IsOwner && !stored.IsPullRequest)
                db.InboxEntries.Add(actor.InboxEntry(stored.Id, null, InboxKind.IssueOpened, issue.CreatedAt));
        }
        else
        {
            // A comment delivered before its issue's opened event stores the issue without an entry, so the entry
            // is added now. It is checked with a query, because a unique violation would roll back the whole delivery.
            if (createInbox && !actor.IsOwner && !stored.IsPullRequest && !issue.IsPullRequest
                && !await db.InboxEntries.AnyAsync(e => e.IssueId == stored.Id && e.CommentId == null, ct))
            {
                db.InboxEntries.Add(actor.InboxEntry(stored.Id, null, InboxKind.IssueOpened, issue.CreatedAt));
                await db.SaveChangesAsync(ct);
            }

            if (stored.UpdatedAt > issue.UpdatedAt)
                return;
            var wasOpen = stored.State == IssueState.Open;
            Apply(stored, issue, actor);
            if (stored.IsPullRequest)
                await ReplaceLinksAsync(stored, ct);
            if (!stored.IsPullRequest && wasOpen != (stored.State == IssueState.Open))
                await MovePlanItemAsync(stored, ct);
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>Makes the stored links of a pull request equal to what its body closes now.</summary>
    private async Task ReplaceLinksAsync(Issue pull, CancellationToken ct)
    {
        var fullName = await db.Repositories.Where(r => r.Id == pull.RepositoryId).Select(r => r.FullName).SingleAsync(ct);
        var stored = await db.PullRequestLinks
            .Where(l => l.RepositoryId == pull.RepositoryId && l.PullRequestNumber == pull.Number)
            .ToListAsync(ct);
        PullRequestLinks.Replace(db, stored, pull.RepositoryId, fullName, pull.Number, pull.Body);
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
        stored.Labels = labels.Select(l => new IssueLabel { Name = l.Name, Color = l.Color }).ToList();
        await db.SaveChangesAsync(ct);
    }

    public async Task UpsertCommentAsync(GhComment comment, long issueId, bool createInbox, CancellationToken ct)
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
            if (createInbox && !actor.IsOwner && !issue.IsPullRequest)
                db.InboxEntries.Add(actor.InboxEntry(issueId, comment.Id, InboxKind.CommentCreated, comment.CreatedAt));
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

    /// <summary>Deletes an issue that was deleted or transferred on GitHub, with its comments, inbox entries and plan item.</summary>
    public async Task RemoveIssueAsync(long issueId, CancellationToken ct) =>
        await db.Issues.Where(i => i.Id == issueId).ExecuteDeleteAsync(ct);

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
