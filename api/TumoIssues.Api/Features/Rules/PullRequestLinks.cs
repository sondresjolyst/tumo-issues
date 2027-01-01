using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Rules;

/// <summary>Keeps the stored <see cref="PullRequestLink"/> rows of a pull request equal to what its body closes.</summary>
public static class PullRequestLinks
{
    /// <summary>
    /// The version of the rules <see cref="ClosingReferences"/> reads links by. Raise it with any change to those
    /// rules, so the next start builds the links of every stored pull request again.
    /// </summary>
    public const int RulesVersion = 1;

    /// <summary>
    /// Tracks the changes that make the stored links of one pull request equal to its body, and returns the issue
    /// numbers it links now. A link to the pull request's own number is dropped. The caller saves.
    /// </summary>
    public static IReadOnlySet<int> Replace(AppDbContext db, IEnumerable<PullRequestLink> stored, long repositoryId, string repositoryFullName, int pullRequestNumber, string? body)
    {
        ArgumentNullException.ThrowIfNull(db);
        var wanted = new HashSet<int>(ClosingReferences.Parse(body, repositoryFullName));
        wanted.Remove(pullRequestNumber);
        var missing = new HashSet<int>(wanted);
        foreach (var link in stored)
        {
            if (!missing.Remove(link.IssueNumber))
                db.PullRequestLinks.Remove(link);
        }
        foreach (var issueNumber in missing)
            db.PullRequestLinks.Add(new PullRequestLink { RepositoryId = repositoryId, PullRequestNumber = pullRequestNumber, IssueNumber = issueNumber });
        return wanted;
    }

    /// <summary>
    /// Builds the links of each stored pull request whose links were built with older rules than
    /// <see cref="RulesVersion"/>, <paramref name="batchSize"/> at a time, and stamps them with it. With every pull
    /// request current it reads no body, so it runs on every start.
    /// </summary>
    public static async Task RebuildAsync(AppDbContext db, CancellationToken ct, int batchSize = 200)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var after = long.MinValue;
        int count;
        do
        {
            var pulls = await db.Issues
                .Where(i => i.IsPullRequest && i.DeletedAt == null && i.LinksVersion < RulesVersion && i.Id > after)
                .OrderBy(i => i.Id)
                .Take(batchSize)
                .Join(db.Repositories, i => i.RepositoryId, r => r.Id, (i, r) => new { i.Id, i.RepositoryId, r.FullName, i.Number, i.Body })
                .OrderBy(p => p.Id)
                .ToListAsync(ct);
            count = pulls.Count;
            if (count == 0)
                return;
            var ids = pulls.Select(p => p.Id).ToList();
            var stored = (await db.PullRequestLinks
                    .Where(l => db.Issues.Any(i => ids.Contains(i.Id) && i.RepositoryId == l.RepositoryId && i.Number == l.PullRequestNumber))
                    .ToListAsync(ct))
                .ToLookup(l => (l.RepositoryId, l.PullRequestNumber));
            foreach (var pull in pulls)
                Replace(db, stored[(pull.RepositoryId, pull.Number)], pull.RepositoryId, pull.FullName, pull.Number, pull.Body);
            await db.SaveChangesAsync(ct);
            // Only once the links are saved. A stop in between leaves the batch stale, and the next start builds the
            // same links again.
            await db.Issues
                .Where(i => ids.Contains(i.Id))
                .ExecuteUpdateAsync(s => s.SetProperty(i => i.LinksVersion, RulesVersion), ct);
            db.ChangeTracker.Clear();
            after = ids[^1];
        }
        while (count == batchSize);
    }
}
