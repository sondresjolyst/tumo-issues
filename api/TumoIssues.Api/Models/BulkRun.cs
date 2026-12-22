namespace TumoIssues.Api.Models;

/// <summary>
/// One bulk GitHub action from the lists. Each issue is an <see cref="OwnerWrite"/> of the run, in request order by
/// <see cref="OwnerWrite.Position"/>, so its writes are deleted with it.
/// </summary>
public sealed class BulkRun
{
    public long Id { get; set; }

    /// <summary>The bulk action, such as <c>close</c>.</summary>
    public string Action { get; set; } = "";

    /// <summary>The label for a label action.</summary>
    public string? Label { get; set; }

    /// <summary>How many issues the run holds.</summary>
    public int Total { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
