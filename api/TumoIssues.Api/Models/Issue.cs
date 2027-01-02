namespace TumoIssues.Api.Models;

public enum IssueState
{
    Open,
    Closed,
}

/// <summary>
/// An issue or pull request mirrored from GitHub. It has no reply when it is open and
/// <see cref="LastOwnerReplyAt"/> is null or older than <see cref="LastOtherActivityAt"/>.
/// Only activity by people who are not bots counts as other activity.
/// </summary>
public sealed class Issue
{
    public long Id { get; set; }
    public long RepositoryId { get; set; }
    public int Number { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public IssueState State { get; set; }
    public string? StateReason { get; set; }
    public long AuthorId { get; set; }
    public string AuthorLogin { get; set; } = "";
    public bool AuthorIsBot { get; set; }
    public bool IsPullRequest { get; set; }
    public DateTimeOffset? MergedAt { get; set; }
    public List<IssueLabel> Labels { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string HtmlUrl { get; set; } = "";
    public DateTimeOffset? LastOwnerReplyAt { get; set; }
    public DateTimeOffset LastOtherActivityAt { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }

    /// <summary>The <see cref="Features.Rules.PullRequestLinks.RulesVersion"/> a pull request's stored links were built with.</summary>
    public int LinksVersion { get; set; }

    /// <summary>
    /// The <see cref="UpdatedAt"/> of the pull request body its stored links were built from. It differs from
    /// <see cref="UpdatedAt"/> when an older release stored a newer body next to links that newer rules built.
    /// </summary>
    public DateTimeOffset? LinksBuiltAt { get; set; }
}
