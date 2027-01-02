using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Models;

namespace TumoIssues.Api.Features.Rules;

/// <summary>Keeps the stored <see cref="PullRequestLink"/> rows of a pull request equal to what its body closes.</summary>
public static class PullRequestLinks
{
    /// <summary>
    /// The version of the rules <see cref="ClosingReferences"/> reads links by. Raise it with any change to those
    /// rules, so the next start builds the links of every stored pull request again.
    /// </summary>
    public const int RulesVersion = 1;

    /// <summary>
    /// Tracks the changes that make the stored links of one pull request equal to its body, and returns the issue
    /// numbers it links now. A link to the pull request's own number is dropped. The caller saves.
    /// </summary>
    public static IReadOnlySet<int> Replace(AppDbContext db, IEnumerable<PullRequestLink> stored, long repositoryId, string repositoryFullName, int pullRequestNumber, string? body)
    {
        ArgumentNullException.ThrowIfNull(db);
        var wanted = new HashSet<int>(ClosingReferences.Parse(body, repositoryFullName));
        wanted.Remove(pullRequestNumber);
        var missing = new HashSet<int>(wanted);
        foreach (var link in stored)
        {
            if (!missing.Remove(link.IssueNumber))
                db.PullRequestLinks.Remove(link);
        }
        foreach (var issueNumber in missing)
            db.PullRequestLinks.Add(new PullRequestLink { RepositoryId = repositoryId, PullRequestNumber = pullRequestNumber, IssueNumber = issueNumber });
        return wanted;
    }

    /// <summary>
    /// Reports the merge of a pull request that links <paramref name="linked"/>: one event per stored linked issue,
    /// or one on the pull request itself when it links none. The keys are the same wherever the merge is seen, so a
    /// merge reported twice runs a rule once.
    /// </summary>
    public static async Task ReportMergedAsync(
        AppDbContext db, RuleEvents events, long repositoryId, int pullRequestNumber, long pullRequestId, IReadOnlySet<int> linked, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(linked);
        var key = $"pr-merged:{repositoryId}:{pullRequestNumber}";
        if (linked.Count == 0)
        {
            // The run is logged on the pull request itself, with nothing to act on.
            events.Add(new RuleEvent(RuleTrigger.PullRequestMerged, key, pullRequestId, null, null, pullRequestId));
            return;
        }
        foreach (var number in linked.Order())
        {
            // An issue the app has not stored yet, such as in a repository waiting for its first sync, is skipped.
            if (await db.Issues.Where(i => i.RepositoryId == repositoryId && i.Number == number).Select(i => (long?)i.Id).FirstOrDefaultAsync(ct) is { } issueId)
                events.Add(new RuleEvent(RuleTrigger.PullRequestMerged, $"{key}:{number}", issueId, null, null, pullRequestId));
        }
    }

    /// <summary>
    /// Builds the links of each stored pull request whose links were built with older rules than
    /// <see cref="RulesVersion"/>, <paramref name="batchSize"/> at a time, and stamps them with it. With every pull
    /// request current it reads no body, so it runs on every start and every catch-up sync. Each batch is locked
    /// before its bodies are read, so a pull request written at the same moment waits, and one that newer rules
    /// stamped meanwhile is left to them. Each batch runs in the caller's transaction, or in one of its own.
    /// <para>
    /// With <paramref name="events"/> it also builds the links of pull requests whose body an older release stored next
    /// to links from an earlier body. That release left their link and merge events out, so they are reported here,
    /// and <paramref name="rules"/> fires them in the batch's transaction. Returns whether the rules queued GitHub writes.
    /// </para>
    /// </summary>
    public static async Task<bool> RebuildAsync(AppDbContext db, CancellationToken ct, int batchSize = 200, RuleEvents? events = null, RuleEngine? rules = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        var report = events is not null;
        var after = long.MinValue;
        var queued = false;
        int count;
        do
        {
            // One query per reason, so each reads its own partial index and a run with nothing to build reads no rows.
            var candidates = await OlderRules(db, after).OrderBy(i => i.Id).Take(batchSize).Select(i => i.Id).ToListAsync(ct);
            if (report)
            {
                candidates = [.. candidates
                    .Concat(await EarlierBody(db, after).OrderBy(i => i.Id).Take(batchSize).Select(i => i.Id).ToListAsync(ct))
                    .Distinct()
                    .Order()
                    .Take(batchSize)];
            }
            count = candidates.Count;
            if (count == 0)
                break;
            queued |= await RebuildBatchAsync(db, candidates, report ? events : null, rules, ct);
            after = candidates[^1];
        }
        while (count == batchSize);
        return queued;
    }

