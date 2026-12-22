using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Webhooks;

public enum WebhookOutcome
{
    /// <summary>The delivery was applied, or it had been applied before.</summary>
    Handled,

    /// <summary>The delivery is for an action or an account the app does not follow. Nothing was stored.</summary>
    Ignored,
}

/// <summary>
/// Applies one signed delivery. The delivery ID and every change it makes are saved in one transaction, so a
/// redelivery changes nothing, also when it arrives while the first one is still being applied. The rules the
/// delivery fires run in the same transaction.
/// </summary>
public sealed partial class WebhookDispatcher(
    AppDbContext db,
    IssueWriter writer,
    IssueEventHandler issues,
    CommentEventHandler comments,
    PullRequestEventHandler pullRequests,
    LabelEventHandler labels,
    RepositoryEventHandler repositories,
    RuleEvents ruleEvents,
    RuleEngine rules,
    IOwnerWriteSignal ownerWrites,
    SyncQueue syncQueue,
    TimeProvider time,
    IOptionsMonitor<OwnerOptions> owner,
    ILogger<WebhookDispatcher> logger)
{
    public static readonly IReadOnlySet<string> Events = new HashSet<string>(StringComparer.Ordinal)
    {
        "issues", "issue_comment", "pull_request", "label", "repository", "installation_repositories", "installation",
    };

    private const string DeliveryKey = "PK_WebhookDeliveries";

    public async Task<WebhookOutcome> DispatchAsync(Guid deliveryId, string eventName, JsonElement payload, CancellationToken ct)
    {
        if (!IsForOwner(payload))
            return WebhookOutcome.Ignored;
        if (await db.WebhookDeliveries.AnyAsync(d => d.DeliveryId == deliveryId, ct))
            return WebhookOutcome.Handled;

        // A second try covers a catch-up sync that stored the same new issue or comment at the same moment.
        var toSync = new List<long>();
        var queued = false;
        try
        {
            var outcome = await db.RetryOnUniqueViolationAsync(async () =>
            {
                toSync.Clear();
                queued = false;
                // What a failed try reported is gone with its rollback.
                ruleEvents.Clear();
                await using var transaction = await db.Database.BeginTransactionAsync(ct);
                // The delivery row is written first, so a concurrent duplicate waits on it and then fails on its key.
                db.WebhookDeliveries.Add(new WebhookDelivery { DeliveryId = deliveryId, Event = eventName, ReceivedAt = time.GetUtcNow() });
                await db.SaveChangesAsync(ct);

                if (!await ApplyAsync(eventName, payload, toSync, ct))
                    return WebhookOutcome.Ignored;

                queued = await rules.FireAsync(ct);
                await transaction.CommitAsync(ct);
                return WebhookOutcome.Handled;
            }, constraint => constraint != DeliveryKey);
            if (outcome == WebhookOutcome.Ignored)
                return outcome;
        }
        catch (DbUpdateException ex) when (UniqueViolationRetry.ConstraintOf(ex) == DeliveryKey)
        {
            return WebhookOutcome.Handled;
        }

        if (queued)
            ownerWrites.Wake();
        foreach (var repositoryId in toSync)
        {
            if (!syncQueue.TryEnqueue(repositoryId))
                LogQueueFull(logger, repositoryId);
        }
        if (eventName == "installation" && payload.TryGetProperty("action", out var action) && action.ValueKind == JsonValueKind.String && RepositoryEventHandler.StartsFullSync(action.GetString()!))
            syncQueue.RequestFullRun();
        return WebhookOutcome.Handled;
    }

    private async Task<bool> ApplyAsync(string eventName, JsonElement payload, List<long> toSync, CancellationToken ct)
    {
        long? repositoryId = null;
        if (payload.TryGetProperty("repository", out var repositoryJson) && repositoryJson.ValueKind == JsonValueKind.Object)
        {
            var repository = repositoryJson.Deserialize<GhRepository>()!;
            await writer.UpsertRepositoryAsync(repository, ct);
            repositoryId = repository.Id;
        }

        var action = payload.TryGetProperty("action", out var actionJson) ? actionJson.GetString() ?? "" : "";
        var handled = (eventName, repositoryId) switch
        {
            ("issues", { } id) => await issues.HandleAsync(action, payload, id, ct),
            ("issue_comment", { } id) => await comments.HandleAsync(action, payload, id, ct),
            ("pull_request", { } id) => await pullRequests.HandleAsync(action, payload, id, ct),
            ("label", { } id) => await labels.HandleAsync(action, payload, id, ct),
            ("repository", { } id) => await repositories.HandleRepositoryAsync(action, id, ct),
            ("installation_repositories", _) => await repositories.HandleInstallationRepositoriesAsync(action, payload, toSync, ct),
            ("installation", _) => await repositories.HandleInstallationAsync(action, ct),
            _ => false,
        };

        if (handled && repositoryId is { } touched)
            await TouchAsync(touched, ct);
        return handled;
    }

    private async Task TouchAsync(long repositoryId, CancellationToken ct)
    {
        var state = await db.SyncStates.FindAsync([repositoryId], ct);
        if (state is null)
        {
            state = new SyncState { RepositoryId = repositoryId };
            db.SyncStates.Add(state);
        }
        state.LastWebhookAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Only repositories of the owner are mirrored, so a delivery from an installation on another account,
    /// should the App ever allow one, changes nothing.
    /// </summary>
    private bool IsForOwner(JsonElement payload)
    {
        if (payload.TryGetProperty("repository", out var repository) && repository.ValueKind == JsonValueKind.Object)
            return owner.CurrentValue.IsOwner(repository.GetProperty("owner").GetProperty("id").GetInt64());
        if (payload.TryGetProperty("installation", out var installation) && installation.TryGetProperty("account", out var account))
            return owner.CurrentValue.IsOwner(account.GetProperty("id").GetInt64());
        return false;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sync queue is full, so repository {RepositoryId} waits for the next catch-up run.")]
    private static partial void LogQueueFull(ILogger logger, long repositoryId);
}
