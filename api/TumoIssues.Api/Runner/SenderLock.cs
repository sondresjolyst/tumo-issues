using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>
/// The Postgres advisory lock the owner write runner holds while it sends. During a rolling update two instances
/// run at once, and GitHub wants one user's writes made one at a time, so only one instance sends. The lock lives
/// on its own connection, so a killed instance lets go of it.
/// </summary>
internal sealed class SenderLock : IAsyncDisposable
{
    /// <summary>Apart from the AppKit keys 0x4150_504B_4954_xxxx and the two-key locks of the rules.</summary>
    public const long Key = 0x5449_4953_5752_0001;

    private readonly AsyncServiceScope _scope;
    private readonly AppDbContext _db;

    private SenderLock(AsyncServiceScope scope, AppDbContext db)
    {
        _scope = scope;
        _db = db;
    }

    /// <summary>Waits until no other instance sends, then holds the lock until disposed.</summary>
    public static async Task<SenderLock> TakeAsync(IServiceScopeFactory scopes, CancellationToken ct)
    {
        var scope = scopes.CreateAsyncScope();
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.OpenConnectionAsync(ct);
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({Key})", ct);
            return new SenderLock(scope, db);
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({Key})", CancellationToken.None);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync();
            await _scope.DisposeAsync();
        }
    }
}
