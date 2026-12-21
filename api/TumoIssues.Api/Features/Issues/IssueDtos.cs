using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Issues;

public sealed record IssueLabelDto(string Name, string Color);

public sealed record CommentDto(long Id, string AuthorLogin, bool AuthorIsBot, string Body, DateTimeOffset CreatedAt);

/// <summary>The owner's private plan for an issue.</summary>
public sealed record PlanDto(long ColumnId, long? PreviousColumnId, Priority Priority, string? Note, string Rank);

/// <summary>The issue with its comments. <see cref="Plan"/> is null until the issue has been planned.</summary>
public sealed record IssueDetailDto(
    long Id,
    long RepositoryId,
    string RepoName,
    int Number,
    string Title,
    string Body,
    IssueState State,
    string AuthorLogin,
    bool AuthorIsBot,
    DateTimeOffset CreatedAt,
    string HtmlUrl,
    IssueLabelDto[] Labels,
    CommentDto[] Comments,
    PlanDto? Plan);
