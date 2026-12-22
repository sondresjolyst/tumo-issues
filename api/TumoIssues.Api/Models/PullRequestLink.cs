namespace TumoIssues.Api.Models;

/// <summary>
/// A pull request that closes an issue of its repository when it merges. Both are kept by number, so a link to an
/// issue that is not stored yet counts once the issue arrives.
/// </summary>
public sealed class PullRequestLink
{
    public long RepositoryId { get; set; }
    public int PullRequestNumber { get; set; }
    public int IssueNumber { get; set; }
}
