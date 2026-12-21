namespace TumoIssues.Api.Models;

/// <summary>A reply the owner writes once and drops into a comment box later.</summary>
public sealed class SavedReply
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
}
