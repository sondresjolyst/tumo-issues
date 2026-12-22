using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;

namespace TumoIssues.Api.Features.Repos;

public sealed record RepoRowDto(
    long Id,
    string Name,
    bool Private,
    int Open,
    int Untriaged,
    int NoReply,
    int? OldestOpenNumber,
    int? OldestOpenDays,
    DateTimeOffset? LastActivityAt);

public sealed record RepoTotalsDto(int Open, int Untriaged, int WaitingOnReply, int Repos);

public sealed record RepoListDto(RepoTotalsDto Totals, RepoRowDto[] Rows);

public sealed class RepoEndpoints : IEndpoint
{
    private static readonly TimeSpan LabelsCacheTime = TimeSpan.FromMinutes(5);

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/repos", ListAsync);
        app.MapGet("/api/repos/{id:long}/labels", LabelsAsync);
    }

    private static async Task<IResult> ListAsync(AppDbContext db, TimeProvider clock, CancellationToken ct) =>
        Results.Ok(await LoadAsync(db, clock, ct));

    /// <summary>The listed repositories by name with their counts, and the totals.</summary>
    public static async Task<RepoListDto> LoadAsync(AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        var repos = await db.Repositories
            .Where(r => r.RemovedAt == null && !r.Archived && r.HasIssues)
            .OrderBy(r => r.Name)
            .Select(r => new { r.Id, r.Name, r.Private })
            .ToListAsync(ct);

        var countable = Visibility.ListedIssues(db);
        var open = await countable
            .Where(i => i.State == IssueState.Open)
            .GroupBy(i => i.RepositoryId)
            .Select(g => new
            {
                RepositoryId = g.Key,
                Count = g.Count(),
                NoReply = g.Count(i => i.LastOtherActivityAt > (i.LastOwnerReplyAt ?? IssueWriter.NoOtherActivity)),
                OldestCreatedAt = g.Min(i => i.CreatedAt),
            })
            .ToDictionaryAsync(x => x.RepositoryId, ct);
        var oldestOpen = await countable
            .Where(i => i.State == IssueState.Open)
            .GroupBy(i => i.RepositoryId)
            .Select(g => new
            {
                RepositoryId = g.Key,
                Number = g.OrderBy(i => i.CreatedAt).ThenBy(i => i.Number).Select(i => i.Number).First(),
            })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.Number, ct);
        // The inbox leaves out the entries of hidden bots, not the issues they wrote, so the counts do the same.
        var inboxIssues = db.Issues.Where(i => !i.IsPullRequest && i.DeletedAt == null
            && db.Repositories.Any(r => r.Id == i.RepositoryId && r.RemovedAt == null && !r.Archived && r.HasIssues));
        var untriaged = await (
            from e in db.InboxEntries.WithoutHiddenBots(db)
            join i in inboxIssues on e.IssueId equals i.Id
            where e.TriagedAt == null
            group e by i.RepositoryId into g
            select new { RepositoryId = g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.RepositoryId, x => x.Count, ct);
        var lastActivity = await countable
            .GroupBy(i => i.RepositoryId)
            .Select(g => new { RepositoryId = g.Key, At = g.Max(i => i.UpdatedAt) })
            .ToDictionaryAsync(x => x.RepositoryId, x => x.At, ct);

        var now = clock.GetUtcNow();
        var rows = repos.Select(r =>
        {
            var hasOpen = open.TryGetValue(r.Id, out var stats);
            return new RepoRowDto(
                r.Id, r.Name, r.Private, stats?.Count ?? 0, untriaged.GetValueOrDefault(r.Id), stats?.NoReply ?? 0,
                hasOpen ? oldestOpen[r.Id] : null, hasOpen ? (int)(now - stats!.OldestCreatedAt).TotalDays : null,
                lastActivity.TryGetValue(r.Id, out var at) ? at : null);
        }).ToArray();

        var totals = new RepoTotalsDto(rows.Sum(r => r.Open), rows.Sum(r => r.Untriaged), rows.Sum(r => r.NoReply), rows.Length);
        return new RepoListDto(totals, rows);
    }

    private static async Task<IResult> LabelsAsync(
        long id, AppDbContext db, IGitHubAppClient github, IMemoryCache cache, CancellationToken ct)
    {
        try
        {
            return await LoadLabelsAsync(db, github, cache, id, ct) is { } labels ? Results.Ok(labels) : Results.NotFound();
        }
        catch (GitHubUnavailableException)
        {
            return Results.Json(new { code = GitHubErrors.Unavailable }, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    /// <summary>
    /// The labels a repository has on GitHub by name, cached for a few minutes. Null when the repository is removed
    /// or gone from GitHub. Throws <see cref="GitHubUnavailableException"/> when GitHub does not answer.
    /// </summary>
    public static async Task<IssueLabelDto[]?> LoadLabelsAsync(
        AppDbContext db, IGitHubAppClient github, IMemoryCache cache, long repositoryId, CancellationToken ct)
    {
        var fullName = await db.Repositories
            .Where(r => r.Id == repositoryId && r.RemovedAt == null)
            .Select(r => r.FullName)
            .SingleOrDefaultAsync(ct);
        if (fullName is null)
            return null;

        if (cache.TryGetValue(CacheKey(repositoryId), out IssueLabelDto[]? cached) && cached is not null)
            return cached;

        try
        {
            var labels = (await github.ListLabelsAsync(fullName, ct))
                .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
                .Select(l => new IssueLabelDto(l.Name, l.Color))
                .ToArray();
            cache.Set(CacheKey(repositoryId), labels, LabelsCacheTime);
            return labels;
        }
        catch (GitHubRepositoryGoneException)
        {
            return null;
        }
    }

    private static string CacheKey(long repositoryId) => $"repo-labels:{repositoryId}";
}
