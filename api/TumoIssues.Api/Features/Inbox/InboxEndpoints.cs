using System.Globalization;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Inbox;

public sealed record InboxQuery(string? RepoIds, bool? HideBots, string? Show, int? Page, bool? IncludeTriaged);

public sealed record TriageRequest(long[] Ids);

public sealed record InboxItemDto(
    long Id,
    long IssueId,
    string RepoName,
    int Number,
    string Title,
    InboxKind Kind,
    string ActorLogin,
    bool ActorIsBot,
    bool ActorIsFirstTime,
    string? Excerpt,
    IssueLabelDto[] Labels,
    DateTimeOffset OccurredAt,
    bool Triaged);

public sealed record InboxPageDto(InboxItemDto[] Items, int UntriagedCount, int RepoCount, int Page, int PageSize, int Total);

public sealed class InboxQueryValidator : AbstractValidator<InboxQuery>
{
    public InboxQueryValidator()
    {
        RuleFor(q => q.Page).InclusiveBetween(1, int.MaxValue / InboxEndpoints.PageSize).When(q => q.Page is not null);
        RuleFor(q => q.Show)
            .Must(s => s is null || InboxEndpoints.ShowValues.Contains(s, StringComparer.OrdinalIgnoreCase))
            .WithMessage("Show must be all, issues or comments.");
        RuleFor(q => q.RepoIds)
            .Must(s => InboxEndpoints.TryParseIds(s, out var ids) && ids.Length <= IssueFilters.MaxRepoIds)
            .WithMessage("RepoIds must be comma-separated repository IDs.");
    }
}

public sealed class TriageRequestValidator : AbstractValidator<TriageRequest>
{
    public const int MaxIds = 200;

    public TriageRequestValidator() => RuleFor(r => r.Ids)
        .NotNull()
        .Must(ids => ids is null || ids.Length <= MaxIds)
        .WithMessage($"At most {MaxIds} IDs at a time.");
}

public sealed class InboxEndpoints : IEndpoint
{
    public const int PageSize = 50;
    public static readonly string[] ShowValues = ["all", "issues", "comments"];

    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/inbox", GetAsync).WithValidation<InboxQuery>();
        app.MapPost("/api/inbox/triage", TriageAsync).WithValidation<TriageRequest>();
    }

    internal static bool TryParseIds(string? text, out long[] ids)
    {
        ids = [];
        if (string.IsNullOrWhiteSpace(text))
            return true;
        var parsed = new List<long>();
        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                return false;
            parsed.Add(id);
        }
        ids = [.. parsed];
        return true;
    }

    private static async Task<IResult> GetAsync(
        [AsParameters] InboxQuery query, AppDbContext db, IOptionsMonitor<OwnerOptions> owner, CancellationToken ct) =>
        Results.Ok(await LoadPageAsync(db, owner.CurrentValue.AllowedUserIds, query, ct));

    /// <summary>One page of the inbox for a valid <paramref name="query"/>. <paramref name="ownerIds"/> are never first-time actors.</summary>
    public static async Task<InboxPageDto> LoadPageAsync(AppDbContext db, long[] ownerIds, InboxQuery query, CancellationToken ct)
    {
        _ = TryParseIds(query.RepoIds, out var repoIds);
        var page = query.Page ?? 1;
        var hideBots = query.HideBots ?? false;
        var show = query.Show?.ToLowerInvariant() ?? "all";

        // Entries of issues that count: not a pull request, not deleted, in a repo that is still listed.
        var visible =
            from e in db.InboxEntries.WithoutHiddenBots(db)
            join i in db.Issues on e.IssueId equals i.Id
            join r in db.Repositories on i.RepositoryId equals r.Id
            where !i.IsPullRequest && i.DeletedAt == null && r.RemovedAt == null && !r.Archived && r.HasIssues
            select new { Entry = e, Issue = i, Repo = r };
        if (repoIds.Length > 0)
            visible = visible.Where(x => repoIds.Contains(x.Repo.Id));
        if (hideBots)
            visible = visible.Where(x => !x.Entry.ActorIsBot);

        var untriagedCount = await visible.CountAsync(x => x.Entry.TriagedAt == null, ct);
        var shown = show switch
        {
            "issues" => visible.Where(x => x.Entry.Kind == InboxKind.IssueOpened),
            "comments" => visible.Where(x => x.Entry.Kind == InboxKind.CommentCreated),
            _ => visible,
        };
        if (query.IncludeTriaged != true)
            shown = shown.Where(x => x.Entry.TriagedAt == null);
        var total = await shown.CountAsync(ct);
        var repoCount = await db.Repositories.CountAsync(r => r.RemovedAt == null && !r.Archived && r.HasIssues, ct);

        var rows = await shown
            .OrderBy(x => x.Entry.TriagedAt != null).ThenByDescending(x => x.Entry.OccurredAt).ThenByDescending(x => x.Entry.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(x => new
            {
                x.Entry.Id,
                x.Entry.IssueId,
                RepoName = x.Repo.Name,
                x.Issue.Number,
                x.Issue.Title,
                x.Entry.Kind,
                x.Entry.ActorLogin,
                x.Entry.ActorIsBot,
                ActorIsFirstTime = !ownerIds.Contains(x.Entry.ActorId)
                    && !db.Issues.Any(o => o.RepositoryId == x.Repo.Id && o.AuthorId == x.Entry.ActorId && o.CreatedAt < x.Entry.OccurredAt)
                    && !(from c in db.Comments
                         join ci in db.Issues on c.IssueId equals ci.Id
                         where ci.RepositoryId == x.Repo.Id && c.AuthorId == x.Entry.ActorId && c.CreatedAt < x.Entry.OccurredAt
                         select c.Id).Any(),
                Body = db.Comments.Where(c => c.Id == x.Entry.CommentId).Select(c => c.Body.Substring(0, 2000)).FirstOrDefault(),
                x.Issue.Labels,
                x.Entry.OccurredAt,
                Triaged = x.Entry.TriagedAt != null,
            })
            .ToListAsync(ct);

        var items = rows.Select(r => new InboxItemDto(
            r.Id, r.IssueId, r.RepoName, r.Number, r.Title, r.Kind, r.ActorLogin, r.ActorIsBot, r.ActorIsFirstTime,
            r.Kind == InboxKind.IssueOpened || r.Body is null ? null : Excerpt.From(r.Body),
            r.Labels.Select(l => new IssueLabelDto(l.Name, l.Color)).ToArray(), r.OccurredAt, r.Triaged)).ToArray();

        return new InboxPageDto(items, untriagedCount, repoCount, page, PageSize, total);
    }

    private static async Task<IResult> TriageAsync(TriageRequest request, AppDbContext db, TimeProvider clock, CancellationToken ct)
    {
        await TriageEntriesAsync(db, clock, request.Ids, ct);
        return Results.NoContent();
    }

    /// <summary>Marks the untriaged entries among <paramref name="ids"/> triaged and returns how many changed.</summary>
    public static Task<int> TriageEntriesAsync(AppDbContext db, TimeProvider clock, long[] ids, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.InboxEntries
            .Where(e => ids.Contains(e.Id) && e.TriagedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.TriagedAt, now), ct);
    }
}
