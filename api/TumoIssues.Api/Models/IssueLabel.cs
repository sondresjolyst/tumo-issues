namespace TumoIssues.Api.Models;

/// <summary>A label on an issue, stored inside the issue row as json.</summary>
public sealed class IssueLabel
{
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
}
