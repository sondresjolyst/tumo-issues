using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>Handles <c>issue_comment</c> events, on issues and on pull requests.</summary>
[SuppressMessage("Naming", "CA1711", Justification = "It handles one kind of GitHub webhook event, not a .NET event.")]
public sealed class CommentEventHandler(IssueWriter writer)
{
    public async Task<bool> HandleAsync(string action, JsonElement payload, long repositoryId, CancellationToken ct)
    {
        var comment = payload.GetProperty("comment").Deserialize<GhComment>()!;
        switch (action)
        {
            case "created" or "edited":
                // The issue may be new to the app when its own event was missed, so it is stored first. Only the
                // new comment goes to the inbox, never an old issue or an edited comment the app has not stored yet.
                var issue = payload.GetProperty("issue").Deserialize<GhIssue>()!;
                await writer.UpsertIssueAsync(issue, repositoryId, createInbox: false, ct);
                var issueId = await writer.FindIssueIdAsync(repositoryId, issue.Number, ct)
                    ?? throw new InvalidOperationException("The issue of the comment was not stored.");
                await writer.UpsertCommentAsync(comment, issueId, createInbox: action == "created", ct);
                return true;
            case "deleted":
                await writer.DeleteCommentAsync(comment.Id, ct);
                return true;
            default:
                return false;
        }
    }
}
