using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Sync;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Rules;

public sealed class CloseRuleTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const long RepoA = 700001;
    private const string IssuePath = "/repos/owner/garge-app/issues/1";
    private const long IssueId = 3100000001;
    private static readonly GhRepository GargeApp = new(RepoA, "garge-app", "owner/garge-app", false, false,
        "https://github.com/owner/garge-app", new GhRepositoryOwner(FakeGitHub.Owner.Id));
    private static readonly DateTimeOffset ClosedAt = new(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        factory.GitHub.Reset();
        factory.Clock.Now = null;
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "TRUNCATE \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"SyncStates\", \"WebhookDeliveries\", "
                + "\"RuleRuns\", \"OwnerWrites\", \"BulkRuns\", \"PullRequestLinks\" CASCADE",
                Ct);
            await db.Rules.Where(r => !r.IsBuiltIn).ExecuteDeleteAsync(Ct);
            return await db.Rules.Where(r => r.Id == Rule.CloseRuleId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Enabled, true), Ct);
        });
        if (!await QueryAsync(db => db.UserTokens.AnyAsync(t => t.LoginProvider == "GitHub", Ct)))
        {
            using var client = factory.CreateClient();
            var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<HttpResponseMessage> PostAsync(string file, Action<JsonNode> edit, Guid? delivery = null)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Webhooks", "Payloads", file)))!;
        edit(node);
        var body = node.ToJsonString();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/github/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-GitHub-Event", file.Split('-')[0]);
        request.Headers.Add("X-GitHub-Delivery", (delivery ?? Guid.NewGuid()).ToString());
        request.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(ApiFactory.WebhookSecret), Encoding.UTF8.GetBytes(body))));
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    /// <summary>Opens issue 1 of garge-app, or closes it.</summary>
    private Task<HttpResponseMessage> IssueAsync(string action = "opened") =>
        PostAsync("issues-opened.json", p =>
        {
            p["action"] = action;
            p["issue"]!["number"] = 1;
            p["issue"]!["id"] = IssueId;
            if (action == "closed")
            {
                p["issue"]!["state"] = "closed";
                p["issue"]!["closed_at"] = "2026-12-20T10:00:00Z";
                p["issue"]!["updated_at"] = "2026-12-20T10:00:00Z";
            }
        });

    private enum PullState
    {
        Open,
        Merged,
        ClosedUnmerged,
    }

    /// <summary>A <c>pull_request</c> event for pull request <paramref name="number"/> of garge-app, updated at <paramref name="hour"/>.</summary>
    private Task<HttpResponseMessage> PullAsync(int number, string body, PullState state, int hour, string? action = null, Guid? delivery = null) =>
        PostAsync("pull_request-opened.json", p =>
        {
            p["action"] = action ?? (state == PullState.Open ? "opened" : "closed");
            p["number"] = number;
            var pull = p["pull_request"]!;
            pull["id"] = 2900000000 + number;
            pull["number"] = number;
            pull["body"] = body;
            var at = new DateTimeOffset(2026, 12, 20, hour, 0, 0, TimeSpan.Zero).ToString("O");
            pull["updated_at"] = at;
            if (state != PullState.Open)
            {
                pull["state"] = "closed";
                pull["closed_at"] = at;
                pull["merged_at"] = state == PullState.Merged ? at : null;
            }
        }, delivery);

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<List<RuleRun>> RunsAsync() => QueryAsync(db => db.RuleRuns.AsNoTracking().OrderBy(r => r.Id).ToListAsync(Ct));

    private Task<List<OwnerWrite>> WritesAsync() => QueryAsync(db => db.OwnerWrites.AsNoTracking().OrderBy(w => w.Id).ToListAsync(Ct));

    private List<RecordedRequest> RepoWrites() =>
        [.. factory.GitHub.Requests.Where(r => r.Path.StartsWith("/repos/", StringComparison.Ordinal) && r.Method != HttpMethod.Get)];

    /// <summary>Lets the fake GitHub take a comment on issue 1 and close it.</summary>
    private void MapCommentAndClose()
    {
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", r => FakeGitHub.Json(
            new GhComment(2700000001, $"https://api.github.com/repos/owner/garge-app/issues/1", new GhUser(FakeGitHub.Owner.Id, FakeGitHub.Owner.Login, "User"),
                JsonElement.Parse(r.Body).GetProperty("body").GetString(), ClosedAt, ClosedAt), HttpStatusCode.Created));
        factory.GitHub.Map(HttpMethod.Patch, IssuePath, _ => FakeGitHub.Json(new GhIssue(IssueId, 1, "Sensor shows no humidity after update", "",
            "closed", "completed", new GhUser(5005, "customer", "User"), [], null, ClosedAt.AddDays(-1), ClosedAt, ClosedAt,
            "https://github.com/owner/garge-app/issues/1")));
    }

    private static void AssertQueuedClose(List<OwnerWrite> writes, RuleRun run, string comment)
    {
        Assert.Equal(
            [(OwnerWriteKind.Close, null, OwnerWriteStatus.Queued), (OwnerWriteKind.Comment, comment, OwnerWriteStatus.Queued)],
            writes.Select(w => (w.Kind, w.Value, w.Status)));
        Assert.All(writes, w => Assert.Equal((IssueId, (long?)run.Id), (w.IssueId, w.RuleRunId)));
        Assert.Equal(
            [(RuleActionKind.Close, null, "Queued", (long?)writes[0].Id), (RuleActionKind.PostSavedReply, comment, "Queued", writes[1].Id)],
            run.Steps.Select(s => (s.Kind, s.Value, s.Status, s.OwnerWriteId)));
    }

    [Fact]
    public async Task Issue_closes_when_the_last_of_two_linked_prs_merges()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Open, 9);

        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());

        await PullAsync(11, "Fixes #1", PullState.Merged, 11);
        var run = Assert.Single(await RunsAsync());
        Assert.Equal((Rule.CloseRuleId, $"close:{IssueId}:10,11", IssueId, "garge-app", 1), (run.RuleId, run.EventKey, run.IssueId, run.RepoName, run.Number));
        AssertQueuedClose(await WritesAsync(), run, "Closed by #10 and #11.");

        MapCommentAndClose();
        Assert.Equal(2, await factory.DrainAsync());

        var sent = RepoWrites();
        Assert.Equal([(HttpMethod.Patch, IssuePath), (HttpMethod.Post, $"{IssuePath}/comments")], sent.Select(r => (r.Method, r.Path)));
        Assert.All(sent, r => Assert.Equal("Bearer gho_fake_access", r.Authorization));
        Assert.Equal("Closed by #10 and #11.", JsonElement.Parse(sent[1].Body).GetProperty("body").GetString());
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Done, w.Status));
        var stored = await QueryAsync(async db => (
            (await db.Issues.SingleAsync(i => i.Id == IssueId, Ct)).State,
            await db.PlanItems.Where(p => p.IssueId == IssueId).Join(db.BoardColumns, p => p.ColumnId, c => c.Id, (p, c) => c.Role).SingleAsync(Ct)));
        Assert.Equal((IssueState.Closed, BoardColumnRole.Done), stored);
        Assert.Single(await RunsAsync());
    }

    /// <summary>
    /// Issue 1 has pull request 10 open and quiet for a day, and pull request 11 merged. The catch-up sync then looks
    /// up pull request 10.
    /// </summary>
    private async Task QuietPullAndCatchUpAsync()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Merged, 10);
        Assert.Empty(await WritesAsync());

        factory.GitHub.Repos.Add(GargeApp);
        var lastSync = new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.Zero);
        await QueryAsync(async db =>
        {
            if (await db.SyncStates.FindAsync([RepoA], Ct) is not { } state)
                db.SyncStates.Add(state = new SyncState { RepositoryId = RepoA });
            state.LastSyncedAt = lastSync;
            state.FirstSyncedAt = lastSync;
            return await db.SaveChangesAsync(Ct);
        });
        factory.Clock.Now = lastSync.AddHours(1);
        factory.GitHub.Map(HttpMethod.Get, "/repos/owner/garge-app/issues/10", _ => FakeGitHub.Json(new { message = "Not Found" }, HttpStatusCode.NotFound));

        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
    }

    /// <summary>Stamps pull request 43 as a newer release that reads closing references another way would.</summary>
    private Task<int> StampedByNewerRulesAsync() => QueryAsync(db => db.Issues.Where(i => i.Number == 43)
        .ExecuteUpdateAsync(s => s.SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion + 1), Ct));

    private Task<List<int>> LinkedIssuesOf43Async() =>
        QueryAsync(db => db.PullRequestLinks.Where(l => l.PullRequestNumber == 43).OrderBy(l => l.IssueNumber).Select(l => l.IssueNumber).ToListAsync(Ct));

    [Fact]
    public async Task Older_release_closes_nothing_by_links_newer_rules_built_from_an_earlier_body()
    {
        await IssueAsync();
        await PullAsync(43, "Fixes #1", PullState.Open, 9);
        await StampedByNewerRulesAsync();

        // The body no longer names issue 1, and the merge comes after.
        await PullAsync(43, "Part of the release work", PullState.Open, 10, action: "edited");
        await PullAsync(43, "Part of the release work", PullState.Merged, 11);

        Assert.Empty(await WritesAsync());
        Assert.Empty(await RunsAsync());
        Assert.Equal(IssueState.Open, await QueryAsync(db => db.Issues.Where(i => i.Id == IssueId).Select(i => i.State).SingleAsync(Ct)));
        // The newer release's catch-up sees links built from an earlier body than the stored one.
        var pull = await QueryAsync(db => db.Issues.AsNoTracking().SingleAsync(i => i.Number == 43, Ct));
        Assert.Equal((new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero)),
            (pull.LinksBuiltAt, pull.UpdatedAt));
    }

    [Fact]
    public async Task Older_release_still_closes_by_newer_links_when_the_body_did_not_change()
    {
        await IssueAsync();
        await PullAsync(43, "Fixes #1", PullState.Open, 9);
        await StampedByNewerRulesAsync();

        await PullAsync(43, "Fixes #1", PullState.Merged, 11);

        Assert.Equal([OwnerWriteKind.Close, OwnerWriteKind.Comment], (await WritesAsync()).Select(w => w.Kind));
        var pull = await QueryAsync(db => db.Issues.AsNoTracking().SingleAsync(i => i.Number == 43, Ct));
        // The links still match the stored body, so the next update can trust them too.
        Assert.Equal((PullRequestLinks.RulesVersion + 1, (DateTimeOffset?)pull.UpdatedAt), (pull.LinksVersion, pull.LinksBuiltAt));
    }

    [Fact]
    public async Task Catch_up_builds_links_an_older_release_left_and_runs_the_merge_it_held_back()
    {
        var start = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        factory.GitHub.Repos.Add(GargeApp);
        factory.GitHub.Issues[GargeApp.FullName] = [];
        factory.GitHub.InstallationTokenExpiresAt = start.AddDays(2);
        factory.Clock.Now = start;
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
        await IssueAsync();
        await PullAsync(43, "Part of the release work", PullState.Open, 9);
        var rule = await QueryAsync(async db =>
        {
            var added = new Rule
            {
                Name = "Merged gets shipped", Enabled = true, Trigger = RuleTrigger.PullRequestMerged,
                Actions = [new RuleAction { Kind = RuleActionKind.AddLabel, Label = "shipped" }],
            };
            db.Rules.Add(added);
            await db.SaveChangesAsync(Ct);
            return added;
        });
        // As an older release stored the edit that names issue 1 and the merge, next to links from the first body.
        var mergedAt = new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        await QueryAsync(db => db.Issues.Where(i => i.Number == 43).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.Body, "Fixes #1")
            .SetProperty(i => i.State, IssueState.Closed)
            .SetProperty(i => i.MergedAt, mergedAt)
            .SetProperty(i => i.ClosedAt, mergedAt)
            .SetProperty(i => i.UpdatedAt, mergedAt), Ct));
        Assert.Empty(await LinkedIssuesOf43Async());

        factory.Clock.Now = start.AddHours(4);
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);

        Assert.Equal([1], await LinkedIssuesOf43Async());
        Assert.Equal(mergedAt, await QueryAsync(db => db.Issues.Where(i => i.Number == 43).Select(i => i.LinksBuiltAt).SingleAsync(Ct)));
        var writes = await WritesAsync();
        Assert.Equal([(OwnerWriteKind.AddLabel, IssueId), (OwnerWriteKind.Close, IssueId), (OwnerWriteKind.Comment, IssueId)],
            writes.Select(w => (w.Kind, w.IssueId)).OrderBy(w => w.Kind));
        Assert.Contains(await RunsAsync(), r => r.RuleId == rule.Id && r.EventKey == $"pr-merged:{RepoA}:43:1");

        // The next run finds nothing left to build and runs nothing again.
        factory.Clock.Now = start.AddHours(5);
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
        Assert.Equal(writes.Count, (await WritesAsync()).Count);
    }

    private Task<Rule> AddMergedRuleAsync() => QueryAsync(async db =>
    {
        var rule = new Rule
        {
            Name = "Merged gets shipped", Enabled = true, Trigger = RuleTrigger.PullRequestMerged,
            Actions = [new RuleAction { Kind = RuleActionKind.AddLabel, Label = "shipped" }],
        };
        db.Rules.Add(rule);
        await db.SaveChangesAsync(Ct);
        return rule;
    });

    [Fact]
    public async Task Newer_release_runs_the_held_back_merge_when_a_webhook_comes_before_its_catch_up()
    {
        await IssueAsync();
        var rule = await AddMergedRuleAsync();
        await PullAsync(43, "Fixes #1", PullState.Open, 9);
        // As an older release stored a reworded body and the merge without their events, next to links from the first body.
        var mergedAt = new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        await QueryAsync(db => db.Issues.Where(i => i.Number == 43).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.Body, "Fixes #1 for the release")
            .SetProperty(i => i.State, IssueState.Closed)
            .SetProperty(i => i.MergedAt, mergedAt)
            .SetProperty(i => i.ClosedAt, mergedAt)
            .SetProperty(i => i.UpdatedAt, mergedAt), Ct));

        await PullAsync(43, "Fixes #1 for the release, with notes", PullState.Merged, 12, action: "edited");

        Assert.Equal([1], await LinkedIssuesOf43Async());
        Assert.Equal([OwnerWriteKind.AddLabel, OwnerWriteKind.Close, OwnerWriteKind.Comment], (await WritesAsync()).Select(w => w.Kind).Order());
        Assert.Contains(await RunsAsync(), r => r.RuleId == rule.Id && r.EventKey == $"pr-merged:{RepoA}:43:1");
    }

    [Fact]
    public async Task Newer_release_runs_no_merge_again_for_an_older_release_edit_after_the_merge()
    {
        await IssueAsync();
        await AddMergedRuleAsync();
        await PullAsync(43, "Fixes #1", PullState.Open, 9);
        await PullAsync(43, "Fixes #1", PullState.Merged, 10);
        await PullAsync(43, "Fixes #1, see the notes", PullState.Merged, 11, action: "edited");
        // Long after, with the runs pruned and the issue closed, an older release stores another edit.
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct);
            await db.Issues.Where(i => i.Id == IssueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.State, IssueState.Closed), Ct);
            return await db.Issues.Where(i => i.Number == 43).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Body, "Fixes #1, see the release notes")
                .SetProperty(i => i.MergedAt, new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero))
                .SetProperty(i => i.UpdatedAt, new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)), Ct);
        });

        await PostAsync("pull_request-opened.json", p =>
        {
            p["action"] = "edited";
            p["number"] = 43;
            var pull = p["pull_request"]!;
            pull["id"] = 2900000043;
            pull["number"] = 43;
            pull["body"] = "Fixes #1, see the release notes and the docs";
            pull["updated_at"] = new DateTimeOffset(2026, 12, 20, 13, 0, 0, TimeSpan.Zero).ToString("O");
            pull["state"] = "closed";
            pull["closed_at"] = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero).ToString("O");
            pull["merged_at"] = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero).ToString("O");
        });

        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
    }

    [Fact]
    public async Task Catch_up_runs_no_merge_again_for_an_edit_after_the_merge()
    {
        var start = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        factory.GitHub.Repos.Add(GargeApp);
        factory.GitHub.Issues[GargeApp.FullName] = [];
        factory.GitHub.InstallationTokenExpiresAt = start.AddDays(2);
        factory.Clock.Now = start;
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
        await IssueAsync();
        await QueryAsync(db =>
        {
            db.Rules.Add(new Rule
            {
                Name = "Merged gets shipped", Enabled = true, Trigger = RuleTrigger.PullRequestMerged,
                Actions = [new RuleAction { Kind = RuleActionKind.AddLabel, Label = "shipped" }],
            });
            return db.SaveChangesAsync(Ct);
        });
        await PullAsync(43, "Fixes #1", PullState.Open, 9);
        await PullAsync(43, "Fixes #1", PullState.Merged, 10);
        await PullAsync(43, "Fixes #1, see the notes", PullState.Merged, 11, action: "edited");
        // GitHub keeps the merge time of 10:00 on the later edit.
        await QueryAsync(db => db.Issues.Where(i => i.Number == 43)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.MergedAt, new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero)), Ct));
        // Long after, with the runs pruned and the issue closed, an older release stores another edit.
        await QueryAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct);
            await db.Issues.Where(i => i.Id == IssueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.State, IssueState.Closed), Ct);
            return await db.Issues.Where(i => i.Number == 43).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.Body, "Fixes #1, see the release notes")
                .SetProperty(i => i.UpdatedAt, new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero)), Ct);
        });

        factory.Clock.Now = start.AddHours(5);
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);

        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
        Assert.Equal([1], await LinkedIssuesOf43Async());
    }

    [Fact]
    public async Task Catch_up_closes_by_unchanged_links_when_an_older_release_held_back_the_merge()
    {
        var start = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        factory.GitHub.Repos.Add(GargeApp);
        factory.GitHub.Issues[GargeApp.FullName] = [];
        factory.GitHub.InstallationTokenExpiresAt = start.AddDays(2);
        factory.Clock.Now = start;
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
        await IssueAsync();
        await PullAsync(43, "Fixes #1", PullState.Open, 9);
        // An older release stored a reworded body that still closes issue 1, and the merge, without their events.
        var mergedAt = new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        await QueryAsync(db => db.Issues.Where(i => i.Number == 43).ExecuteUpdateAsync(s => s
            .SetProperty(i => i.Body, "Fixes #1 for the next release")
            .SetProperty(i => i.State, IssueState.Closed)
            .SetProperty(i => i.MergedAt, mergedAt)
            .SetProperty(i => i.ClosedAt, mergedAt)
            .SetProperty(i => i.UpdatedAt, mergedAt), Ct));

        factory.Clock.Now = start.AddHours(4);
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);

        Assert.Equal([1], await LinkedIssuesOf43Async());
        Assert.Equal([OwnerWriteKind.Close, OwnerWriteKind.Comment], (await WritesAsync()).Select(w => w.Kind));
    }

    private Task<List<int>> LinkedPullNumbersAsync() =>
        QueryAsync(db => db.PullRequestLinks.OrderBy(l => l.PullRequestNumber).Select(l => l.PullRequestNumber).ToListAsync(Ct));

    [Fact]
    public async Task Linked_pr_gone_from_github_no_longer_blocks_the_close()
    {
        await QuietPullAndCatchUpAsync();

        var run = Assert.Single(await RunsAsync());
        AssertQueuedClose(await WritesAsync(), run, "Closed by #11.");
        Assert.False(await QueryAsync(db => db.Issues.AnyAsync(i => i.RepositoryId == RepoA && i.Number == 10, Ct)));
        Assert.Equal([11], await LinkedPullNumbersAsync());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public async Task Linked_pr_not_found_in_a_repo_the_app_cannot_reach_keeps_its_links(HttpStatusCode repoStatus, bool repoRemoved)
    {
        factory.GitHub.Map(HttpMethod.Get, "/repos/owner/garge-app", _ => FakeGitHub.Json(new { message = "No" }, repoStatus));

        await QuietPullAndCatchUpAsync();

        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
        Assert.True(await QueryAsync(db => db.Issues.AnyAsync(i => i.RepositoryId == RepoA && i.Number == 10, Ct)));
        Assert.Equal([10, 11], await LinkedPullNumbersAsync());
        Assert.Equal(repoRemoved, await QueryAsync(db => db.Repositories.Where(r => r.Id == RepoA).Select(r => r.RemovedAt != null).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Two_linked_prs_merging_at_once_close_the_issue_once()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Open, 9);
        using var stored = new CountdownEvent(2);
        using var evaluated = new CountdownEvent(2);

        // Each merge is stored in its own transaction, and neither is looked at before both are stored. Neither
        // commits before both were looked at, unless one waits for the other, which then gets a moment to finish.
        async Task MergeAsync(int number)
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            var at = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
            await db.Issues.Where(i => i.RepositoryId == RepoA && i.Number == number).ExecuteUpdateAsync(s => s
                .SetProperty(i => i.State, IssueState.Closed)
                .SetProperty(i => i.ClosedAt, at)
                .SetProperty(i => i.MergedAt, at), Ct);
            stored.Signal();
            await Task.Run(() => stored.Wait(TimeSpan.FromSeconds(30), Ct), Ct);
            await scope.ServiceProvider.GetRequiredService<CloseRule>().EvaluateAsync(RepoA, 1, Ct);
            evaluated.Signal();
            await Task.Run(() => evaluated.Wait(TimeSpan.FromSeconds(2), Ct), Ct);
            await transaction.CommitAsync(Ct);
        }

        await Task.WhenAll(Task.Run(() => MergeAsync(10), Ct), Task.Run(() => MergeAsync(11), Ct));

        var run = Assert.Single(await RunsAsync());
        AssertQueuedClose(await WritesAsync(), run, "Closed by #10 and #11.");
    }

    [Fact]
    public async Task Unmerged_close_does_not_count()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        Assert.Empty(await WritesAsync());

        await PullAsync(11, "Fixes #1", PullState.ClosedUnmerged, 11);

        var run = Assert.Single(await RunsAsync());
        Assert.Equal($"close:{IssueId}:10", run.EventKey);
        AssertQueuedClose(await WritesAsync(), run, "Closed by #10.");
    }

    [Fact]
    public async Task Lone_linked_pr_closed_unmerged_leaves_the_issue_open()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);

        await PullAsync(10, "Fixes #1", PullState.ClosedUnmerged, 10);

        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
    }

    [Fact]
    public async Task Link_removed_by_an_edit_lets_the_issue_close()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        Assert.Empty(await WritesAsync());

        await PullAsync(11, "Part of #1", PullState.Open, 11, action: "edited");

        var run = Assert.Single(await RunsAsync());
        AssertQueuedClose(await WritesAsync(), run, "Closed by #10.");
    }

    [Fact]
    public async Task Closed_issue_is_never_reopened()
    {
        await IssueAsync();
        await IssueAsync("closed");

        await PullAsync(10, "Fixes #1", PullState.Open, 11);
        await PullAsync(10, "Fixes #1", PullState.Merged, 12);

        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
        Assert.Equal(IssueState.Closed, await QueryAsync(db => db.Issues.Where(i => i.Id == IssueId).Select(i => i.State).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Close_rule_runs_once_per_merged_set()
    {
        var start = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        factory.GitHub.Repos.Add(GargeApp);
        factory.GitHub.Issues[GargeApp.FullName] = [];
        factory.GitHub.InstallationTokenExpiresAt = start.AddDays(2);
        factory.Clock.Now = start;
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);

        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(11, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        var lastMerge = Guid.NewGuid();
        await PullAsync(11, "Fixes #1", PullState.Merged, 11, delivery: lastMerge);
        Assert.Equal($"close:{IssueId}:10,11", Assert.Single(await RunsAsync()).EventKey);

        // The same merge delivered again and a catch-up that lists everything again.
        await PullAsync(11, "Fixes #1", PullState.Merged, 11, delivery: lastMerge);
        await PullAsync(11, "Fixes #1", PullState.Merged, 11);
        var merged = new DateTimeOffset(2026, 12, 20, 11, 0, 0, TimeSpan.Zero);
        factory.GitHub.Issues[GargeApp.FullName] =
        [
            new GhIssue(3100000011, 11, "Fix humidity reading", "Fixes #1", "closed", null, new GhUser(5005, "customer", "User"), [],
                new GhPullRequestRef(merged), merged, merged, merged, "https://github.com/owner/garge-app/pull/11"),
        ];
        factory.Clock.Now = start.AddHours(4);
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
        Assert.Single(await RunsAsync());
        Assert.Equal(2, (await WritesAsync()).Count);

        // The close failed on GitHub, then an edit of a merged pull request makes the rule look again at the same set.
        await QueryAsync(db => db.OwnerWrites.ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, OwnerWriteStatus.Failed), Ct));
        await PullAsync(10, "Fixes #1, fixes #2", PullState.Merged, 12, action: "edited");

        Assert.Single(await RunsAsync());
        Assert.Equal(2, (await WritesAsync()).Count);
    }

    private sealed class BrokenTokens : IGitHubUserTokens
    {
        public Task<string?> GetAccessTokenAsync(string userId, CancellationToken ct) =>
            throw new InvalidOperationException("The database went away.");

        public Task RemoveTokensAsync(string userId, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Comment_waits_for_a_close_that_is_tried_again()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        factory.Clock.Now = now;
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        MapCommentAndClose();

        // The close breaks before any request leaves, so it is tried again after the usual wait.
        await using (var broken = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddScoped<IGitHubUserTokens, BrokenTokens>())))
            await Assert.ThrowsAnyAsync<Exception>(() => broken.Services.GetRequiredService<OwnerWriteRunner>().DrainAsync(Ct));
        Assert.Equal(0, await factory.DrainAsync());
        Assert.Empty(RepoWrites());
        Assert.Equal([OwnerWriteStatus.Queued, OwnerWriteStatus.Queued], (await WritesAsync()).Select(w => w.Status));

        factory.Clock.Now = now + OwnerWriteRunner.RetryWait;
        Assert.Equal(2, await factory.DrainAsync());

        Assert.Equal([(HttpMethod.Patch, IssuePath), (HttpMethod.Post, $"{IssuePath}/comments")], RepoWrites().Select(r => (r.Method, r.Path)));
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Done, w.Status));
    }

    [Fact]
    public async Task Issue_stays_closed_when_its_comment_fails()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        MapCommentAndClose();
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(new { message = "Forbidden" }, HttpStatusCode.Forbidden));

        await factory.DrainAsync();

        Assert.Equal([OwnerWriteStatus.Done, OwnerWriteStatus.Failed], (await WritesAsync()).Select(w => w.Status));
        Assert.Equal(IssueState.Closed, await QueryAsync(db => db.Issues.Where(i => i.Id == IssueId).Select(i => i.State).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Close_rule_comment_waits_with_a_close_that_waits_for_sign_in()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        factory.Clock.Now = now;
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        var close = (await WritesAsync()).Single(w => w.Kind == OwnerWriteKind.Close);
        await QueryAsync(db => db.OwnerWrites.Where(w => w.Id == close.Id).ExecuteUpdateAsync(s => s
            .SetProperty(w => w.Status, OwnerWriteStatus.Waiting)
            .SetProperty(w => w.NotBefore, now.AddMinutes(10)), Ct));

        await factory.DrainAsync();

        var comment = (await WritesAsync()).Single(w => w.Kind == OwnerWriteKind.Comment);
        Assert.Equal((OwnerWriteStatus.Waiting, now.AddMinutes(10)), (comment.Status, comment.NotBefore));
        Assert.Empty(RepoWrites());
    }

    [Fact]
    public async Task Close_rule_comment_is_not_posted_on_an_issue_reopened_after_the_close()
    {
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        factory.Clock.Now = now;
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        MapCommentAndClose();
        await QueryAsync(db => db.OwnerWrites.Where(w => w.Kind == OwnerWriteKind.Comment)
            .ExecuteUpdateAsync(s => s.SetProperty(w => w.NotBefore, now.AddMinutes(10)), Ct));
        await factory.DrainAsync();

        // The owner reopens the issue before the comment is due.
        await QueryAsync(db => db.Issues.Where(i => i.Id == IssueId).ExecuteUpdateAsync(s => s.SetProperty(i => i.State, IssueState.Open), Ct));
        factory.Clock.Now = now.AddMinutes(10);
        await factory.DrainAsync();

        Assert.Equal([(HttpMethod.Patch, IssuePath)], RepoWrites().Select(r => (r.Method, r.Path)));
        Assert.Equal([OwnerWriteStatus.Done, OwnerWriteStatus.Unchanged], (await WritesAsync()).Select(w => w.Status));
    }

    [Fact]
    public async Task Close_rule_comment_is_not_posted_when_the_close_fails()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        MapCommentAndClose();
        factory.GitHub.Map(HttpMethod.Patch, IssuePath, _ => FakeGitHub.Json(new { message = "Forbidden" }, HttpStatusCode.Forbidden));

        await factory.DrainAsync();

        Assert.Equal([(HttpMethod.Patch, IssuePath)], RepoWrites().Select(r => (r.Method, r.Path)));
        var writes = await WritesAsync();
        Assert.Equal(
            [(OwnerWriteKind.Close, OwnerWriteStatus.Failed, "githubForbidden"), (OwnerWriteKind.Comment, OwnerWriteStatus.NotAttempted, OwnerWriteRunner.CloseFailed)],
            writes.Select(w => (w.Kind, w.Status, w.Code)));
        Assert.False(writes[1].EchoPending);
        Assert.Equal(IssueState.Open, await QueryAsync(db => db.Issues.Where(i => i.Id == IssueId).Select(i => i.State).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Bulk_close_still_queued_does_not_hold_back_the_close_rule()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await QueryAsync(async db =>
        {
            var bulk = new BulkRun { Action = "close", Total = 1, CreatedAt = ClosedAt };
            db.BulkRuns.Add(bulk);
            await db.SaveChangesAsync(Ct);
            db.OwnerWrites.Add(new OwnerWrite
            {
                Kind = OwnerWriteKind.Close, IssueId = IssueId, Status = OwnerWriteStatus.Queued, BulkRunId = bulk.Id, CreatedAt = ClosedAt, NotBefore = ClosedAt,
            });
            return await db.SaveChangesAsync(Ct);
        });

        await PullAsync(10, "Fixes #1", PullState.Merged, 10);

        var run = Assert.Single(await RunsAsync());
        AssertQueuedClose([.. (await WritesAsync()).Where(w => w.BulkRunId is null)], run, "Closed by #10.");
    }

    [Fact]
    public async Task Pull_request_merged_while_the_close_waits_queues_no_second_comment()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        await QueryAsync(db => db.OwnerWrites.ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, OwnerWriteStatus.Waiting), Ct));

        await PullAsync(12, "Fixes #1", PullState.Open, 11);
        await PullAsync(12, "Fixes #1", PullState.Merged, 12);

        Assert.Single(await RunsAsync());
        Assert.Equal(2, (await WritesAsync()).Count);
    }

    [Fact]
    public async Task Close_rule_switched_off_does_nothing()
    {
        await QueryAsync(db => db.Rules.Where(r => r.Id == Rule.CloseRuleId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Enabled, false), Ct));
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);

        await PullAsync(10, "Fixes #1", PullState.Merged, 10);

        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
    }

    [Fact]
    public async Task Close_rule_comment_is_not_posted_on_an_issue_closed_meanwhile()
    {
        await IssueAsync();
        await PullAsync(10, "Fixes #1", PullState.Open, 9);
        await PullAsync(10, "Fixes #1", PullState.Merged, 10);
        Assert.Equal(2, (await WritesAsync()).Count);

        await IssueAsync("closed");
        await factory.DrainAsync();

        Assert.Empty(RepoWrites());
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Unchanged, w.Status));
    }

    [Theory]
    [InlineData(new[] { 12 }, "Closed by #12.")]
    [InlineData(new[] { 15, 12 }, "Closed by #12 and #15.")]
    [InlineData(new[] { 18, 12, 15 }, "Closed by #12, #15 and #18.")]
    public void CloseComment_lists_numbers_in_order(int[] numbers, string comment) =>
        Assert.Equal(comment, CloseRule.CloseComment(numbers));
}
