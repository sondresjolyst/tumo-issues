namespace TumoIssues.Api.Models;

/// <summary>A GitHub repository the owner's issues are mirrored from. The id is GitHub's.</summary>
public sealed class Repository
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string FullName { get; set; } = "";
    public bool Private { get; set; }
    public bool Archived { get; set; }
    public string HtmlUrl { get; set; } = "";

    /// <summary>False when issues are turned off on GitHub, as they are on a fork by default. The sync skips it and the repo list leaves it out.</summary>
    public bool HasIssues { get; set; } = true;

    public DateTimeOffset? RemovedAt { get; set; }
}
