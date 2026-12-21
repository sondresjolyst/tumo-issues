namespace TumoIssues.Api.Sync;

/// <summary>The catch-up sync settings, bound from the <c>Sync</c> section.</summary>
public sealed class SyncOptions
{
    /// <summary>The time between two catch-up runs.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromHours(1);
}
