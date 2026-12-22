using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TumoIssues.Api.Features.Mcp;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Mcp;

public sealed class AgentWritesTests(ApiFactory factory, PostgresFixture postgres) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string RepoPath = "/repos/owner/repo-m/issues";
    private const string OwnerAuthorization = "Bearer gho_fake_access";
    private static readonly HttpMethod Patch = new("PATCH");
    private static readonly Repository Repo = ReadSeed.Repo(840001, "repo-m");
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly GhUser Owner = new(FakeGitHub.Owner.Id, FakeGitHub.Owner.Login, "User");
    private const long NextId = 2;
    private const long DoneId = 4;

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        factory.GitHub.Reset();
        factory.Clock.Now = null;
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"RuleRuns\", \"OwnerWrites\" CASCADE; "
            + "DELETE FROM \"Rules\" WHERE NOT \"IsBuiltIn\"",
            Ct));
        if (!await _seed.WithDbAsync(db => db.UserTokens.AnyAsync(t => t.LoginProvider == "GitHub", Ct)))
        {
            using var client = factory.CreateClient();
            var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task SeedAsync(params Issue[] issues)
    {
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.AddRange(issues);
        });
        factory.GitHub.Issues[Repo.FullName] = [.. issues.Select(i => GitHubIssue(i, i.State == IssueState.Closed ? "closed" : "open"))];
    }

    private static GhIssue GitHubIssue(Issue issue, string state) => new(
        issue.Id, issue.Number, issue.Title, issue.Body, state, state == "closed" ? "completed" : null,
        new GhUser(issue.AuthorId, issue.AuthorLogin, "User"), [.. issue.Labels.Select(l => new GhLabel(l.Name, l.Color))], null,
        issue.CreatedAt, T0, state == "closed" ? T0 : null, issue.HtmlUrl);

    private static AgentWrites Writes(IServiceProvider services, TimeSpan? wait) => new(
        services.GetRequiredService<AppDbContext>(),
        services.GetRequiredService<IOwnerWriteSignal>(),
        services.GetRequiredService<OwnerWriteWaiter>(),
        Options.Create(new McpToolOptions { WriteWait = wait ?? TimeSpan.FromSeconds(10) }),
        services.GetRequiredService<TimeProvider>());

    /// <summary>Queues as a tool would and drains, as the runner's loop does not run in tests, until the tool answers.</summary>
    private async Task<AgentWriteResult> QueueAsync(OwnerWriteKind kind, long issueId, string? value, TimeSpan? wait = null)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var answer = Writes(scope.ServiceProvider, wait).QueueAsync(kind, issueId, value, Ct);
        while (!answer.IsCompleted)
        {
            await factory.DrainAsync();
            await Task.WhenAny(answer, Task.Delay(20, Ct));
        }
        return await answer;
    }

    private async Task<AgentWriteResult?> GetAsync(long writeId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await Writes(scope.ServiceProvider, null).GetAsync(writeId, Ct);
    }

    /// <summary>Posts an <c>issues</c> webhook for the issue, as GitHub sends it, with the given labels.</summary>
    private async Task IssueWebhookAsync(Issue issue, string action, DateTimeOffset updatedAt, params string[] labels)
    {
        var payload = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Webhooks", "Payloads", "issues-opened.json")))!;
        payload["action"] = action;
        payload["repository"]!["id"] = Repo.Id;
        payload["repository"]!["name"] = Repo.Name;
        payload["repository"]!["full_name"] = Repo.FullName;
        payload["issue"]!["id"] = issue.Id;
        payload["issue"]!["number"] = issue.Number;
        payload["issue"]!["labels"] = new JsonArray([.. labels.Select(l => (JsonNode)new JsonObject { ["name"] = l, ["color"] = "ededed" })]);
        payload["issue"]!["updated_at"] = updatedAt.ToString("O");
        var body = payload.ToJsonString();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/github/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-GitHub-Event", "issues");
        request.Headers.Add("X-GitHub-Delivery", Guid.NewGuid().ToString());
        request.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(ApiFactory.WebhookSecret), Encoding.UTF8.GetBytes(body))));
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request, Ct)).StatusCode);
    }

    private List<RecordedRequest> RepoRequests() =>
        [.. factory.GitHub.Requests.Where(r => r.Path.StartsWith("/repos/", StringComparison.Ordinal))];

    private Task<List<OwnerWrite>> RowsAsync() =>
        _seed.WithDbAsync(db => db.OwnerWrites.AsNoTracking().OrderBy(w => w.Id).ToListAsync(Ct));

    [Fact]
    public async Task Agent_write_answers_done_when_the_runner_finishes_in_time()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);

        var result = await QueueAsync(OwnerWriteKind.AddLabel, issue.Id, "bug");

        Assert.Equal(("done", (string?)null), (result.Status, result.Code));
        var sent = Assert.Single(RepoRequests());
        Assert.Equal(($"{RepoPath}/1/labels", OwnerAuthorization), (sent.Path, sent.Authorization));
        var row = Assert.Single(await RowsAsync());
        Assert.Equal((result.WriteId, OwnerWriteOrigin.Agent), (row.Id, row.Origin));
    }

    [Fact]
    public async Task Agent_write_answers_queued_when_the_runner_is_slow()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);

        var result = await QueueAsync(OwnerWriteKind.AddLabel, issue.Id, "bug", TimeSpan.Zero);

        Assert.Equal("queued", result.Status);
        await factory.DrainAsync();
        Assert.Equal("done", (await GetAsync(result.WriteId))!.Status);
    }

    [Fact]
    public async Task Agent_write_without_a_token_waits_for_sign_in()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AspNetUserTokens\" WHERE \"LoginProvider\" = 'GitHub'", Ct));

        var result = await QueueAsync(OwnerWriteKind.AddLabel, issue.Id, "bug");

        Assert.Equal("waitingForSignIn", result.Status);
        Assert.Empty(RepoRequests());

        await McpTestClient.ConnectAsync(factory, "content:read content:write");
        await factory.Runner.TickAsync(Ct);

        Assert.Equal("done", (await GetAsync(result.WriteId))!.Status);
        Assert.Equal(OwnerAuthorization, Assert.Single(RepoRequests()).Authorization);
    }

    [Fact]
    public async Task Repeated_agent_comment_returns_the_first_write()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);
        var nextCommentId = 9100L;
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/comments", r => FakeGitHub.Json(
            new GhComment(Interlocked.Increment(ref nextCommentId), $"https://api.github.test{RepoPath}/1", Owner, "Thanks", T0, T0),
            HttpStatusCode.Created));
        var now = DateTimeOffset.UtcNow;
        factory.Clock.Now = now;

        var first = await QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks\r\n");
        var again = await QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks");

        Assert.Equal((first.WriteId, "done"), (again.WriteId, again.Status));
        Assert.Single(await RowsAsync());
        Assert.Single(RepoRequests());

        factory.Clock.Now = now.AddMinutes(11);
        var later = await QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks");

        Assert.NotEqual(first.WriteId, later.WriteId);
        Assert.Equal(2, RepoRequests().Count);
    }

    [Fact]
    public async Task Repeated_agent_comment_still_waiting_for_sign_in_returns_the_first_write_after_the_window()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AspNetUserTokens\" WHERE \"LoginProvider\" = 'GitHub'", Ct));
        var now = DateTimeOffset.UtcNow;
        factory.Clock.Now = now;

        var first = await QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks");
        factory.Clock.Now = now.AddMinutes(11);
        var again = await QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks");

        Assert.Equal((first.WriteId, "waitingForSignIn"), (again.WriteId, again.Status));
        Assert.Single(await RowsAsync());
    }

    [Fact]
    public async Task Repeated_agent_comment_after_a_failure_that_may_have_posted_returns_that_failure()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);
        var failed = new OwnerWrite
        {
            Kind = OwnerWriteKind.Comment,
            IssueId = issue.Id,
            Value = "Thanks",
            Origin = OwnerWriteOrigin.Agent,
            Status = OwnerWriteStatus.Failed,
            Code = GitHubErrors.Unavailable,
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            NotBefore = DateTimeOffset.UtcNow.AddMinutes(-1),
            FinishedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        };
        await _seed.SaveAsync(db => db.OwnerWrites.Add(failed));

        var again = await QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks");

        Assert.Equal(new AgentWriteResult(failed.Id, "failed", GitHubErrors.Unavailable), again);
        Assert.Single(await RowsAsync());
        Assert.Empty(RepoRequests());
    }

    [Fact]
    public async Task Reopen_is_unchanged_on_an_open_issue_and_reopens_a_closed_one()
    {
        var open = ReadSeed.Issue(Repo, 1);
        var closed = ReadSeed.Issue(Repo, 2, edit: i => i.State = IssueState.Closed);
        await SeedAsync(open, closed);
        await _seed.SaveAsync(db => db.PlanItems.Add(
            new PlanItem { IssueId = closed.Id, ColumnId = DoneId, PreviousColumnId = NextId, Rank = "m" }));
        factory.GitHub.Map(Patch, $"{RepoPath}/2", _ => FakeGitHub.Json(GitHubIssue(closed, "open")));

        var unchanged = await QueueAsync(OwnerWriteKind.Reopen, open.Id, null);
        var reopened = await QueueAsync(OwnerWriteKind.Reopen, closed.Id, null);

        Assert.Equal(("unchanged", "done"), (unchanged.Status, reopened.Status));
        Assert.Equal([(Patch, $"{RepoPath}/2")], RepoRequests().Select(r => (r.Method, r.Path)));
        var stored = await _seed.WithDbAsync(async db => (
            (await db.Issues.SingleAsync(i => i.Id == closed.Id, Ct)).State,
            await db.PlanItems.SingleAsync(p => p.IssueId == closed.Id, Ct)));
        Assert.Equal((IssueState.Open, NextId, (long?)null), (stored.State, stored.Item2.ColumnId, stored.Item2.PreviousColumnId));
    }

    [Fact]
    public async Task Agent_label_fires_rules_like_the_owners_own_writes()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);
        await _seed.SaveAsync(db => db.Rules.Add(new Rule
        {
            Name = "Customer issues",
            Enabled = true,
            Trigger = RuleTrigger.LabelAdded,
            TriggerLabel = "customer",
            Conditions = new RuleConditions(),
            Actions = [new RuleAction { Kind = RuleActionKind.MarkTriaged }],
        }));

        Assert.Equal("done", (await QueueAsync(OwnerWriteKind.AddLabel, issue.Id, "customer")).Status);
        Assert.Single(await _seed.WithDbAsync(db => db.RuleRuns.AsNoTracking().ToListAsync(Ct)));

        // GitHub's echo of the same label comes later with a newer update time and runs the rule no second time.
        await IssueWebhookAsync(issue, "labeled", T0.AddMinutes(1), "customer");

        Assert.Equal(T0.AddMinutes(1), await _seed.WithDbAsync(db => db.Issues.Where(i => i.Id == issue.Id).Select(i => i.UpdatedAt).SingleAsync(Ct)));
        Assert.Single(await _seed.WithDbAsync(db => db.RuleRuns.AsNoTracking().ToListAsync(Ct)));
    }

    /// <summary>
    /// A rule write that failed in a way GitHub may still have taken keeps its echo flag. The agent's identical change
    /// is the agent's own, so it fires rules and leaves the flag for the rule write's own echo.
    /// </summary>
    [Theory]
    [InlineData(OwnerWriteKind.AddLabel)]
    [InlineData(OwnerWriteKind.Comment)]
    public async Task Agent_change_like_a_failed_rule_write_still_fires_rules(OwnerWriteKind kind)
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/comments", _ => FakeGitHub.Json(
            new GhComment(9200, $"https://api.github.test{RepoPath}/1", Owner, "Thanks", T0, T0), HttpStatusCode.Created));
        var value = kind == OwnerWriteKind.AddLabel ? "customer" : "Thanks";
        await _seed.SaveAsync(db =>
        {
            db.Rules.Add(new Rule
            {
                Name = "Triage",
                Enabled = true,
                Trigger = kind == OwnerWriteKind.AddLabel ? RuleTrigger.LabelAdded : RuleTrigger.CommentCreated,
                TriggerLabel = kind == OwnerWriteKind.AddLabel ? "customer" : null,
                Conditions = new RuleConditions(),
                Actions = [new RuleAction { Kind = RuleActionKind.MarkTriaged }],
            });
            db.OwnerWrites.Add(new OwnerWrite
            {
                Kind = kind, IssueId = issue.Id, Value = value, Status = OwnerWriteStatus.Failed, Origin = OwnerWriteOrigin.Rule,
                Code = GitHubErrors.Unavailable, EchoPending = true, CreatedAt = DateTimeOffset.UtcNow, NotBefore = DateTimeOffset.UtcNow,
                FinishedAt = DateTimeOffset.UtcNow,
            });
        });

        Assert.Equal("done", (await QueueAsync(kind, issue.Id, value)).Status);

        Assert.Single(await _seed.WithDbAsync(db => db.RuleRuns.AsNoTracking().ToListAsync(Ct)));
        Assert.True((await RowsAsync()).Single(w => w.Origin == OwnerWriteOrigin.Rule).EchoPending);
    }

    [Fact]
    public async Task Parallel_identical_agent_comments_make_one_write()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await SeedAsync(issue);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await Writes(scope.ServiceProvider, TimeSpan.Zero).QueueAsync(OwnerWriteKind.Comment, issue.Id, "Thanks", Ct);
        }, Ct)));

        var row = Assert.Single(await RowsAsync());
        Assert.All(answers, a => Assert.Equal(row.Id, a.WriteId));
    }

    [Fact]
    public async Task Existing_rows_get_their_origin()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("McpAuthorization", Ct);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "BulkRuns" ("Id", "Action", "Label", "Total", "CreatedAt") VALUES (1, 'close', NULL, 1, now());
            INSERT INTO "OwnerWrites" ("Id", "Kind", "IssueId", "Status", "BulkRunId", "RuleRunId", "Position", "Attempts", "EchoPending",
                "CreatedAt", "NotBefore")
            VALUES (1, 'Close', 1, 'Done', 1, NULL, 0, 0, false, now(), now()),
                (2, 'AddLabel', 1, 'Waiting', NULL, 7, 0, 0, false, now(), now());
            """,
            Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var origins = await db.OwnerWrites.AsNoTracking().OrderBy(w => w.Id).Select(w => w.Origin).ToListAsync(Ct);
        Assert.Equal([OwnerWriteOrigin.Bulk, OwnerWriteOrigin.Rule], origins);
    }
}
