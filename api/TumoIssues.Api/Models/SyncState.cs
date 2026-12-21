namespace TumoIssues.Api.Models;

public sealed class SyncState
{
    public long RepositoryId { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
    public DateTimeOffset? LastWebhookAt { get; set; }
}
