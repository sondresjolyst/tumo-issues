using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Issues;

public sealed record IssueLabelDto(string Name, string Color);

public sealed record CommentDto(long Id, string AuthorLogin, bool AuthorIsBot, string Body, DateTimeOffset CreatedAt);

/// <summary>The owner's private plan for an issue.</summary>
public sealed record PlanDto(long ColumnId, long? PreviousColumnId, Priority Priority, string? Note, string Rank);

/// <summary>A pull request that closes the issue. <see cref="State"/> is <c>open</c>, <c>merged</c> or <c>closed</c>.</summary>
public sealed record LinkedPullRequestDto(int Number, string Title, string State, string HtmlUrl, string AuthorLogin);

/// <summary>A page of an issue's comments, newest first.</summary>
public sealed record CommentPage(int Limit, int Offset);

/// <summary>
/// The issue with its comments. <see cref="Plan"/> is null until the issue has been planned. <see cref="CommentCount"/>
/// counts all comments, also those a <see cref="CommentPage"/> left out.
/// </summary>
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
    PlanDto? Plan,
    LinkedPullRequestDto[] LinkedPullRequests,
    int CommentCount);
