using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>
/// Handles <c>repository</c>, <c>installation_repositories</c> and <c>installation</c> events. Repositories are never
/// deleted from the database, because that would take the owner's plan items and notes with them. They get
/// <see cref="Repository.RemovedAt"/> instead.
/// </summary>
[SuppressMessage("Naming", "CA1711", Justification = "It handles one kind of GitHub webhook event, not a .NET event.")]
public sealed class RepositoryEventHandler(AppDbContext db, IssueWriter writer, TimeProvider time, IOptionsMonitor<WebhookOptions> options)
{
    /// <summary>
    /// The repository in the payload is already stored with its new name, visibility and archive flag, so only
    /// a deletion is left to record.
    /// </summary>
    public async Task<bool> HandleRepositoryAsync(string action, long repositoryId, CancellationToken ct)
    {
        switch (action)
        {
            case "renamed" or "archived" or "unarchived" or "privatized" or "publicized":
                return true;
            case "deleted":
                await writer.MarkRepositoriesRemovedAsync(r => r.Id == repositoryId, time.GetUtcNow(), ct);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Added repositories are stored and their IDs put in <paramref name="toSync"/>, removed ones are marked removed.</summary>
    public async Task<bool> HandleInstallationRepositoriesAsync(string action, JsonElement payload, ICollection<long> toSync, CancellationToken ct)
    {
        switch (action)
        {
            case "added":
                var webUrl = options.CurrentValue.WebUrl.TrimEnd('/');
                foreach (var added in Repositories(payload, "repositories_added"))
                {
                    var stored = await db.Repositories.FindAsync([added.Id], ct);
                    if (stored is null)
                    {
                        // The payload has no link or archive flag. The first sync refreshes them.
                        stored = new Repository { Id = added.Id, HtmlUrl = $"{webUrl}/{added.FullName}" };
                        db.Repositories.Add(stored);
                    }
                    stored.Name = added.Name;
                    stored.FullName = added.FullName;
                    stored.Private = added.Private;
                    stored.RemovedAt = null;
                    toSync.Add(added.Id);
                }
                await db.SaveChangesAsync(ct);
                return true;
            case "removed":
                var ids = Repositories(payload, "repositories_removed").Select(r => r.Id).ToList();
                await writer.MarkRepositoriesRemovedAsync(r => ids.Contains(r.Id), time.GetUtcNow(), ct);
                return true;
            default:
                return false;
        }
    }

    /// <summary>A new or unsuspended installation has nothing synced yet, so the caller starts a full run for it.</summary>
    public static bool StartsFullSync(string action) => action is "created" or "unsuspend";

    public async Task<bool> HandleInstallationAsync(string action, CancellationToken ct)
    {
        if (StartsFullSync(action))
            return true;
        if (action != "deleted")
            return false;
        await writer.MarkRepositoriesRemovedAsync(_ => true, time.GetUtcNow(), ct);
        return true;
    }

    private static List<InstallationRepository> Repositories(JsonElement payload, string property) =>
        payload.GetProperty(property).Deserialize<List<InstallationRepository>>() ?? [];

    /// <summary>A repository as the installation events list it, with fewer fields than elsewhere.</summary>
    private sealed record InstallationRepository(
        [property: JsonPropertyName("id")] long Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("full_name")] string FullName,
        [property: JsonPropertyName("private")] bool Private);
}