    private static IQueryable<Issue> OlderRules(AppDbContext db, long after) =>
        db.Issues.Where(i => i.IsPullRequest && i.DeletedAt == null && i.LinksVersion < RulesVersion && i.Id > after);

    private static IQueryable<Issue> EarlierBody(AppDbContext db, long after) =>
        db.Issues.Where(i => i.IsPullRequest && i.DeletedAt == null && i.LinksBuiltAt != null && i.LinksBuiltAt != i.UpdatedAt
            && i.LinksVersion <= RulesVersion && i.Id > after);

    private static async Task<bool> RebuildBatchAsync(AppDbContext db, List<long> candidates, RuleEvents? events, RuleEngine? rules, CancellationToken ct)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var report = events is not null;
        var locked = await db.Database
            .SqlQuery<LinksState>($"""
                SELECT "Id", "LinksBuiltAt", "UpdatedAt", "MergedAt" FROM "Issues"
                WHERE "Id" = ANY({candidates}) AND "LinksVersion" <= {RulesVersion}
                    AND ("LinksVersion" < {RulesVersion} OR ({report} AND "LinksBuiltAt" IS NOT NULL AND "LinksBuiltAt" <> "UpdatedAt"))
                ORDER BY "Id"
                FOR NO KEY UPDATE
                """)
            .ToListAsync(ct);
        var queued = false;
        if (locked.Count > 0)
        {
            var ids = locked.Select(l => l.Id).ToList();
            await db.Database.ExecuteSqlAsync(
                $"UPDATE \"Issues\" SET \"LinksVersion\" = {RulesVersion}, \"LinksBuiltAt\" = \"UpdatedAt\" WHERE \"Id\" = ANY({ids})", ct);
            var pulls = await db.Issues
                .Where(i => ids.Contains(i.Id))
                .Join(db.Repositories, i => i.RepositoryId, r => r.Id, (i, r) => new { i.Id, i.RepositoryId, r.FullName, i.Number, i.Body })
                .ToListAsync(ct);
            var stored = (await db.PullRequestLinks
                    .Where(l => db.Issues.Any(i => ids.Contains(i.Id) && i.RepositoryId == l.RepositoryId && i.Number == l.PullRequestNumber))
                    .ToListAsync(ct))
                .ToLookup(l => (l.RepositoryId, l.PullRequestNumber));
            var states = locked.ToDictionary(l => l.Id);
            foreach (var pull in pulls)
            {
                var links = stored[(pull.RepositoryId, pull.Number)].ToList();
                var before = links.Select(l => l.IssueNumber).ToHashSet();
                var linked = Replace(db, links, pull.RepositoryId, pull.FullName, pull.Number, pull.Body);
                if (events is null)
                    continue;
                var state = states[pull.Id];
                var stale = state.LinksBuiltAt is not null && state.LinksBuiltAt != state.UpdatedAt;
                if (stale || !before.SetEquals(linked))
                    events.LinksChanged(pull.RepositoryId, before.Union(linked).Order());
                // A merge after the last links this app trusted may have been stored without its events.
                if (stale && state.MergedAt is { } merged && state.LinksBuiltAt < merged)
                    await ReportMergedAsync(db, events, pull.RepositoryId, pull.Number, pull.Id, linked, ct);
            }
            await db.SaveChangesAsync(ct);
            if (rules is not null && events is not null)
                queued = await rules.FireAsync(ct);
            db.ChangeTracker.Clear();
        }
        if (transaction is not null)
            await transaction.CommitAsync(ct);
        return queued;
    }

    private sealed class LinksState
    {
        public long Id { get; set; }
        public DateTimeOffset? LinksBuiltAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }
        public DateTimeOffset? MergedAt { get; set; }
    }
}
