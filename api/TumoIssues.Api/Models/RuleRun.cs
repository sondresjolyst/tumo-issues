namespace TumoIssues.Api.Models;

/// <summary>What became of one action of a rule run.</summary>
public sealed class RuleRunStep
{
    public RuleActionKind Kind { get; set; }
    public string? Value { get; set; }
    public string Status { get; set; } = "";
    public string? Code { get; set; }

    /// <summary>The queued GitHub write that carries out this step, for steps that write to GitHub.</summary>
    public long? OwnerWriteId { get; set; }
}

/// <summary>
/// One time a rule acted on an issue. The event key makes a rule act at most once per event. The issue has no
/// foreign key, so the log outlives a deleted issue.
/// </summary>
public sealed class RuleRun
{
    public long Id { get; set; }
    public long RuleId { get; set; }
    public string EventKey { get; set; } = "";
    public long IssueId { get; set; }
    public string RepoName { get; set; } = "";
    public int Number { get; set; }
    public DateTimeOffset FiredAt { get; set; }
    public List<RuleRunStep> Steps { get; set; } = [];
}
