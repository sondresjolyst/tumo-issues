namespace TumoIssues.Api.Models;

public sealed class SyncState
{
    public long RepositoryId { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }

    /// <summary>
    /// When the repository's first sync started, which is when activity starts to count as new. A repository that
    /// gets a first sync again, such as one installed again, gets a new time.
    /// </summary>
    public DateTimeOffset? FirstSyncedAt { get; set; }
    public DateTimeOffset? LastWebhookAt { get; set; }
}
