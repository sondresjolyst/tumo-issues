using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Issues;

/// <summary>The list page filters. <see cref="State"/> is open, closed or all and defaults to open.</summary>
public sealed record IssueListQuery(string[]? RepoIds, string[]? Labels, string? Q, bool? HideBots, string? State, int? Page)
{
    public IssueFilterQuery ToFilter() => new(RepoIds, Labels, Q, HideBots);
}

public sealed class IssueListQueryValidator : AbstractValidator<IssueListQuery>
{
    public IssueListQueryValidator()
    {
        RuleFor(q => q.RepoIds).ValidRepoIds();
        RuleFor(q => q.Labels).ValidLabels();
        RuleFor(q => q.Q).ValidSearch();
        RuleFor(q => q.State)
            .Must(s => s is null || s is "open" or "closed" or "all")
            .WithMessage("State must be open, closed or all.");
        RuleFor(q => q.Page).InclusiveBetween(1, int.MaxValue / IssueListEndpoints.PageSize);
    }
}

public sealed record IssueRowDto(
    long Id,
    long RepositoryId,
    string RepoName,
    int Number,
    string Title,
    IssueState State,
    IssueLabelDto[] Labels,
    string AuthorLogin,
    bool AuthorIsBot,
    long? ColumnId,
    Priority? Priority,
    int Untriaged,
    DateTimeOffset UpdatedAt);

public sealed record IssueListDto(IssueRowDto[] Items, int Total, int Page, int PageSize);

/// <summary>The issue list, newest activity first.</summary>
public sealed class IssueListEndpoints : IEndpoint
{
    public const int PageSize = 50;

    public void Map(IEndpointRouteBuilder app) =>
        app.MapGet("/api/issues", GetAsync).WithValidation<IssueListQuery>();

    private static async Task<IResult> GetAsync([AsParameters] IssueListQuery query, AppDbContext db, CancellationToken ct) =>
        Results.Ok(await LoadAsync(db, query, ct));

    /// <summary>One page of the list for a valid <paramref name="query"/>.</summary>
    public static async Task<IssueListDto> LoadAsync(AppDbContext db, IssueListQuery query, CancellationToken ct)
    {
        var issues = IssueFilters.Apply(Visibility.ListedIssues(db), query.ToFilter());
        issues = query.State switch
        {
            "closed" => issues.Where(i => i.State == IssueState.Closed),
            "all" => issues,
            _ => issues.Where(i => i.State == IssueState.Open),
        };
        var page = query.Page ?? 1;

        var total = await issues.CountAsync(ct);
        var rows = await (
            from i in issues
            join r in db.Repositories on i.RepositoryId equals r.Id
            let plan = db.PlanItems.Where(p => p.IssueId == i.Id).OrderBy(p => p.IssueId).FirstOrDefault()
            orderby i.UpdatedAt descending, i.Id descending
            select new
            {
                i.Id,
                i.RepositoryId,
                RepoName = r.Name,
                i.Number,
                i.Title,
                i.State,
                i.Labels,
                i.AuthorLogin,
                i.AuthorIsBot,
                ColumnId = plan == null ? (long?)null : plan.ColumnId,
                Priority = plan == null ? (Priority?)null : plan.Priority,
                Untriaged = db.InboxEntries.WithoutHiddenBots(db).Count(e => e.IssueId == i.Id && e.TriagedAt == null),
                i.UpdatedAt,
            })
            .Skip((page - 1) * PageSize).Take(PageSize).AsNoTracking().ToListAsync(ct);

        var items = rows.Select(x => new IssueRowDto(
            x.Id, x.RepositoryId, x.RepoName, x.Number, x.Title, x.State,
            x.Labels.Select(l => new IssueLabelDto(l.Name, l.Color)).ToArray(), x.AuthorLogin, x.AuthorIsBot,
            x.ColumnId, x.Priority, x.Untriaged, x.UpdatedAt)).ToArray();
        return new IssueListDto(items, total, page, PageSize);
    }
}
