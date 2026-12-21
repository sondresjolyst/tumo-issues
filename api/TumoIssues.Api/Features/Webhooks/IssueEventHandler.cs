using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>Handles <c>issues</c> events.</summary>
[SuppressMessage("Naming", "CA1711", Justification = "It handles one kind of GitHub webhook event, not a .NET event.")]
public sealed class IssueEventHandler(IssueWriter writer)
{
    public async Task<bool> HandleAsync(string action, JsonElement payload, long repositoryId, CancellationToken ct)
    {
        var issue = payload.GetProperty("issue").Deserialize<GhIssue>()!;
        switch (action)
        {
            case "opened" or "edited" or "closed" or "reopened" or "labeled" or "unlabeled":
                // Only a new issue goes to the inbox. Other actions on an issue the app has not stored yet,
                // such as in a repository waiting for its first sync, must not fill the inbox with old issues.
                await writer.UpsertIssueAsync(issue, repositoryId, createInbox: action == "opened", ct);
                return true;
            case "deleted" or "transferred":
                // The transferred issue gets a new ID in its new repository, which sends its own events.
                if (await writer.FindIssueIdAsync(repositoryId, issue.Number, ct) is { } storedId)
                    await writer.RemoveIssueAsync(storedId, ct);
                return true;
            default:
                return false;
        }
    }
}
