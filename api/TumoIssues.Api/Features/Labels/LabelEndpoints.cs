using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Labels;

/// <summary>A label name across repositories, counted over open listed issues. Name and color come from the first repo by name.</summary>
public sealed record LabelGroupDto(string Name, string Color, int Open, int Repos);

public sealed class LabelEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/labels", GetAsync);

    private static async Task<IResult> GetAsync(AppDbContext db, CancellationToken ct) => Results.Ok(await LoadAsync(db, ct));

    /// <summary>The label groups by name.</summary>
    public static async Task<LabelGroupDto[]> LoadAsync(AppDbContext db, CancellationToken ct)
    {
        var rows = await (
            from i in Visibility.ListedIssues(db)
            join r in db.Repositories on i.RepositoryId equals r.Id
            where i.State == IssueState.Open
            from l in i.Labels
            select new { l.Name, l.Color, i.Id, i.RepositoryId, RepoName = r.Name }).AsNoTracking().ToListAsync(ct);

        var groups = rows
            .GroupBy(x => x.Name.ToLowerInvariant())
            .Select(g =>
            {
                var first = g.OrderBy(x => x.RepoName, StringComparer.Ordinal).ThenBy(x => x.RepositoryId).First();
                return new LabelGroupDto(first.Name, first.Color, g.Select(x => x.Id).Distinct().Count(), g.Select(x => x.RepositoryId).Distinct().Count());
            })
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Name, StringComparer.Ordinal)
            .ToArray();
        return groups;
    }
}
