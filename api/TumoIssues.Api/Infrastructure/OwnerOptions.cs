namespace TumoIssues.Api.Infrastructure;

/// <summary>Who counts as the owner, bound from the <c>GitHub</c> section.</summary>
public sealed class OwnerOptions
{
    /// <summary>The numeric GitHub user IDs of the owner, the same list that may sign in.</summary>
    public long[] AllowedUserIds { get; set; } = [];

    /// <summary>Whether a GitHub actor is the owner.</summary>
    public bool IsOwner(long actorId) => AllowedUserIds.Contains(actorId);
}
