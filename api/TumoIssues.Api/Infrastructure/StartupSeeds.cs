using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Infrastructure;

/// <summary>
/// The seeds every start runs, in one transaction under a Postgres advisory lock, so instances that start together
/// take turns. A webhook can store the same inbox entry meanwhile, and the second try then finds it.
/// </summary>
public static class StartupSeeds
{
    /// <summary>
    /// Apart from the AppKit keys 0x4150_504B_4954_xxxx, the column lock 7_301_001 and the two-key locks of the
    /// rules.
    /// </summary>
    internal const long LockKey = 0x5449_4953_5345_0001;

    public static Task RunAsync(AppDbContext db, OwnerOptions owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(owner);
        return db.RetryOnUniqueViolationAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})", ct);
            await PullRequestLinks.RebuildAsync(db, ct);
            await OwnerIssueBackfill.RunAsync(db, owner, ct);
            await transaction.CommitAsync(ct);
        });
    }
}
