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
    public long ColumnId { get; set; }

    /// <summary>The column a closed issue left, so reopening puts it back there.</summary>
    public long? PreviousColumnId { get; set; }

    public Priority Priority { get; set; } = Priority.Normal;
    public string? Note { get; set; }

    /// <summary>The place in its column, a key from <c>RankKeys</c>. Lower sorts first.</summary>
    public string Rank { get; set; } = "";
}
