using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>Finds the app account whose GitHub token background writes use.</summary>
public static class OwnerAccount
{
    /// <summary>
    /// The ID of the first allowed GitHub user, in the order of <see cref="OwnerOptions.AllowedUserIds"/>, who has
    /// signed in and is not deleted. Null when no owner has an account yet.
    /// </summary>
    public static async Task<string?> FindUserIdAsync(AppDbContext db, OwnerOptions owner, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(owner);
        var allowed = owner.AllowedUserIds;
        var accounts = await db.Users
            .Where(u => allowed.Contains(u.GitHubId) && !u.IsDeleted)
            .Select(u => new { u.Id, u.GitHubId })
            .ToListAsync(ct);
        return accounts.OrderBy(a => Array.IndexOf(allowed, a.GitHubId)).Select(a => a.Id).FirstOrDefault();
    }
}
