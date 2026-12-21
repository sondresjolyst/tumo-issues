using System.Globalization;
using System.Text.Json.Serialization;

namespace TumoIssues.Api.GitHub;

public sealed record GhRepositoryOwner([property: JsonPropertyName("id")] long Id);

public sealed record GhRepository(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("full_name")] string FullName,
    [property: JsonPropertyName("private")] bool Private,
    [property: JsonPropertyName("archived")] bool Archived,
    [property: JsonPropertyName("html_url")] string HtmlUrl,
    [property: JsonPropertyName("owner")] GhRepositoryOwner Owner,
    [property: JsonPropertyName("has_issues")] bool HasIssues = true);

public sealed record GhUser(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("login")] string Login,
    [property: JsonPropertyName("type")] string Type);

public sealed record GhLabel(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("color")] string Color);

/// <summary>Present on an issue that is a pull request.</summary>
public sealed record GhPullRequestRef([property: JsonPropertyName("merged_at")] DateTimeOffset? MergedAt);

public sealed record GhIssue(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("number")] int Number,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("state_reason")] string? StateReason,
    [property: JsonPropertyName("user")] GhUser? User,
    [property: JsonPropertyName("labels")] IReadOnlyList<GhLabel> Labels,
    [property: JsonPropertyName("pull_request")] GhPullRequestRef? PullRequest,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("closed_at")] DateTimeOffset? ClosedAt,
    [property: JsonPropertyName("html_url")] string HtmlUrl)
{
    [JsonIgnore]
    public bool IsPullRequest => PullRequest is not null;
}

public sealed record GhComment(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("issue_url")] string IssueUrl,
    [property: JsonPropertyName("user")] GhUser? User,
    [property: JsonPropertyName("body")] string? Body,
    [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt)
{
    /// <summary>The number of the issue the comment is on, the last segment of <c>issue_url</c>.</summary>
    [JsonIgnore]
    public int IssueNumber =>
        int.Parse(IssueUrl[(IssueUrl.LastIndexOf('/') + 1)..], CultureInfo.InvariantCulture);
}
