namespace TumoIssues.Api.Models;

public enum Priority
{
    High,
    Normal,
    Low,
}

/// <summary>The owner's private plan for one issue. It is never sent to GitHub.</summary>
public sealed class PlanItem
{
    public long IssueId { get; set; }
    public string Column { get; set; } = "";
    public string? PreviousColumn { get; set; }
    public Priority Priority { get; set; } = Priority.Normal;
    public string? Note { get; set; }
    public string Rank { get; set; } = "";
}
