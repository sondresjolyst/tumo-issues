using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Issues;

public sealed class IssueEndpoints : IEndpoint
{
    public void Map(IEndpointRouteBuilder app) => app.MapGet("/api/issues/{id:long}", GetAsync);

    private static async Task<IResult> GetAsync(long id, AppDbContext db, CancellationToken ct) =>
        await LoadDetailAsync(db, id, ct) is { } detail ? Results.Ok(detail) : Results.NotFound();

    /// <summary>The issue with all its comments oldest first and its plan, or null for a pull request, a deleted issue or one in a removed repository.</summary>
    public static Task<IssueDetailDto?> LoadDetailAsync(AppDbContext db, long id, CancellationToken ct) =>
        LoadDetailAsync(db, id, null, ct);

    /// <summary>
    /// As <see cref="LoadDetailAsync(AppDbContext, long, CancellationToken)"/>, with only the comments of
    /// <paramref name="commentPage"/> newest first when it is set.
    /// </summary>
    public static async Task<IssueDetailDto?> LoadDetailAsync(AppDbContext db, long id, CommentPage? commentPage, CancellationToken ct)
    {
        var row = await (
            from i in db.Issues
            join r in db.Repositories on i.RepositoryId equals r.Id
            where i.Id == id && !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null
            select new
            {
                i.Id,
                RepositoryId = r.Id,
                RepoName = r.Name,
                i.Number,
                i.Title,
                i.Body,
                i.State,
                i.AuthorLogin,
                i.AuthorIsBot,
                i.CreatedAt,
                i.HtmlUrl,
                i.Labels,
            }).SingleOrDefaultAsync(ct);
        if (row is null)
            return null;

        var all = db.Comments.Where(c => c.IssueId == id);
        var shown = commentPage is null
            ? all.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id)
            : all.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).Skip(commentPage.Offset).Take(commentPage.Limit);
        var comments = await shown
            .Select(c => new CommentDto(c.Id, c.AuthorLogin, c.AuthorIsBot, c.Body, c.CreatedAt))
            .ToArrayAsync(ct);
        var commentCount = commentPage is null ? comments.Length : await all.CountAsync(ct);
        var plan = await db.PlanItems
            .Where(p => p.IssueId == id)
            .Select(p => new PlanDto(p.ColumnId, p.PreviousColumnId, p.Priority, p.Note, p.Rank))
            .SingleOrDefaultAsync(ct);

        var pulls = await LinkedPullRequests.For(db)
            .Where(p => p.IssueId == id)
            .OrderBy(p => p.Number)
            .ToListAsync(ct);

        return new IssueDetailDto(
            row.Id, row.RepositoryId, row.RepoName, row.Number, row.Title, row.Body, row.State, row.AuthorLogin, row.AuthorIsBot,
            row.CreatedAt, row.HtmlUrl, row.Labels.Select(l => new IssueLabelDto(l.Name, l.Color)).ToArray(),
            comments, plan,
            [.. pulls.Select(p => new LinkedPullRequestDto(p.Number, p.Title, LinkedPullRequests.StateName(p.State, p.MergedAt), p.HtmlUrl, p.AuthorLogin))],
            commentCount);
    }
}
