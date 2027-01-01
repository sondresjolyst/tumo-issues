using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>
/// The Postgres advisory lock the owner write runner holds while it sends. During a rolling update two instances
/// run at once, and GitHub wants one user's writes made one at a time, so only one instance sends. The lock lives
/// on its own connection, so a killed instance lets go of it. Each claim runs on that connection and only while the
/// lock is still held there.
/// </summary>
internal sealed partial class SenderLock : IAsyncDisposable
{
    /// <summary>
    /// Apart from the AppKit keys 0x4150_504B_4954_xxxx, the column lock 7_301_001 and the two-key locks of the
    /// rules.
    /// </summary>
    public const long Key = 0x5449_4953_5752_0001;

    private readonly AsyncServiceScope _scope;
    private readonly AppDbContext _db;
    private readonly ILogger _logger;

    private SenderLock(AsyncServiceScope scope, AppDbContext db, ILogger logger)
    {
        _scope = scope;
        _db = db;
        _logger = logger;
    }

    /// <summary>Waits until no other instance sends, then holds the lock until disposed. Only a stop ends the wait.</summary>
    public static async Task<SenderLock> TakeAsync(IServiceScopeFactory scopes, ILogger logger, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.OpenConnectionAsync(ct);
            if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_lock({Key}) AS \"Value\"").SingleAsync(ct))
            {
                LogWaiting(logger);
                db.Database.SetCommandTimeout(0);
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({Key})", ct);
                db.Database.SetCommandTimeout(null);
            }
            return new SenderLock(scope, db, logger);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    /// <summary>
    /// Takes a queued row for sending. False when another run took it first. Throws
    /// <see cref="SenderLockLostException"/> when the lock is gone, as when its connection broke.
    /// </summary>
    public async Task<bool> ClaimAsync(long id, DateTimeOffset now, CancellationToken ct)
    {
        int claimed;
        try
        {
            claimed = await _db.Database.ExecuteSqlAsync($"""
                UPDATE "OwnerWrites"
                SET "Status" = 'Running', "ClaimedAt" = {now}, "EchoPending" = "Kind" IN ('AddLabel', 'Comment')
                WHERE "Id" = {id} AND "Status" = 'Queued'
                    AND EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND granted AND pid = pg_backend_pid()
                        AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {Key})
                """, ct);
            if (claimed == 1)
                return true;
            if (await HeldAsync(ct))
                return false;
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            throw new SenderLockLostException(ex);
        }
        throw new SenderLockLostException(null);
    }

    private Task<bool> HeldAsync(CancellationToken ct) => _db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (SELECT 1 FROM pg_locks WHERE locktype = 'advisory' AND granted AND pid = pg_backend_pid()
            AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {Key}) AS "Value"
        """).SingleAsync(ct);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({Key})", CancellationToken.None);
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            // A lock whose connection broke is already gone.
            LogUnlockFailed(_logger, ex);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
            await _scope.DisposeAsync();
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Another instance is sending owner writes, so this one waits for the sender lock.")]
    private static partial void LogWaiting(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The sender lock could not be let go, because its connection is gone.")]
    private static partial void LogUnlockFailed(ILogger logger, Exception exception);
}

/// <summary>The runner no longer holds <see cref="SenderLock"/>, so it must not claim another row.</summary>
internal sealed class SenderLockLostException(Exception? inner)
    : Exception("The sender lock is no longer held.", inner);
