using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Sync;

public sealed class CatchUpSyncTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly GhUser Customer = new(5005, "customer", "User");
    private static readonly GhUser OwnerUser = new(FakeGitHub.Owner.Id, FakeGitHub.Owner.Login, "User");
    private static readonly GhRepository RepoA = Repo(700101, "repo-a");
    private static readonly GhRepository RepoB = Repo(700102, "repo-b");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private CatchUpSync Sync => factory.Services.GetRequiredService<CatchUpSync>();

    public async ValueTask InitializeAsync()
    {
        factory.GitHub.Reset();
        factory.Clock.Now = T0;
        factory.GitHub.InstallationTokenExpiresAt = T0.AddDays(1);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"SyncStates\", \"WebhookDeliveries\", "
            + "\"RuleRuns\", \"OwnerWrites\", \"BulkRuns\" CASCADE",
            Ct);
        var queue = factory.Services.GetRequiredService<SyncQueue>();
        while (queue.Reader.TryRead(out _))
        {
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static GhRepository Repo(long id, string name) =>
        new(id, name, $"owner/{name}", true, false, $"https://github.test/owner/{name}", new GhRepositoryOwner(FakeGitHub.Owner.Id));

    private static GhIssue Issue(GhRepository repo, int number, GhUser user, DateTimeOffset created, DateTimeOffset? updated = null,
        bool closed = false, bool pullRequest = false) => new(
        (repo.Id * 1000) + number, number, $"Issue {number}", "Body", closed ? "closed" : "open", closed ? "completed" : null, user, [],
        pullRequest ? new GhPullRequestRef(null) : null, created, updated ?? created, closed ? updated ?? created : null,
        $"https://github.test/{repo.FullName}/issues/{number}");

    private static GhComment Comment(GhRepository repo, long id, int issueNumber, GhUser user, DateTimeOffset created) =>
        new(id, $"https://api.github.test/repos/{repo.FullName}/issues/{issueNumber}", user, $"Comment {id}", created, created);

    private void Serve(GhRepository repo, List<GhIssue> issues, List<GhComment>? comments = null)
    {
        if (!factory.GitHub.Repos.Contains(repo))
            factory.GitHub.Repos.Add(repo);
        factory.GitHub.Issues[repo.FullName] = issues;
        factory.GitHub.Comments[repo.FullName] = comments ?? [];
    }

    private async Task RunAtAsync(DateTimeOffset now)
    {
        factory.Clock.Now = now;
        await Sync.RunAsync(Ct);
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<DateTimeOffset?> LastSyncedAtAsync(GhRepository repo) =>
        QueryAsync(db => db.SyncStates.Where(s => s.RepositoryId == repo.Id).Select(s => s.LastSyncedAt).SingleOrDefaultAsync(Ct));

    [Fact]
    public async Task First_sync_stores_issues_without_inbox_entries_and_puts_open_ones_in_inbox_column()
    {
        Serve(RepoA,
            [
                Issue(RepoA, 1, Customer, T0.AddDays(-3)),
                Issue(RepoA, 2, Customer, T0.AddDays(-2), T0.AddDays(-1), closed: true),
                Issue(RepoA, 3, OwnerUser, T0.AddDays(-1), pullRequest: true),
                Issue(RepoA, 4, OwnerUser, T0.AddMinutes(-1), closed: true),
            ],
            [Comment(RepoA, 501, 1, Customer, T0.AddDays(-2))]);

        await RunAtAsync(T0);

        var issues = await QueryAsync(db => db.Issues.OrderBy(i => i.Number).ToListAsync(Ct));
        Assert.Equal([1, 2, 3, 4], issues.Select(i => i.Number));
        Assert.True(issues[2].IsPullRequest);
        Assert.Equal(IssueState.Closed, issues[1].State);
        var plan = Assert.Single(await QueryAsync(db => db.PlanItems.ToListAsync(Ct)));
        Assert.Equal(issues[0].Id, plan.IssueId);
        Assert.Equal(1L, plan.ColumnId);
        Assert.Equal(issues[0].Id, (await QueryAsync(db => db.Comments.SingleAsync(Ct))).IssueId);
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(T0, await LastSyncedAtAsync(RepoA));
        Assert.Equal(T0, await FirstSyncedAtAsync(RepoA));
        var listing = factory.GitHub.Requests.First(r => r.Path == $"/repos/{RepoA.FullName}/issues");
        Assert.DoesNotContain("since=", listing.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sync_rebuilds_links_an_older_release_stamped_after_the_start()
    {
        var pull = Issue(RepoA, 3, OwnerUser, T0.AddDays(-1), pullRequest: true);
        Serve(RepoA, [pull]);
        await RunAtAsync(T0);
        Serve(RepoA, []);
        // As an older release stored the pull request during a deploy, with links its rules did not find.
        await QueryAsync(db => db.Issues.Where(i => i.Id == pull.Id).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.Body, "Fixes #1")
            .SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion - 1), Ct));

        await RunAtAsync(T0.AddMinutes(10));

        Assert.Equal([1], await QueryAsync(db => db.PullRequestLinks.Where(l => l.PullRequestNumber == 3).Select(l => l.IssueNumber).ToListAsync(Ct)));
        Assert.Equal(PullRequestLinks.RulesVersion, await QueryAsync(db => db.Issues.Where(i => i.Id == pull.Id).Select(i => i.LinksVersion).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Failed_link_rebuild_keeps_the_older_stamp_for_the_next_run()
    {
        var pull = Issue(RepoA, 3, OwnerUser, T0.AddDays(-1), pullRequest: true);
        Serve(RepoA, [pull]);
        await RunAtAsync(T0);
        Serve(RepoA, [Issue(RepoA, 4, Customer, T0.AddMinutes(2))]);
        var fails = new LinkWriteFails();
        await using (var failing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(fails)))))
        {
            var sync = failing.Services.GetRequiredService<CatchUpSync>();
            await QueryAsync(db => db.Issues.Where(i => i.Id == pull.Id).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Body, "Fixes #1")
                .SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion - 1), Ct));
            fails.Armed = true;
            factory.Clock.Now = T0.AddMinutes(5);
            await sync.RunAsync(Ct);
        }

        Assert.Equal(PullRequestLinks.RulesVersion - 1, await QueryAsync(db => db.Issues.Where(i => i.Id == pull.Id).Select(i => i.LinksVersion).SingleAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(i => i.Number == 4, Ct)));

        Serve(RepoA, []);
        await RunAtAsync(T0.AddMinutes(10));

        Assert.Equal([1], await QueryAsync(db => db.PullRequestLinks.Where(l => l.PullRequestNumber == 3).Select(l => l.IssueNumber).ToListAsync(Ct)));
    }

    private Task<DateTimeOffset?> FirstSyncedAtAsync(GhRepository repo) =>
        QueryAsync(db => db.SyncStates.Where(s => s.RepositoryId == repo.Id).Select(s => s.FirstSyncedAt).SingleOrDefaultAsync(Ct));

    private async Task BackfillAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await OwnerIssueBackfill.RunAsync(db, factory.Services.GetRequiredService<IOptionsMonitor<OwnerOptions>>().CurrentValue, Ct);
    }

    [Fact]
    public async Task Backfill_gives_owner_issues_opened_after_the_first_sync_an_untriaged_entry_once()
    {
        Serve(RepoA,
            [
                Issue(RepoA, 1, OwnerUser, T0.AddDays(-1)),
                Issue(RepoA, 2, Customer, T0.AddDays(-1)),
            ]);
        await RunAtAsync(T0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            // Owner issues stored after the first sync by the code before the owner's issues counted, so without entries.
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var (number, closed, pull) in new[] { (3, false, false), (4, true, false), (5, false, true), (6, false, false) })
            {
                var issue = Issue(RepoA, number, OwnerUser, T0.AddHours(number), closed: closed, pullRequest: pull);
                db.Issues.Add(new Issue
                {
                    Id = issue.Id, RepositoryId = RepoA.Id, Number = number, Title = issue.Title, State = closed ? IssueState.Closed : IssueState.Open,
                    AuthorId = OwnerUser.Id, AuthorLogin = OwnerUser.Login, IsPullRequest = pull, CreatedAt = issue.CreatedAt,
                    UpdatedAt = issue.CreatedAt, LastOtherActivityAt = IssueWriter.NoOtherActivity, HtmlUrl = issue.HtmlUrl,
                });
            }
            // Issue 6 already has its entry, triaged.
            db.InboxEntries.Add(new InboxEntry
            {
                IssueId = (RepoA.Id * 1000) + 6, Kind = InboxKind.IssueOpened, ActorId = OwnerUser.Id, ActorLogin = OwnerUser.Login,
                OccurredAt = T0.AddHours(6), TriagedAt = T0.AddHours(7),
            });
            await db.SaveChangesAsync(Ct);
        }

        await BackfillAsync();
        await BackfillAsync();

        var entries = await QueryAsync(db => db.InboxEntries.OrderBy(e => e.IssueId).ToListAsync(Ct));
        Assert.Collection(entries,
            e => Assert.Equal(((RepoA.Id * 1000) + 3, InboxKind.IssueOpened, OwnerUser.Id, "owner", T0.AddHours(3), (DateTimeOffset?)null, (long?)null),
                (e.IssueId, e.Kind, e.ActorId, e.ActorLogin, e.OccurredAt, e.TriagedAt, e.CommentId)),
            e => Assert.Equal(((RepoA.Id * 1000) + 6, T0.AddHours(7)), (e.IssueId, e.TriagedAt!.Value)));
    }

    [Fact]
    public async Task Backfill_skips_removed_and_archived_repos()
    {
        Serve(RepoA, []);
        Serve(RepoB, []);
        await RunAtAsync(T0);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            foreach (var repo in new[] { RepoA, RepoB })
            {
                var issue = Issue(repo, 1, OwnerUser, T0.AddHours(1));
                db.Issues.Add(new Issue
                {
                    Id = issue.Id, RepositoryId = repo.Id, Number = 1, Title = issue.Title, State = IssueState.Open,
                    AuthorId = OwnerUser.Id, AuthorLogin = OwnerUser.Login, CreatedAt = issue.CreatedAt,
                    UpdatedAt = issue.CreatedAt, LastOtherActivityAt = IssueWriter.NoOtherActivity, HtmlUrl = issue.HtmlUrl,
                });
            }
            await db.SaveChangesAsync(Ct);
            await db.Repositories.Where(r => r.Id == RepoA.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.RemovedAt, T0.AddHours(2)), Ct);
            await db.Repositories.Where(r => r.Id == RepoB.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Archived, true), Ct);
        }

        await BackfillAsync();

        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Run_forgets_webhook_deliveries_older_than_a_week()
    {
        Guid old = Guid.NewGuid(), recent = Guid.NewGuid();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.WebhookDeliveries.AddRange(
                new WebhookDelivery { DeliveryId = old, Event = "issues", ReceivedAt = T0.AddDays(-8) },
                new WebhookDelivery { DeliveryId = recent, Event = "issues", ReceivedAt = T0.AddDays(-6) });
            await db.SaveChangesAsync(Ct);
        }

        await RunAtAsync(T0);

        Assert.Equal([recent], await QueryAsync(db => db.WebhookDeliveries.Select(d => d.DeliveryId).ToListAsync(Ct)));
    }

    [Fact]
    public async Task Run_forgets_rule_runs_and_bulk_runs_older_than_ninety_days_with_their_writes()
    {
        DateTimeOffset old = T0.AddDays(-91), recent = T0.AddDays(-89);
        OwnerWrite Write(DateTimeOffset at, long? ruleRunId = null, long? bulkRunId = null) => new()
        {
            Kind = OwnerWriteKind.Close, IssueId = 7, Status = OwnerWriteStatus.Done, RuleRunId = ruleRunId, BulkRunId = bulkRunId,
            CreatedAt = at, NotBefore = at, FinishedAt = at,
        };
        RuleRun Run(DateTimeOffset at) => new() { RuleId = Rule.CloseRuleId, EventKey = $"close:{at.Ticks}", IssueId = 7, RepoName = "repo", Number = 7, FiredAt = at };
        BulkRun Bulk(DateTimeOffset at) => new() { Action = "close", Total = 1, CreatedAt = at };
        RuleRun[] runs = [Run(old), Run(recent)];
        BulkRun[] bulks = [Bulk(old), Bulk(recent)];
        await QueryAsync(async db =>
        {
            db.RuleRuns.AddRange(runs);
            db.BulkRuns.AddRange(bulks);
            await db.SaveChangesAsync(Ct);
            db.OwnerWrites.AddRange(
                Write(old, ruleRunId: runs[0].Id), Write(recent, ruleRunId: runs[1].Id),
                Write(old, bulkRunId: bulks[0].Id), Write(recent, bulkRunId: bulks[1].Id));
            return await db.SaveChangesAsync(Ct);
        });

        await RunAtAsync(T0);

        Assert.Equal([runs[1].Id], await QueryAsync(db => db.RuleRuns.Select(r => r.Id).ToListAsync(Ct)));
        Assert.Equal([bulks[1].Id], await QueryAsync(db => db.BulkRuns.Select(r => r.Id).ToListAsync(Ct)));
        var writes = await QueryAsync(db => db.OwnerWrites.OrderBy(w => w.Id).Select(w => new { w.RuleRunId, w.BulkRunId }).ToListAsync(Ct));
        Assert.Equal([(runs[1].Id, (long?)null), (null, bulks[1].Id)], writes.Select(w => (w.RuleRunId, w.BulkRunId)));
    }

    [Fact]
    public async Task Later_sync_creates_inbox_entries_for_missed_issues_and_customer_comments()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2), T0.AddDays(-1))]);
        await RunAtAsync(T0);
        factory.GitHub.Requests.Clear();

        Serve(RepoA,
            [
                Issue(RepoA, 1, Customer, T0.AddDays(-2), T0.AddMinutes(35)),
                Issue(RepoA, 2, Customer, T0.AddMinutes(40)),
                Issue(RepoA, 3, OwnerUser, T0.AddMinutes(45)),
            ],
            [
                Comment(RepoA, 601, 1, Customer, T0.AddMinutes(30)),
                Comment(RepoA, 602, 1, OwnerUser, T0.AddMinutes(35)),
            ]);
        await RunAtAsync(T0.AddHours(1));

        var entries = await QueryAsync(db => db.InboxEntries.OrderBy(e => e.OccurredAt).ToListAsync(Ct));
        Assert.Collection(entries,
            e => Assert.Equal((InboxKind.CommentCreated, 601L, Customer.Id), (e.Kind, e.CommentId!.Value, e.ActorId)),
            e => Assert.Equal((InboxKind.IssueOpened, (long?)null, (RepoA.Id * 1000) + 2), (e.Kind, e.CommentId, e.IssueId)),
            e => Assert.Equal((InboxKind.IssueOpened, (long?)null, (RepoA.Id * 1000) + 3), (e.Kind, e.CommentId, e.IssueId)));
        Assert.Equal(2, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(T0.AddHours(1), await LastSyncedAtAsync(RepoA));
        Assert.Equal(T0, await FirstSyncedAtAsync(RepoA));
        var listing = factory.GitHub.Requests.First(r => r.Path == $"/repos/{RepoA.FullName}/issues");
        Assert.Contains("since=2026-12-20T11:55:00Z", Uri.UnescapeDataString(listing.Query), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Comment_already_stored_by_a_webhook_is_not_duplicated()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        await RunAtAsync(T0);
        var comment = Comment(RepoA, 701, 1, Customer, T0.AddMinutes(10));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var writer = scope.ServiceProvider.GetRequiredService<IssueWriter>();
            await writer.UpsertCommentAsync(comment, (RepoA.Id * 1000) + 1, isNew: true, Ct);
        }

        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2), T0.AddMinutes(10))], [comment]);
        await RunAtAsync(T0.AddHours(1));

        Assert.Equal(1, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(T0.AddHours(1), await LastSyncedAtAsync(RepoA));
    }

    [Fact]
    public async Task Comment_stored_by_a_webhook_while_the_sync_writes_it_is_not_duplicated()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        await RunAtAsync(T0);
        var comment = Comment(RepoA, 702, 1, Customer, T0.AddMinutes(10));
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2), T0.AddMinutes(10))], [comment]);
        var race = new CommentStoredMeanwhile(factory.ConnectionString, comment.Id, (RepoA.Id * 1000) + 1);
        await using var racing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(race))));

        factory.Clock.Now = T0.AddHours(1);
        await racing.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);

        Assert.True(race.Fired);
        Assert.Equal(1, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(T0.AddHours(1), await LastSyncedAtAsync(RepoA));
    }

    [Fact]
    public async Task Rate_limited_repo_keeps_its_last_sync_time()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        await RunAtAsync(T0);

        Serve(RepoA, [Issue(RepoA, 2, Customer, T0.AddMinutes(20))]);
        factory.GitHub.Map(HttpMethod.Get, $"/repos/{RepoA.FullName}/issues", _ => RateLimited(T0.AddHours(2)));
        await RunAtAsync(T0.AddHours(1));

        Assert.Equal(T0, await LastSyncedAtAsync(RepoA));
        Assert.Null(await QueryAsync(db => db.Repositories.Where(r => r.Id == RepoA.Id).Select(r => r.RemovedAt).SingleAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(Ct)));
    }

    [Fact]
    public async Task Rate_limit_stops_the_remaining_repos()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        Serve(RepoB, [Issue(RepoB, 1, Customer, T0.AddDays(-2))]);
        await RunAtAsync(T0);
        factory.GitHub.Requests.Clear();

        factory.GitHub.Map(HttpMethod.Get, $"/repos/{RepoA.FullName}/issues", _ => RateLimited(T0.AddHours(2)));
        await RunAtAsync(T0.AddHours(1));

        Assert.DoesNotContain(factory.GitHub.Requests, r => r.Path.StartsWith($"/repos/{RepoB.FullName}/", StringComparison.Ordinal));
        Assert.Equal(T0, await LastSyncedAtAsync(RepoB));
        Assert.Equal(T0.AddHours(2), Sync.RateLimitedUntil);
    }

    [Fact]
    public async Task Unavailable_repo_is_skipped_and_the_run_goes_on()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        Serve(RepoB, [Issue(RepoB, 1, Customer, T0.AddDays(-2))]);
        factory.GitHub.Map(HttpMethod.Get, $"/repos/{RepoA.FullName}/issues", _ =>
            FakeGitHub.Json(new { message = "Server Error" }, HttpStatusCode.BadGateway));

        await RunAtAsync(T0);

        Assert.Null(await LastSyncedAtAsync(RepoA));
        Assert.Null(await QueryAsync(db => db.Repositories.Where(r => r.Id == RepoA.Id).Select(r => r.RemovedAt).SingleAsync(Ct)));
        Assert.Equal(T0, await LastSyncedAtAsync(RepoB));
        Assert.Null(Sync.RateLimitedUntil);
    }

    private static HttpResponseMessage RateLimited(DateTimeOffset reset)
    {
        var limited = FakeGitHub.Json(new { message = "API rate limit exceeded" }, HttpStatusCode.Forbidden);
        limited.Headers.Add("x-ratelimit-remaining", "0");
        limited.Headers.Add("x-ratelimit-reset", reset.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return limited;
    }

    [Fact]
    public async Task Gone_repo_is_marked_removed_and_the_run_goes_on()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        Serve(RepoB, [Issue(RepoB, 1, Customer, T0.AddDays(-2))]);
        factory.GitHub.Map(HttpMethod.Get, $"/repos/{RepoA.FullName}/issues", _ =>
            FakeGitHub.Json(new { message = "Not Found" }, HttpStatusCode.NotFound));

        await RunAtAsync(T0);

        var repos = await QueryAsync(db => db.Repositories.OrderBy(r => r.Id).ToListAsync(Ct));
        Assert.Equal(T0, repos[0].RemovedAt);
        Assert.Null(repos[1].RemovedAt);
        Assert.Null(await LastSyncedAtAsync(RepoA));
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(i => i.RepositoryId == RepoB.Id, Ct)));
    }

    [Fact]
    public async Task Repo_no_longer_installed_is_marked_removed_and_returns_when_listed_again()
    {
        Serve(RepoA, []);
        Serve(RepoB, []);
        await RunAtAsync(T0);

        factory.GitHub.Repos.Remove(RepoB);
        await RunAtAsync(T0.AddHours(1));
        Assert.Equal(T0.AddHours(1), await QueryAsync(db => db.Repositories.Where(r => r.Id == RepoB.Id).Select(r => r.RemovedAt).SingleAsync(Ct)));

        factory.GitHub.Repos.Add(RepoB);
        await RunAtAsync(T0.AddHours(2));
        Assert.Null(await QueryAsync(db => db.Repositories.Where(r => r.Id == RepoB.Id).Select(r => r.RemovedAt).SingleAsync(Ct)));
        Assert.Null(await QueryAsync(db => db.Repositories.Where(r => r.Id == RepoA.Id).Select(r => r.RemovedAt).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Orphan_comment_does_not_hold_back_the_sync()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        await RunAtAsync(T0);

        // Issue 9 is left out of the issue listing, as a spam-hidden issue is, so only its comment is listed.
        var orphan = Comment(RepoA, 802, 9, Customer, T0.AddMinutes(50));
        Serve(RepoA,
            [Issue(RepoA, 1, Customer, T0.AddDays(-2), T0.AddMinutes(10))],
            [Comment(RepoA, 801, 1, Customer, T0.AddMinutes(10)), orphan]);
        await RunAtAsync(T0.AddHours(1));

        Assert.Equal([801L], await QueryAsync(db => db.Comments.Select(c => c.Id).ToListAsync(Ct)));
        Assert.Equal(T0.AddHours(1), await LastSyncedAtAsync(RepoA));

        // The issue is listed again after a later update. Its comment is older than this window and is still stored.
        Serve(RepoA,
            [Issue(RepoA, 1, Customer, T0.AddDays(-2), T0.AddMinutes(10)), Issue(RepoA, 9, Customer, T0.AddMinutes(40), T0.AddMinutes(90))],
            [Comment(RepoA, 801, 1, Customer, T0.AddMinutes(10)), orphan]);
        await RunAtAsync(T0.AddHours(2));

        Assert.Equal([801L, 802L], await QueryAsync(db => db.Comments.OrderBy(c => c.Id).Select(c => c.Id).ToListAsync(Ct)));
        Assert.Equal(T0.AddHours(2), await LastSyncedAtAsync(RepoA));
    }

    [Fact]
    public async Task Repo_with_issues_turned_off_is_skipped_not_removed()
    {
        var fork = Repo(700103, "fork") with { HasIssues = false };
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        Serve(fork, []);
        factory.GitHub.Map(HttpMethod.Get, $"/repos/{fork.FullName}/issues", _ =>
            FakeGitHub.Json(new { message = "Issues are disabled for this repo" }, HttpStatusCode.Gone));

        await RunAtAsync(T0);

        var stored = await QueryAsync(db => db.Repositories.SingleAsync(r => r.Id == fork.Id, Ct));
        Assert.False(stored.HasIssues);
        Assert.Null(stored.RemovedAt);
        Assert.Null(await LastSyncedAtAsync(fork));
        Assert.DoesNotContain(factory.GitHub.Requests, r => r.Path.StartsWith($"/repos/{fork.FullName}/", StringComparison.Ordinal));
        Assert.Equal(T0, await LastSyncedAtAsync(RepoA));
    }

    [Fact]
    public async Task Failed_write_in_one_repo_does_not_stop_the_others()
    {
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        Serve(RepoB, [Issue(RepoB, 1, Customer, T0.AddDays(-2))]);
        await using var failing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new IssueWriteFails(RepoA.Id)))));

        await failing.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);

        Assert.Null(await LastSyncedAtAsync(RepoA));
        Assert.Equal(T0, await LastSyncedAtAsync(RepoB));
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(i => i.RepositoryId == RepoB.Id, Ct)));
    }

    [Fact]
    public async Task Relisted_repo_resyncs_without_inbox_flood()
    {
        Serve(RepoA, []);
        Serve(RepoB, [Issue(RepoB, 1, Customer, T0.AddDays(-2))]);
        await RunAtAsync(T0);
        factory.GitHub.Repos.Remove(RepoB);
        await RunAtAsync(T0.AddHours(1));

        // While the repository was not installed, a customer opened an issue and commented.
        Serve(RepoB,
            [Issue(RepoB, 1, Customer, T0.AddDays(-2), T0.AddHours(3)), Issue(RepoB, 2, Customer, T0.AddHours(2))],
            [Comment(RepoB, 901, 1, Customer, T0.AddHours(3))]);
        await RunAtAsync(T0.AddHours(5));

        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(2, await QueryAsync(db => db.Issues.CountAsync(i => i.RepositoryId == RepoB.Id, Ct)));
        Assert.Equal(1, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(T0.AddHours(5), await LastSyncedAtAsync(RepoB));
    }

    [Fact]
    public async Task Zero_interval_is_refused_at_start()
    {
        await using var host = factory.WithWebHostBuilder(b => b.UseSetting("Sync:Interval", "00:00:00"));

        Assert.ThrowsAny<Exception>(() => host.Services);
    }

    [Fact]
    public async Task New_installation_repository_is_synced_from_the_queue()
    {
        // The start-up run sees no repositories, so only the queue can bring the new one in.
        var listings = 0;
        factory.GitHub.Map(HttpMethod.Get, "/installation/repositories", _ =>
        {
            var repositories = Interlocked.Increment(ref listings) == 1 ? [] : new[] { RepoA };
            return FakeGitHub.Json(new { total_count = repositories.Length, repositories });
        });
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        await using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("Sync:Interval", "1.00:00:00")
            .ConfigureServices(s => s.AddHostedService<CatchUpService>()));

        Assert.True(host.Services.GetRequiredService<SyncQueue>().TryEnqueue(RepoA.Id));

        var deadline = DateTime.UtcNow.AddSeconds(15);
        // The last sync time is saved after the issues and comments, so it marks the end of the sync.
        while (await LastSyncedAtAsync(RepoA) is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "The queued repository was not synced.");
            await Task.Delay(50, Ct);
        }
        Assert.Equal(T0, await LastSyncedAtAsync(RepoA));
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Full_run_request_syncs_without_waiting_for_the_interval()
    {
        // The start-up run sees no repositories, so only the requested run can bring the new one in.
        var listings = 0;
        factory.GitHub.Map(HttpMethod.Get, "/installation/repositories", _ =>
        {
            var repositories = Interlocked.Increment(ref listings) == 1 ? [] : new[] { RepoA };
            return FakeGitHub.Json(new { total_count = repositories.Length, repositories });
        });
        Serve(RepoA, [Issue(RepoA, 1, Customer, T0.AddDays(-2))]);
        await using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("Sync:Interval", "1.00:00:00")
            .ConfigureServices(s => s.AddHostedService<CatchUpService>()));
        var queue = host.Services.GetRequiredService<SyncQueue>();

        // Waits until the start-up run has listed the repositories, so the request comes after that listing.
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (Volatile.Read(ref listings) < 1)
        {
            Assert.True(DateTime.UtcNow < deadline, "The start-up run did not happen.");
            await Task.Delay(50, Ct);
        }
        queue.RequestFullRun();

        while (await LastSyncedAtAsync(RepoA) is null)
        {
            Assert.True(DateTime.UtcNow < deadline, "The requested full run did not happen.");
            await Task.Delay(50, Ct);
        }
        Assert.Equal(T0, await LastSyncedAtAsync(RepoA));
    }

    private sealed class LinkWriteFails : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            Armed && eventData.Context!.ChangeTracker.Entries<PullRequestLink>().Any()
                ? throw new InvalidOperationException("The write failed.")
                : ValueTask.FromResult(result);
    }

    /// <summary>Fails every save that writes an issue of one repository, as a broken row or a lost connection would.</summary>
    private sealed class IssueWriteFails(long repositoryId) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<Issue>().Any(e => e.Entity.RepositoryId == repositoryId)
                ? throw new InvalidOperationException("The write failed.")
                : ValueTask.FromResult(result);
    }

    /// <summary>
    /// Stores the comment from another connection right before the sync inserts it, as a webhook delivery handled at
    /// the same moment would. The sync has already looked for the comment and missed it by then.
    /// </summary>
    private sealed class CommentStoredMeanwhile(string connectionString, long commentId, long issueId) : SaveChangesInterceptor
    {
        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var insertsComment = eventData.Context!.ChangeTracker.Entries<Comment>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == commentId);
            if (insertsComment && !Fired)
            {
                Fired = true;
                await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
                other.Comments.Add(new Comment
                {
                    Id = commentId,
                    IssueId = issueId,
                    AuthorId = Customer.Id,
                    AuthorLogin = Customer.Login,
                    Body = "From the webhook",
                    CreatedAt = T0.AddMinutes(10),
                    UpdatedAt = T0.AddMinutes(10),
                });
                other.InboxEntries.Add(new InboxEntry
                {
                    IssueId = issueId,
                    CommentId = commentId,
                    Kind = InboxKind.CommentCreated,
                    ActorId = Customer.Id,
                    ActorLogin = Customer.Login,
                    OccurredAt = T0.AddMinutes(10),
                });
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }
}
