using Microsoft.EntityFrameworkCore;
using Npgsql;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Infrastructure;

/// <summary>
/// Webhooks and the catch-up sync can store the same new issue or comment at the same moment. The slower writer then
/// fails on a unique index, and a second try from a clear change tracker finds the stored row and updates it instead.
/// </summary>
public static class UniqueViolationRetry
{
    /// <summary>
    /// Runs <paramref name="attempt"/>, and once more when it fails on a unique index whose name
    /// <paramref name="retry"/> accepts (every name when it is null). Each try starts from a clear change tracker.
    /// </summary>
    public static async Task<T> RetryOnUniqueViolationAsync<T>(this AppDbContext db, Func<Task<T>> attempt, Func<string, bool>? retry = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(attempt);
        for (var tries = 1; ; tries++)
        {
            db.ChangeTracker.Clear();
            try
            {
                return await attempt();
            }
            catch (DbUpdateException ex) when (tries == 1 && ConstraintOf(ex) is { } constraint && (retry is null || retry(constraint)))
            {
                // The other writer's row is committed now, so the next try reads it.
            }
            catch (DbUpdateConcurrencyException) when (tries == 1)
            {
                // Another writer changed a plan item meanwhile, so the next try reads its version.
            }
        }
    }

    /// <inheritdoc cref="RetryOnUniqueViolationAsync{T}"/>
    public static Task RetryOnUniqueViolationAsync(this AppDbContext db, Func<Task> attempt) =>
        db.RetryOnUniqueViolationAsync(async () =>
        {
            await attempt();
            return true;
        });

    /// <summary>True when the save failed because a row it points at, such as a deleted column, is gone.</summary>
    public static bool IsForeignKeyViolation(DbUpdateException ex) =>
        ex?.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    /// <summary>The name of the unique index the save failed on, empty when Postgres names none, or null for another failure.</summary>
    public static string? ConstraintOf(DbUpdateException ex) =>
        ex?.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
            ? postgres.ConstraintName ?? ""
            : null;
}
