using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>Handles <c>pull_request</c> events. Pull requests are stored as issues marked as pull requests.</summary>
[SuppressMessage("Naming", "CA1711", Justification = "It handles one kind of GitHub webhook event, not a .NET event.")]
public sealed class PullRequestEventHandler(IssueWriter writer)
{
    public async Task<bool> HandleAsync(string action, JsonElement payload, long repositoryId, CancellationToken ct)
    {
        if (action is not ("opened" or "edited" or "closed" or "reopened"))
            return false;

        var pull = payload.GetProperty("pull_request").Deserialize<WebhookPullRequest>()!;
        await writer.UpsertIssueAsync(pull.ToIssue(), repositoryId, createInbox: false, ct);
        return true;
    }

    /// <summary>The parts of a webhook pull request that are stored. Its ID is not the ID of the same pull request as an issue.</summary>
    private sealed record WebhookPullRequest(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("number")] int Number,
        [property: JsonPropertyName("title")] string Title,
        [property: JsonPropertyName("body")] string? Body,
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("user")] GhUser? User,
        [property: JsonPropertyName("labels")] IReadOnlyList<GhLabel> Labels,
        [property: JsonPropertyName("created_at")] DateTimeOffset CreatedAt,
        [property: JsonPropertyName("updated_at")] DateTimeOffset UpdatedAt,
        [property: JsonPropertyName("closed_at")] DateTimeOffset? ClosedAt,
        [property: JsonPropertyName("merged_at")] DateTimeOffset? MergedAt,
        [property: JsonPropertyName("html_url")] string HtmlUrl)
    {
        public GhIssue ToIssue() => new(Id, Number, Title, Body, State, null, User, Labels,
            new GhPullRequestRef(MergedAt), CreatedAt, UpdatedAt, ClosedAt, HtmlUrl);
    }
}
