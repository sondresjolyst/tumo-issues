using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Webhooks;

/// <summary>Handles <c>label</c> events by renaming, recoloring or removing the label on the stored issues of the repository.</summary>
[SuppressMessage("Naming", "CA1711", Justification = "It handles one kind of GitHub webhook event, not a .NET event.")]
public sealed class LabelEventHandler(AppDbContext db)
{
    public async Task<bool> HandleAsync(string action, JsonElement payload, long repositoryId, CancellationToken ct)
    {
        if (action is not ("edited" or "deleted"))
            return false;

        var label = payload.GetProperty("label").Deserialize<GhLabel>()!;
        var oldName = payload.TryGetProperty("changes", out var changes)
            && changes.TryGetProperty("name", out var name)
            && name.TryGetProperty("from", out var from)
            ? from.GetString() ?? label.Name
            : label.Name;

        var issues = await db.Issues
            .Where(i => i.RepositoryId == repositoryId && i.Labels.Any(l => l.Name == oldName))
            .ToListAsync(ct);
        foreach (var issue in issues)
        {
            issue.Labels = action == "deleted"
                ? issue.Labels.Where(l => l.Name != oldName).ToList()
                : issue.Labels.Select(l => l.Name == oldName ? new IssueLabel { Name = label.Name, Color = label.Color } : l).ToList();
        }
        await db.SaveChangesAsync(ct);
        return true;
    }
}
