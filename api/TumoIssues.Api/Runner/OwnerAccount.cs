using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Runner;

/// <summary>Finds the app account whose GitHub token background writes use.</summary>
public static class OwnerAccount
{
    /// <summary>
    /// The ID of the first allowed GitHub user, in the order of <see cref="OwnerOptions.AllowedUserIds"/>, who has
    /// signed in, is not deleted and has a GitHub token. Without such a user it is the first who has signed in, and
    /// null when no owner has an account yet.
    /// </summary>
    public static async Task<string?> FindUserIdAsync(AppDbContext db, OwnerOptions owner, IGitHubUserTokens tokens, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(tokens);
        var allowed = owner.AllowedUserIds;
        var accounts = await db.Users
            .Where(u => allowed.Contains(u.GitHubId) && !u.IsDeleted)
            .Select(u => new { u.Id, u.GitHubId })
            .ToListAsync(ct);
        var ordered = accounts.OrderBy(a => Array.IndexOf(allowed, a.GitHubId)).Select(a => a.Id).ToList();
        foreach (var id in ordered)
        {
            if (await tokens.GetAccessTokenAsync(id, ct) is not null)
                return id;
        }
        return ordered.FirstOrDefault();
    }
}
