using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SjolystInnovation.AppKit.Auth;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Profile;

public sealed record MeDto(string Login);

/// <summary>
/// The signed-in user's GitHub login. The session only carries the account's user name, which is the email address.
/// </summary>
public sealed class MeEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/me", GetAsync);

    private static async Task<IResult> GetAsync(ClaimsPrincipal principal, AppDbContext db, CancellationToken ct)
    {
        var userId = principal.GetUserId();
        var login = await db.Users
            .Where(u => u.Id == userId)
            .Select(u => u.GitHubLogin)
            .SingleOrDefaultAsync(ct);
        return login is null ? Results.NotFound() : Results.Ok(new MeDto(login));
    }
}
