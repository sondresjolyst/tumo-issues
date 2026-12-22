using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Rules;

/// <summary>Keeps the stored <see cref="PullRequestLink"/> rows of a pull request equal to what its body closes.</summary>
public static class PullRequestLinks
{
    /// <summary>
    /// Tracks the changes that make the stored links of one pull request equal to its body. A link to the pull
    /// request's own number is dropped. The caller saves.
    /// </summary>
    public static void Replace(AppDbContext db, IEnumerable<PullRequestLink> stored, long repositoryId, string repositoryFullName, int pullRequestNumber, string? body)
    {
        ArgumentNullException.ThrowIfNull(db);
        var wanted = new HashSet<int>(ClosingReferences.Parse(body, repositoryFullName));
        wanted.Remove(pullRequestNumber);
        foreach (var link in stored)
        {
            if (!wanted.Remove(link.IssueNumber))
                db.PullRequestLinks.Remove(link);
        }
        foreach (var issueNumber in wanted)
            db.PullRequestLinks.Add(new PullRequestLink { RepositoryId = repositoryId, PullRequestNumber = pullRequestNumber, IssueNumber = issueNumber });
    }

    /// <summary>
    /// Builds the links of every stored pull request from its stored body. Pull requests stored before links existed
    /// get theirs this way. It changes nothing when the links are already right, so it runs on every start.
    /// </summary>
    public static async Task RebuildAsync(AppDbContext db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var pulls = await db.Issues
            .Where(i => i.IsPullRequest)
            .Join(db.Repositories, i => i.RepositoryId, r => r.Id, (i, r) => new { i.RepositoryId, r.FullName, i.Number, i.Body })
            .ToListAsync(ct);
        var stored = (await db.PullRequestLinks.ToListAsync(ct))
            .ToLookup(l => (l.RepositoryId, l.PullRequestNumber));
        foreach (var pull in pulls)
            Replace(db, stored[(pull.RepositoryId, pull.Number)], pull.RepositoryId, pull.FullName, pull.Number, pull.Body);
        await db.SaveChangesAsync(ct);
    }
}
