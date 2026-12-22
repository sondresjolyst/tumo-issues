using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Rules;

/// <summary>
/// A pull request that closes an issue, as stored. It has init properties and no constructor arguments, because EF
/// cannot filter or group a query that projects through a constructor.
/// </summary>
public sealed record LinkedPullRequestRow
{
    public required long IssueId { get; init; }
    public required int Number { get; init; }
    public required string Title { get; init; }
    public required IssueState State { get; init; }
    public required DateTimeOffset? MergedAt { get; init; }
    public required string HtmlUrl { get; init; }
    public required string AuthorLogin { get; init; }
}

public static class LinkedPullRequests
{
    /// <summary>
    /// The stored pull requests linked to each stored issue. A link to a pull request that is not stored or is deleted
    /// gives no row.
    /// </summary>
    public static IQueryable<LinkedPullRequestRow> For(AppDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return
            from l in db.PullRequestLinks
            join i in db.Issues on new { l.RepositoryId, Number = l.IssueNumber } equals new { i.RepositoryId, i.Number }
            join p in db.Issues on new { l.RepositoryId, Number = l.PullRequestNumber } equals new { p.RepositoryId, p.Number }
            where !i.IsPullRequest && p.IsPullRequest && p.DeletedAt == null
            select new LinkedPullRequestRow
            {
                IssueId = i.Id,
                Number = p.Number,
                Title = p.Title,
                State = p.State,
                MergedAt = p.MergedAt,
                HtmlUrl = p.HtmlUrl,
                AuthorLogin = p.AuthorLogin,
            };
    }

    /// <summary>The state shown to the owner: <c>open</c>, <c>merged</c> or <c>closed</c> without merging.</summary>
    public static string StateName(IssueState state, DateTimeOffset? mergedAt) =>
        mergedAt is not null ? "merged" : state == IssueState.Open ? "open" : "closed";
}
