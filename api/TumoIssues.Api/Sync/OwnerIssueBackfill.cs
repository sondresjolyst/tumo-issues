using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Sync;

/// <summary>
/// Gives each open issue the owner opened after its repository's first sync the inbox entry it would get now. Issues
/// the owner opened used to get none. An issue with an entry is skipped, so it changes nothing the second time and
/// runs on every start.
/// </summary>
public static class OwnerIssueBackfill
{
    public static async Task RunAsync(AppDbContext db, OwnerOptions owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(owner);
        var ownerIds = owner.AllowedUserIds;
        var missing = await (
            from i in db.Issues
            join s in db.SyncStates on i.RepositoryId equals s.RepositoryId
            join r in db.Repositories on i.RepositoryId equals r.Id
            where r.RemovedAt == null && !r.Archived && ownerIds.Contains(i.AuthorId) && !i.IsPullRequest && i.State == IssueState.Open && i.DeletedAt == null
                && s.FirstSyncedAt != null && i.CreatedAt >= s.FirstSyncedAt
                && !db.InboxEntries.Any(e => e.IssueId == i.Id && e.CommentId == null)
            select new { i.Id, i.AuthorId, i.AuthorLogin, i.CreatedAt })
            .ToListAsync(ct);
        db.InboxEntries.AddRange(missing.Select(i => new InboxEntry
        {
            IssueId = i.Id,
            Kind = InboxKind.IssueOpened,
            ActorId = i.AuthorId,
            ActorLogin = i.AuthorLogin,
            OccurredAt = i.CreatedAt,
        }));
        await db.SaveChangesAsync(ct);
    }
}
