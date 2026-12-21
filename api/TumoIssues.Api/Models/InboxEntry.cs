namespace TumoIssues.Api.Models;

public enum InboxKind
{
    IssueOpened,
    CommentCreated,
}

/// <summary>One thing that happened on an issue that the owner has not triaged yet.</summary>
public sealed class InboxEntry
{
    public long Id { get; set; }
    public long IssueId { get; set; }
    public long? CommentId { get; set; }
    public InboxKind Kind { get; set; }
    public long ActorId { get; set; }
    public string ActorLogin { get; set; } = "";
    public bool ActorIsBot { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset? TriagedAt { get; set; }
}
