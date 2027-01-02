using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Rules;

public sealed class RuleEngineTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const long RepoA = 700001;
    private const long RepoB = 700002;
    private const long IssueId = 3100000042;
    private const long NextColumnId = 2;
    private static readonly GhRepository GargeApp = new(RepoA, "garge-app", "owner/garge-app", false, false,
        "https://github.com/owner/garge-app", new GhRepositoryOwner(FakeGitHub.Owner.Id));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        factory.GitHub.Reset();
        factory.Clock.Now = null;
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"SyncStates\", \"WebhookDeliveries\", "
            + "\"RuleRuns\", \"OwnerWrites\", \"SavedReplies\" CASCADE; DELETE FROM \"Rules\" WHERE NOT \"IsBuiltIn\"",
            Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static JsonNode Payload(string file) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Webhooks", "Payloads", file)))!;

    private async Task<HttpResponseMessage> PostAsync(string file, Action<JsonNode>? edit = null, Guid? delivery = null)
    {
        var node = Payload(file);
        edit?.Invoke(node);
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

    private static void SetUser(JsonNode user, long id, string login, string type = "User")
    {
        user["id"] = id;
        user["login"] = login;
        user["type"] = type;
    }

    private static JsonArray Labels(params string[] names) =>
        [.. names.Select(n => (JsonNode)new JsonObject { ["name"] = n, ["color"] = "ededed" })];

    /// <summary>An <c>issues</c> event for issue 42 of garge-app, or another number when given.</summary>
    private Task<HttpResponseMessage> IssueEventAsync(string action, Action<JsonNode>? edit = null, int number = 42, Guid? delivery = null) =>
        PostAsync("issues-opened.json", p =>
        {
            p["action"] = action;
            p["issue"]!["number"] = number;
            p["issue"]!["id"] = IssueIdOf(number);
            edit?.Invoke(p);
        }, delivery);

    private static long IssueIdOf(int number) => 3100000000 + number;

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private Task<Rule> AddRuleAsync(RuleTrigger trigger, RuleConditions? conditions, string? triggerLabel, params RuleAction[] actions) =>
        QueryAsync(async db =>
        {
            var rule = new Rule
            {
                Name = "Rule " + Guid.NewGuid().ToString("N"),
                Enabled = true,
                Trigger = trigger,
                TriggerLabel = triggerLabel,
                Conditions = conditions ?? new RuleConditions(),
                Actions = [.. actions],
            };
            db.Rules.Add(rule);
            await db.SaveChangesAsync(Ct);
            return rule;
        });

    private static RuleAction AddLabel(string label) => new() { Kind = RuleActionKind.AddLabel, Label = label };

    private static RuleAction MarkTriaged => new() { Kind = RuleActionKind.MarkTriaged };

    private Task<List<RuleRun>> RunsAsync() => QueryAsync(db => db.RuleRuns.OrderBy(r => r.Id).ToListAsync(Ct));

    private Task<List<OwnerWrite>> WritesAsync() => QueryAsync(db => db.OwnerWrites.OrderBy(w => w.Id).ToListAsync(Ct));

    [Fact]
    public async Task Opened_issue_by_a_person_runs_a_matching_rule()
    {
        var rule = await AddRuleAsync(RuleTrigger.IssueOpened, new RuleConditions { RepositoryIds = [RepoA], Author = AuthorKind.Person }, null,
            AddLabel("customer"), new RuleAction { Kind = RuleActionKind.MoveToColumn, ColumnId = NextColumnId });

        await PostAsync("issues-opened.json");

        var run = Assert.Single(await RunsAsync());
        Assert.Equal((rule.Id, $"issue-opened:{IssueId}", IssueId, "garge-app", 42), (run.RuleId, run.EventKey, run.IssueId, run.RepoName, run.Number));
        var plan = await QueryAsync(db => db.PlanItems.SingleAsync(Ct));
        Assert.Equal((NextColumnId, (long?)null), (plan.ColumnId, plan.PreviousColumnId));
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteKind.AddLabel, "customer", OwnerWriteStatus.Queued, IssueId, (long?)run.Id), (write.Kind, write.Value, write.Status, write.IssueId, write.RuleRunId));
        Assert.Equal([(RuleActionKind.AddLabel, "Queued", (long?)write.Id), (RuleActionKind.MoveToColumn, "Done", null)],
            run.Steps.Select(s => (s.Kind, s.Status, s.OwnerWriteId)));
    }

    [Fact]
    public async Task Conditions_must_all_match()
    {
        await AddRuleAsync(RuleTrigger.IssueOpened, new RuleConditions { RepositoryIds = [RepoA], Author = AuthorKind.Person, Text = "offline" }, null,
            AddLabel("customer"));

        await IssueEventAsync("opened", p =>
        {
            p["issue"]!["body"] = "Offline since Monday";
            SetUser(p["issue"]!["user"]!, 29139614, "renovate[bot]", "Bot");
        }, number: 1);
        await IssueEventAsync("opened", p =>
        {
            p["issue"]!["body"] = "Offline since Monday";
            p["repository"]!["id"] = RepoB;
            p["repository"]!["name"] = "other";
            p["repository"]!["full_name"] = "owner/other";
        }, number: 2);
        await IssueEventAsync("opened", p => p["issue"]!["body"] = "Works fine", number: 3);
        Assert.Empty(await RunsAsync());

        await IssueEventAsync("opened", p => p["issue"]!["body"] = "Sensor went OFFLINE", number: 4);

        Assert.Equal([IssueIdOf(4)], (await RunsAsync()).Select(r => r.IssueId));
    }

    [Fact]
    public async Task Comment_rule_reads_the_comment_body_and_author()
    {
        var rule = await AddRuleAsync(RuleTrigger.CommentCreated, new RuleConditions { Author = AuthorKind.Person, Text = "refund" }, null, AddLabel("billing"));
        await PostAsync("issues-opened.json");

        await PostAsync("issue_comment-created.json", p => p["comment"]!["body"] = "No word about money");
        await PostAsync("issue_comment-created-by-owner.json", p =>
        {
            p["comment"]!["id"] = 2600000002;
            p["comment"]!["body"] = "A refund is on its way";
        });
        Assert.Empty(await RunsAsync());

        await PostAsync("issue_comment-created.json", p =>
        {
            p["comment"]!["id"] = 2600000003;
            p["comment"]!["body"] = "Can I get a Refund?";
        });

        var run = Assert.Single(await RunsAsync());
        Assert.Equal((rule.Id, "comment:2600000003", IssueId), (run.RuleId, run.EventKey, run.IssueId));
    }

    [Fact]
    public async Task Label_added_fires_once_per_new_label()
    {
        var rule = await AddRuleAsync(RuleTrigger.LabelAdded, null, null, MarkTriaged);
        await IssueEventAsync("opened", p => p["issue"]!["labels"] = Labels("Bug"));

        await IssueEventAsync("labeled", p =>
        {
            p["issue"]!["labels"] = Labels("bug");
            p["issue"]!["updated_at"] = "2026-12-20T09:10:00Z";
        });
        Assert.Empty(await RunsAsync());

        var delivery = Guid.NewGuid();
        void AddCustomer(JsonNode p)
        {
            p["issue"]!["labels"] = Labels("bug", "customer");
            p["issue"]!["updated_at"] = "2026-12-20T09:20:00Z";
        }
        await IssueEventAsync("labeled", AddCustomer, delivery: delivery);
        await IssueEventAsync("labeled", AddCustomer, delivery: delivery);

        var run = Assert.Single(await RunsAsync());
        var updatedAt = new DateTimeOffset(2026, 12, 20, 9, 20, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        Assert.Equal((rule.Id, $"label:{IssueId}:customer:{updatedAt}"), (run.RuleId, run.EventKey));

        // Labels stored without a new update time, as a bulk action stores them, give the same key again.
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IssueWriter>();
        var rules = scope.ServiceProvider.GetRequiredService<RuleEngine>();
        await writer.ReplaceLabelsAsync(IssueId, [new GhLabel("bug", "ededed")], Ct);
        await writer.ReplaceLabelsAsync(IssueId, [new GhLabel("bug", "ededed"), new GhLabel("Customer", "ededed")], Ct);
        await rules.FireAsync(Ct);
        Assert.Single(await RunsAsync());
    }

    /// <summary>
    /// With <paramref name="afterFailedRuleWrite"/>, a rule write of the same label failed in a way GitHub may still
    /// have taken, so it keeps its echo flag. The owner's own label is still no echo.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Owner_label_from_the_panel_fires_rules(bool afterFailedRuleWrite)
    {
        var rule = await AddRuleAsync(RuleTrigger.LabelAdded, null, "customer", MarkTriaged);
        await PostAsync("issues-opened.json");
        if (afterFailedRuleWrite)
        {
            await QueryAsync(db =>
            {
                db.OwnerWrites.Add(new OwnerWrite
                {
                    Kind = OwnerWriteKind.AddLabel, IssueId = IssueId, Value = "customer", Status = OwnerWriteStatus.Failed, Origin = OwnerWriteOrigin.Rule,
                    Code = GitHubErrors.Unavailable, EchoPending = true, CreatedAt = DateTimeOffset.UtcNow, NotBefore = DateTimeOffset.UtcNow,
                    FinishedAt = DateTimeOffset.UtcNow,
                });
                return db.SaveChangesAsync(Ct);
            });
        }
        var labeled = ListedIssue(1) with
        {
            Id = IssueId,
            Number = 42,
            Labels = [new GhLabel("bug", "d73a4a"), new GhLabel("customer", "ededed")],
            UpdatedAt = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero),
        };
        factory.GitHub.Map(HttpMethod.Post, "/repos/owner/garge-app/issues/42/labels", _ => FakeGitHub.Json(labeled.Labels));
        using var client = await factory.SignedInClientAsync();

        var answer = client.PutAsJsonAsync($"/api/issues/{IssueId}/labels", new { labels = labeled.Labels.Select(l => l.Name) }, Ct);
        // The runner's loop does not run in tests, so the test drains until the panel answers.
        while (!answer.IsCompleted)
        {
            await factory.DrainAsync();
            await Task.WhenAny(answer, Task.Delay(20, Ct));
        }

        Assert.Equal(HttpStatusCode.OK, (await answer).StatusCode);
        Assert.Equal([rule.Id], (await RunsAsync()).Select(r => r.RuleId));
        Assert.NotNull((await QueryAsync(db => db.InboxEntries.SingleAsync(Ct))).TriagedAt);
    }

    [Fact]
    public async Task Rule_write_waits_behind_a_write_github_asked_to_wait()
    {
        var waitUntil = DateTimeOffset.UtcNow.AddHours(1);
        await QueryAsync(db =>
        {
            db.OwnerWrites.Add(new OwnerWrite
            {
                Kind = OwnerWriteKind.AddLabel, IssueId = 1, Value = "x", Status = OwnerWriteStatus.Queued, Origin = OwnerWriteOrigin.Agent,
                Attempts = 1, CreatedAt = DateTimeOffset.UtcNow, NotBefore = waitUntil,
            });
            return db.SaveChangesAsync(Ct);
        });
        await AddRuleAsync(RuleTrigger.IssueOpened, null, null, AddLabel("customer"));

        await IssueEventAsync("opened");

        var write = await QueryAsync(db => db.OwnerWrites.SingleAsync(w => w.Origin == OwnerWriteOrigin.Rule, Ct));
        Assert.Equal(waitUntil, write.NotBefore, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Webhook_and_catch_up_for_the_same_issue_run_a_rule_once()
    {
        await AddRuleAsync(RuleTrigger.IssueOpened, null, null, MarkTriaged);
        var start = new DateTimeOffset(2026, 12, 20, 8, 30, 0, TimeSpan.Zero);
        factory.GitHub.Repos.Add(GargeApp);
        factory.GitHub.Issues[GargeApp.FullName] = [];
        factory.GitHub.InstallationTokenExpiresAt = start.AddDays(1);
        await CatchUpAtAsync(start);

        // The webhook first, then a catch-up that lists the issue.
        await IssueEventAsync("opened", number: 1);
        factory.GitHub.Issues[GargeApp.FullName] = [ListedIssue(1)];
        await CatchUpAtAsync(start.AddHours(1));

        // The catch-up first, then the webhook.
        factory.GitHub.Issues[GargeApp.FullName] = [ListedIssue(2)];
        await CatchUpAtAsync(start.AddHours(2));
        await IssueEventAsync("opened", number: 2);

        Assert.Equal([IssueIdOf(1), IssueIdOf(2)], (await RunsAsync()).Select(r => r.IssueId));

        // The webhook commits while the catch-up stores the same new issue, so the catch-up tries again.
        var rule = (await QueryAsync(db => db.Rules.Where(r => !r.IsBuiltIn).SingleAsync(Ct))).Id;
        Assert.True(await CatchUpRacingAsync(new IssueStoredMeanwhile(factory.ConnectionString, ListedIssue(3), rule), start.AddHours(3)));
        Assert.Equal([IssueIdOf(1), IssueIdOf(2), IssueIdOf(3)], (await RunsAsync()).Select(r => r.IssueId));
        Assert.Equal(start.AddHours(3), await QueryAsync(db => db.SyncStates.Where(s => s.RepositoryId == RepoA).Select(s => s.LastSyncedAt).SingleAsync(Ct)));

        // An issue stored meanwhile with its entry, by a webhook that ran no rule. What the failed try reported is gone with it.
        Assert.True(await CatchUpRacingAsync(new IssueStoredMeanwhile(factory.ConnectionString, ListedIssue(4), null, withEntry: true), start.AddHours(4)));
        Assert.Equal([IssueIdOf(1), IssueIdOf(2), IssueIdOf(3)], (await RunsAsync()).Select(r => r.IssueId));
    }

    /// <summary>Runs a catch-up that lists only the race's issue, on a host with the race in its database writes. True when the race fired.</summary>
    private async Task<bool> CatchUpRacingAsync(IssueStoredMeanwhile race, DateTimeOffset now)
    {
        factory.GitHub.Issues[GargeApp.FullName] = [race.Listed];
        await using var racing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(race))));
        factory.Clock.Now = now;
        await racing.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
        return race.Fired;
    }

    private async Task CatchUpAtAsync(DateTimeOffset now)
    {
        factory.Clock.Now = now;
        await factory.Services.GetRequiredService<CatchUpSync>().RunAsync(Ct);
    }

    /// <summary>Issue <paramref name="number"/> of garge-app as the issue listing gives it, the same as <see cref="IssueEventAsync"/> sends.</summary>
    private static GhIssue ListedIssue(int number, GhUser? user = null)
    {
        var created = new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero).AddHours(number - 1);
        return new GhIssue(IssueIdOf(number), number, "Sensor shows no humidity after update", "Since the last update the humidity reads blank.",
            "open", null, user ?? new GhUser(5005, "customer", "User"), [new GhLabel("bug", "d73a4a")], null, created, created, null,
            $"https://github.com/owner/garge-app/issues/{number}");
    }

    [Fact]
    public async Task First_sync_fires_nothing()
    {
        await AddRuleAsync(RuleTrigger.IssueOpened, null, null, AddLabel("customer"));
        await AddRuleAsync(RuleTrigger.CommentCreated, null, null, AddLabel("customer"));
        await AddRuleAsync(RuleTrigger.PullRequestMerged, null, null, AddLabel("shipped"));
        var now = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        factory.GitHub.Repos.Add(GargeApp);
        factory.GitHub.InstallationTokenExpiresAt = now.AddDays(1);
        var merged = now.AddMinutes(-30);
        var pull = new GhIssue(3100000003, 3, "Fix humidity", "Fixes #1", "closed", null, new GhUser(5005, "customer", "User"), [],
            new GhPullRequestRef(merged), merged, merged, merged, "https://github.com/owner/garge-app/pull/3");
        factory.GitHub.Issues[GargeApp.FullName] = [ListedIssue(1), ListedIssue(2), pull];
        factory.GitHub.Comments[GargeApp.FullName] =
            [new GhComment(2600000010, "https://api.github.com/repos/owner/garge-app/issues/1", new GhUser(5005, "customer", "User"), "Any news?", now.AddHours(-1), now.AddHours(-1))];

        await CatchUpAtAsync(now);

        Assert.Equal(3, await QueryAsync(db => db.Issues.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Empty(await RunsAsync());
        Assert.Empty(await WritesAsync());
    }

    [Fact]
    public async Task Pull_request_merged_rule_acts_on_linked_issues()
    {
        var rule = await AddRuleAsync(RuleTrigger.PullRequestMerged, new RuleConditions { Author = AuthorKind.Person }, null, AddLabel("shipped"));
        await IssueEventAsync("opened", number: 1);
        await IssueEventAsync("opened", number: 2);

        void Pull(JsonNode p, int number, string body, bool merged)
        {
            p["action"] = merged ? "closed" : "opened";
            p["number"] = number;
            p["pull_request"]!["id"] = 2900000000 + number;
            p["pull_request"]!["number"] = number;
            p["pull_request"]!["body"] = body;
            if (merged)
            {
                p["pull_request"]!["state"] = "closed";
                p["pull_request"]!["merged_at"] = "2026-12-20T11:00:00Z";
                p["pull_request"]!["closed_at"] = "2026-12-20T11:00:00Z";
                p["pull_request"]!["updated_at"] = "2026-12-20T11:00:00Z";
            }
        }
        await PostAsync("pull_request-opened.json", p => Pull(p, 43, "Fixes #1, fixes #2", merged: false));
        Assert.Empty(await RunsAsync());

        await PostAsync("pull_request-opened.json", p => Pull(p, 43, "Fixes #1, fixes #2", merged: true));
        await PostAsync("pull_request-opened.json", p => Pull(p, 44, "No issue for this one", merged: true));

        // The built-in close rule also closes both issues, which CloseRuleTests covers.
        var runs = (await RunsAsync()).Where(r => r.RuleId != Rule.CloseRuleId).ToList();
        Assert.Equal([$"pr-merged:{RepoA}:43:1", $"pr-merged:{RepoA}:43:2", $"pr-merged:{RepoA}:44"], runs.Select(r => r.EventKey));
        Assert.All(runs, r => Assert.Equal(rule.Id, r.RuleId));
        Assert.Equal([IssueIdOf(1), IssueIdOf(2)], runs.Take(2).Select(r => r.IssueId));
        Assert.Equal((44, 0), (runs[2].Number, runs[2].Steps.Count));
        var writes = (await WritesAsync()).Where(w => w.Kind == OwnerWriteKind.AddLabel);
        Assert.Equal([(IssueIdOf(1), "shipped"), (IssueIdOf(2), "shipped")], writes.Select(w => (w.IssueId, w.Value)));
    }

    private Task<int> AddLabelWriteAsync(OwnerWriteOrigin origin, OwnerWriteStatus status, bool echoPending, DateTimeOffset? finishedAt) =>
        QueryAsync(db =>
        {
            db.OwnerWrites.Add(new OwnerWrite
            {
                Kind = OwnerWriteKind.AddLabel, IssueId = IssueId, Value = "customer", Status = status, Origin = origin,
                Code = status == OwnerWriteStatus.Failed ? GitHubErrors.Unavailable : null, EchoPending = echoPending,
                CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-2), NotBefore = DateTimeOffset.UtcNow.AddMinutes(-2), FinishedAt = finishedAt,
            });
            return db.SaveChangesAsync(Ct);
        });

    private Task<HttpResponseMessage> LabelEventAsync(string action, string updatedAt, params string[] labels) =>
        IssueEventAsync(action, p =>
        {
            p["issue"]!["labels"] = Labels(labels);
            p["issue"]!["updated_at"] = updatedAt;
        });

    private Task<bool> EchoPendingAsync(OwnerWriteOrigin origin) =>
        QueryAsync(db => db.OwnerWrites.Where(w => w.Origin == origin).Select(w => w.EchoPending).SingleAsync(Ct));

    /// <summary>
    /// A rule write of the label failed in a way GitHub may still have taken, so it keeps its echo flag. An agent then
    /// adds the same label, and its webhook comes while the agent's write runs or after it failed the same way.
    /// </summary>
    [Theory]
    [InlineData(OwnerWriteOrigin.Agent, OwnerWriteStatus.Running)]
    [InlineData(OwnerWriteOrigin.Agent, OwnerWriteStatus.Failed)]
    [InlineData(OwnerWriteOrigin.Panel, OwnerWriteStatus.Running)]
    [InlineData(OwnerWriteOrigin.Panel, OwnerWriteStatus.Failed)]
    public async Task Agent_or_panel_label_webhook_is_no_echo_of_a_failed_rule_write(OwnerWriteOrigin origin, OwnerWriteStatus status)
    {
        var rule = await AddRuleAsync(RuleTrigger.LabelAdded, null, "customer", MarkTriaged);
        await IssueEventAsync("opened", p => p["issue"]!["labels"] = Labels());
        await AddLabelWriteAsync(OwnerWriteOrigin.Rule, OwnerWriteStatus.Failed, true, DateTimeOffset.UtcNow.AddMinutes(-2));
        await AddLabelWriteAsync(origin, status, true, status == OwnerWriteStatus.Failed ? DateTimeOffset.UtcNow : null);

        await LabelEventAsync("labeled", "2026-12-20T09:11:00Z", "customer");

        Assert.Equal([rule.Id], (await RunsAsync()).Select(r => r.RuleId));
        Assert.True(await EchoPendingAsync(OwnerWriteOrigin.Rule));
        Assert.False(await EchoPendingAsync(origin));
    }

    [Fact]
    public async Task Queued_panel_label_is_sent_as_the_owner_fires_rules_once_and_its_webhook_changes_nothing()
    {
        var rule = await AddRuleAsync(RuleTrigger.LabelAdded, null, "customer", MarkTriaged);
        await IssueEventAsync("opened", p => p["issue"]!["labels"] = Labels());
        await AddLabelWriteAsync(OwnerWriteOrigin.Panel, OwnerWriteStatus.Queued, false, null);
        // The sign-in stores the owner's GitHub token for the runner.
        using var signedIn = await factory.SignedInClientAsync();
        factory.GitHub.Map(HttpMethod.Post, "/repos/owner/garge-app/issues/42/labels", _ => FakeGitHub.Json(new[] { new GhLabel("customer", "ededed") }));

        await factory.DrainAsync();
        await LabelEventAsync("labeled", "2026-12-20T09:11:00Z", "customer");

        var sent = Assert.Single(factory.GitHub.Requests, r => r.Method == HttpMethod.Post && r.Path == "/repos/owner/garge-app/issues/42/labels");
        Assert.Equal("Bearer gho_fake_access", sent.Authorization);
        var write = await QueryAsync(db => db.OwnerWrites.SingleAsync(w => w.Origin == OwnerWriteOrigin.Panel, Ct));
        Assert.Equal((OwnerWriteStatus.Done, false), (write.Status, write.EchoPending));
        Assert.Equal([rule.Id], (await RunsAsync()).Select(r => r.RuleId));
    }

    [Fact]
    public async Task Rule_echo_next_to_an_unchanged_agent_write_is_still_an_echo()
    {
        var rule = await AddRuleAsync(RuleTrigger.LabelAdded, null, "customer", MarkTriaged);
        await IssueEventAsync("opened", p => p["issue"]!["labels"] = Labels());
        await AddLabelWriteAsync(OwnerWriteOrigin.Agent, OwnerWriteStatus.Unchanged, false, DateTimeOffset.UtcNow);
        await AddLabelWriteAsync(OwnerWriteOrigin.Rule, OwnerWriteStatus.Running, true, null);

        await LabelEventAsync("labeled", "2026-12-20T09:11:00Z", "customer");

        Assert.Empty(await RunsAsync());
        Assert.False(await EchoPendingAsync(OwnerWriteOrigin.Rule));
    }

    [Fact]
    public async Task Agent_write_claims_one_of_two_identical_label_events()
    {
        var rule = await AddRuleAsync(RuleTrigger.LabelAdded, null, "customer", MarkTriaged);
        await IssueEventAsync("opened", p => p["issue"]!["labels"] = Labels());
        await AddLabelWriteAsync(OwnerWriteOrigin.Rule, OwnerWriteStatus.Failed, true, DateTimeOffset.UtcNow.AddMinutes(-2));
        await AddLabelWriteAsync(OwnerWriteOrigin.Agent, OwnerWriteStatus.Running, true, null);

        await LabelEventAsync("labeled", "2026-12-20T09:11:00Z", "customer");
        await LabelEventAsync("unlabeled", "2026-12-20T09:12:00Z");
        await LabelEventAsync("labeled", "2026-12-20T09:13:00Z", "customer");

        Assert.Equal([rule.Id], (await RunsAsync()).Select(r => r.RuleId));
        Assert.False(await EchoPendingAsync(OwnerWriteOrigin.Agent));
        Assert.False(await EchoPendingAsync(OwnerWriteOrigin.Rule));
    }

    [Fact]
    public async Task Echoed_rule_label_does_not_fire_rules()
    {
        var ruleA = await AddRuleAsync(RuleTrigger.LabelAdded, null, "triage", AddLabel("customer"));
        var ruleB = await AddRuleAsync(RuleTrigger.LabelAdded, null, " Customer ", AddLabel("bug"));
        await IssueEventAsync("opened", p => p["issue"]!["labels"] = Labels());
        await IssueEventAsync("labeled", p =>
        {
            p["issue"]!["labels"] = Labels("triage");
            p["issue"]!["updated_at"] = "2026-12-20T09:10:00Z";
        });
        var write = Assert.Single(await WritesAsync());
        await QueryAsync(db => db.OwnerWrites.ExecuteUpdateAsync(s => s
            .SetProperty(w => w.Status, OwnerWriteStatus.Running)
            .SetProperty(w => w.EchoPending, true), Ct));

        await IssueEventAsync("labeled", p =>
        {
            p["issue"]!["labels"] = Labels("triage", "customer");
            p["issue"]!["updated_at"] = "2026-12-20T09:11:00Z";
        });

        Assert.Equal([ruleA.Id], (await RunsAsync()).Select(r => r.RuleId));
        Assert.DoesNotContain(ruleB.Id, (await RunsAsync()).Select(r => r.RuleId));
        Assert.False((await WritesAsync()).Single(w => w.Id == write.Id).EchoPending);
    }

    [Fact]
    public async Task Echoed_rule_comment_does_not_fire_rules()
    {
        var reply = await QueryAsync(async db =>
        {
            var saved = new SavedReply { Title = "Thanks", Body = "Thanks for the report.\nI am on it.", UpdatedAt = DateTimeOffset.UtcNow };
            db.SavedReplies.Add(saved);
            await db.SaveChangesAsync(Ct);
            return saved;
        });
        await AddRuleAsync(RuleTrigger.CommentCreated, new RuleConditions { Author = AuthorKind.Owner }, null,
            new RuleAction { Kind = RuleActionKind.PostSavedReply, SavedReplyId = reply.Id });
        await PostAsync("issues-opened.json");
        await PostAsync("issue_comment-created-by-owner.json");
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteKind.Comment, reply.Body), (write.Kind, write.Value));
        await QueryAsync(db => db.OwnerWrites.ExecuteUpdateAsync(s => s
            .SetProperty(w => w.Status, OwnerWriteStatus.Running)
            .SetProperty(w => w.EchoPending, true), Ct));

        await PostAsync("issue_comment-created-by-owner.json", p =>
        {
            p["comment"]!["id"] = 2600000002;
            p["comment"]!["body"] = "Thanks for the report.\r\nI am on it.\r\n";
        });

        Assert.Single(await RunsAsync());
        Assert.Single(await WritesAsync());
        Assert.False((await WritesAsync()).Single().EchoPending);
    }

    [Fact]
    public async Task Mark_triaged_triages_the_new_entry()
    {
        await AddRuleAsync(RuleTrigger.CommentCreated, new RuleConditions { Text = "thanks" }, null, MarkTriaged);
        await PostAsync("issues-opened.json");

        await PostAsync("issue_comment-created.json", p => p["comment"]!["body"] = "Thanks, it works now");

        var entries = await QueryAsync(db => db.InboxEntries.OrderBy(e => e.Id).ToListAsync(Ct));
        Assert.Equal([(InboxKind.IssueOpened, false), (InboxKind.CommentCreated, true)], entries.Select(e => (e.Kind, e.TriagedAt is not null)));
        Assert.Equal("Done", Assert.Single(Assert.Single(await RunsAsync()).Steps).Status);
    }

    /// <summary>
    /// Commits the issue from another connection right before the catch-up inserts it. With a rule, its inbox entry
    /// and rule run come along, as an <c>issues opened</c> delivery handled at the same moment would store them.
    /// Without, it is the issue alone, as an <c>issues labeled</c> delivery would store it.
    /// </summary>
    private sealed class IssueStoredMeanwhile(string connectionString, GhIssue issue, long? ruleId, bool withEntry = false) : SaveChangesInterceptor
    {
        public GhIssue Listed => issue;

        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var insertsIssue = eventData.Context!.ChangeTracker.Entries<Issue>()
                .Any(e => e.State == EntityState.Added && e.Entity.Id == issue.Id);
            if (insertsIssue && !Fired)
            {
                Fired = true;
                var user = issue.User!;
                await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
                other.Issues.Add(new Issue
                {
                    Id = issue.Id,
                    RepositoryId = RepoA,
                    Number = issue.Number,
                    Title = issue.Title,
                    AuthorId = user.Id,
                    AuthorLogin = user.Login,
                    CreatedAt = issue.CreatedAt,
                    UpdatedAt = issue.UpdatedAt,
                    HtmlUrl = issue.HtmlUrl,
                    LastOtherActivityAt = issue.CreatedAt,
                });
                if (ruleId is not null || withEntry)
                {
                    other.InboxEntries.Add(new InboxEntry
                    {
                        IssueId = issue.Id,
                        Kind = InboxKind.IssueOpened,
                        ActorId = user.Id,
                        ActorLogin = user.Login,
                        OccurredAt = issue.CreatedAt,
                        TriagedAt = issue.CreatedAt,
                    });
                }
                if (ruleId is { } rule)
                {
                    other.RuleRuns.Add(new RuleRun
                    {
                        RuleId = rule,
                        EventKey = $"issue-opened:{issue.Id}",
                        IssueId = issue.Id,
                        RepoName = "garge-app",
                        Number = issue.Number,
                        FiredAt = issue.CreatedAt,
                    });
                }
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }
}
