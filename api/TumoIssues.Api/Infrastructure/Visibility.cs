using TumoIssues.Api.Models;

namespace TumoIssues.Api.Infrastructure;

/// <summary>The one definition of what the owner sees, so every list and count agrees.</summary>
public static class Visibility
{
    /// <summary>Leaves out the entries made by a hidden bot.</summary>
    public static IQueryable<InboxEntry> WithoutHiddenBots(this IQueryable<InboxEntry> entries, AppDbContext db) =>
        entries.Where(e => !db.HiddenBots.Any(h => h.ActorId == e.ActorId));

    /// <summary>
    /// Issues that count: not a pull request, not deleted, in a repository that is not removed, not archived
    /// and has issues, and not written by a hidden bot.
    /// </summary>
    public static IQueryable<Issue> ListedIssues(AppDbContext db) =>
        from i in db.Issues
        where !i.IsPullRequest && i.DeletedAt == null
            && db.Repositories.Any(r => r.Id == i.RepositoryId && r.RemovedAt == null && !r.Archived && r.HasIssues)
            && !db.HiddenBots.Any(h => h.ActorId == i.AuthorId)
        select i;
}
