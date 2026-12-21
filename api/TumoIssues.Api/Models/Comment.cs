namespace TumoIssues.Api.Models;

public sealed class Comment
{
    public long Id { get; set; }
    public long IssueId { get; set; }
    public long AuthorId { get; set; }
    public string AuthorLogin { get; set; } = "";
    public bool AuthorIsBot { get; set; }
    public string Body { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
