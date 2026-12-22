using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Profile;

public sealed record MeDto(string Login, string AvatarUrl);

/// <summary>
/// The signed-in user's GitHub login and avatar. The session only carries the account's user name, which is the email address.
/// </summary>
public sealed class MeEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/me", GetAsync);

    private static async Task<IResult> GetAsync(ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var user = await db.Users
            .Where(u => u.Id == userId)
            .Select(u => new { u.GitHubLogin, u.GitHubId })
            .SingleOrDefaultAsync(ct);
        return user is null
            ? Results.NotFound()
            : Results.Ok(new MeDto(user.GitHubLogin, $"https://avatars.githubusercontent.com/u/{user.GitHubId}?s=64"));
    }
}
