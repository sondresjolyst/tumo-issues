using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class IssueActionTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string IssuePath = "/repos/owner/repo-a/issues/1";
    private static readonly HttpMethod Patch = new("PATCH");
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository Repo = ReadSeed.Repo(820001, "repo-a");
    private static readonly GhUser Owner = new(FakeGitHub.Owner.Id, FakeGitHub.Owner.Login, "User");

    private const long InboxId = 1;
    private const long NextId = 2;
    private const long DoingId = 3;
    private const long DoneId = 4;
    private static readonly string Rank = RankKeys.Sequence(1)[0];

    private static readonly string[] BugLabels = ["bug"];
    private static readonly string[] BugAndQuestion = ["BUG", "question"];
    private static readonly string[] AAndB = ["a", "b"];
    private static readonly string[] QuestionNames = ["question"];
    private static readonly string[] WontfixNames = ["wontfix"];

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _seed.ResetAsync();
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"OwnerWrites\" CASCADE", Ct));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Issue SeedIssue(Action<Issue>? edit = null) => ReadSeed.Issue(Repo, 1, edit: edit);

    private Task SeedAsync(Issue issue, PlanItem? plan = null) => _seed.SaveAsync(db =>
    {
        db.Repositories.Add(Repo);
        db.Issues.Add(issue);
        if (plan is not null)
            db.PlanItems.Add(plan);
    });

    private static GhIssue GitHubIssue(Issue issue, string state, string? reason, DateTimeOffset updated, params string[] labels) => new(
        issue.Id, issue.Number, issue.Title, issue.Body, state, reason, new GhUser(issue.AuthorId, issue.AuthorLogin, "User"),
        [.. labels.Select(l => new GhLabel(l, "ededed"))], null, issue.CreatedAt, updated,
        state == "closed" ? updated : null, issue.HtmlUrl);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object body)
    {
        using var client = await factory.SignedInClientAsync();
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        return await client.SendAsync(request, Ct);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(ReadSeed.Json, Ct))!;

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    private RecordedRequest Recorded(HttpMethod method, string path) =>
        Assert.Single(factory.GitHub.Requests, r => r.Method == method && r.Path == path);

    private static long[] MissingIds(long pull, long removed) => [pull, removed, 424242L];

    private bool CalledRepoRoutes() => factory.GitHub.Requests.Any(r => r.Path.StartsWith("/repos/", StringComparison.Ordinal));

    /// <summary>A host on the same database whose panel changes wait only a moment for the runner.</summary>
    private WebApplicationFactory<Program> ShortWait(Action<IServiceCollection>? services = null) => factory.WithWebHostBuilder(b =>
    {
        b.UseSetting("IssueActions:WriteWait", "00:00:01");
        if (services is not null)
            b.ConfigureServices(services);
    });

    private async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> host)
    {
        using var signedIn = await factory.SignedInClientAsync();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;
        return client;
    }

    /// <summary>Sends as the panel does and drains, as the runner's loop does not run in tests, until the panel answers.</summary>
    private async Task<HttpResponseMessage> ActAsync(HttpMethod method, string url, object body, WebApplicationFactory<Program>? host = null)
    {
        host ??= factory;
        using var client = await ClientAsync(host);
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        var answer = client.SendAsync(request, Ct);
        var runner = host.Services.GetRequiredService<OwnerWriteRunner>();
        while (!answer.IsCompleted)
        {
            await runner.DrainAsync(Ct);
            await Task.WhenAny(answer, Task.Delay(20, Ct));
        }
        return await answer;
    }

    private static async Task<string?> StatusOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("status").GetString();

    private Task<List<OwnerWrite>> WritesAsync() =>
        _seed.WithDbAsync(db => db.OwnerWrites.AsNoTracking().OrderBy(w => w.Id).ToListAsync(Ct));

    private void MapComment(long id, string body) =>
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(
            new GhComment(id, $"https://api.github.test{IssuePath}", Owner, body, T0, T0), HttpStatusCode.Created));

    private int CommentPosts() => factory.GitHub.Requests.Count(r => r.Method == HttpMethod.Post && r.Path == $"{IssuePath}/comments");

    [Fact]
    public async Task Comment_goes_through_the_runner_with_the_owner_token_and_answers_with_the_stored_issue()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it." });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var comment = Assert.Single((await ReadAsync<IssueDetailDto>(response)).Comments);
        Assert.Equal((9001L, "owner", "On it."), (comment.Id, comment.AuthorLogin, comment.Body));
        var sent = Recorded(HttpMethod.Post, $"{IssuePath}/comments");
        Assert.Equal("Bearer gho_fake_access", sent.Authorization);
        Assert.Equal("On it.", JsonElement.Parse(sent.Body).GetProperty("body").GetString());
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteOrigin.Panel, OwnerWriteKind.Comment, OwnerWriteStatus.Done), (write.Origin, write.Kind, write.Status));
        var stored = await _seed.WithDbAsync(async db => (
            await db.Comments.SingleAsync(c => c.Id == 9001, Ct),
            (await db.Issues.SingleAsync(i => i.Id == issue.Id, Ct)).LastOwnerReplyAt));
        Assert.Equal("On it.", stored.Item1.Body);
        Assert.Equal(T0, stored.Item2);
    }

    [Fact]
    public async Task Comment_sent_again_is_posted_once()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");

        var first = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it." });
        var again = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it.\r\n" });

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, again.StatusCode));
        var answer = await ReadAsync<SentDto>(again);
        Assert.Equal("alreadyPosted", answer.Status);
        Assert.Equal(9001L, Assert.Single(answer.Issue!.Comments).Id);
        Assert.Equal(1, CommentPosts());
        Assert.Single(await WritesAsync());
    }

    [Fact]
    public async Task Comment_waits_while_another_instance_sends_and_goes_out_once_after()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");
        await using var host = ShortWait();
        using var client = await ClientAsync(host);
        await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);
        await using var check = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);
        await other.Database.OpenConnectionAsync(Ct);
        await other.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({SenderLock.Key})", Ct);

        Task drain;
        try
        {
            drain = host.Services.GetRequiredService<OwnerWriteRunner>().DrainAsync(Ct);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await check.Database
                       .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {SenderLock.Key} AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")
                       .SingleAsync(Ct) != 1)
            {
                Assert.True(DateTime.UtcNow < deadline, "The runner never waited for the sender lock.");
                await Task.Delay(20, Ct);
            }

            var response = await client.PostAsJsonAsync($"/api/issues/{issue.Id}/comments", new { body = "On it." }, Ct);

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.Equal("queued", await StatusOfAsync(response));
            Assert.Equal(0, CommentPosts());
        }
        finally
        {
            await other.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({SenderLock.Key})", CancellationToken.None);
        }

        await drain.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(1, CommentPosts());
        Assert.Equal(OwnerWriteStatus.Done, Assert.Single(await WritesAsync()).Status);
    }

    [Fact]
    public async Task Answer_comes_when_another_instance_sends_the_write()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");
        var wait = TimeSpan.FromMinutes(1);
        await using var panel = factory.WithWebHostBuilder(b => b.UseSetting("IssueActions:WriteWait", wait.ToString()));
        using var client = await ClientAsync(panel);
        var started = DateTime.UtcNow;

        var answer = client.PostAsJsonAsync($"/api/issues/{issue.Id}/comments", new { body = "On it." }, Ct);
        while (!answer.IsCompleted)
        {
            await factory.DrainAsync();
            await Task.WhenAny(answer, Task.Delay(20, Ct));
        }

        Assert.Equal(HttpStatusCode.OK, (await answer).StatusCode);
        Assert.True(DateTime.UtcNow - started < wait / 2, "The panel waited for its own runner instead of reading the row again.");
        Assert.Equal(1, CommentPosts());
    }

    private static async Task WaitForSenderLocksAsync(AppDbContext check, int granted, int waiting)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            var locks = await check.Database
                .SqlQuery<bool>($"SELECT granted AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {SenderLock.Key} AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")
                .ToListAsync(Ct);
            if (locks.Count(l => l) == granted && locks.Count(l => !l) == waiting)
                return;
            Assert.True(DateTime.UtcNow < deadline, $"The sender lock never reached {granted} held and {waiting} waiting.");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task Comment_wakes_the_runner_loop_and_answers_before_its_next_tick()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");
        await using var check = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);
        await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);
        await other.Database.OpenConnectionAsync(Ct);
        await other.Database.ExecuteSqlAsync($"SELECT pg_advisory_lock({SenderLock.Key})", Ct);
        await using var host = factory.WithWebHostBuilder(b => b
            .UseSetting("IssueActions:WriteWait", "00:00:30")
            .ConfigureServices(s => s.AddHostedService<OwnerWriteService>()));
        using var client = await ClientAsync(host);
        // The loop's first drain waits for the lock, and once it let go the loop waits for a wake or its one minute tick.
        await WaitForSenderLocksAsync(check, granted: 1, waiting: 1);
        await other.Database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({SenderLock.Key})", Ct);
        await WaitForSenderLocksAsync(check, granted: 0, waiting: 0);

        var response = await client.PostAsJsonAsync($"/api/issues/{issue.Id}/comments", new { body = "On it." }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, CommentPosts());
    }

    [Fact]
    public async Task Close_moves_the_plan_item_to_done()
    {
        var issue = SeedIssue();
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = DoingId, Priority = Priority.High, Rank = Rank });
        factory.GitHub.Map(Patch, IssuePath, _ => FakeGitHub.Json(GitHubIssue(issue, "closed", "completed", T0)));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Closed" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await ReadAsync<IssueDetailDto>(response);
        Assert.Equal(IssueState.Closed, detail.State);
        Assert.Equal((DoneId, (long?)DoingId), (detail.Plan!.ColumnId, detail.Plan.PreviousColumnId));
        var sent = JsonElement.Parse(Recorded(Patch, IssuePath).Body);
        Assert.Equal(("closed", "completed"), (sent.GetProperty("state").GetString(), sent.GetProperty("state_reason").GetString()));
        Assert.Equal(OwnerWriteKind.Close, Assert.Single(await WritesAsync()).Kind);
    }

    [Fact]
    public async Task Reopen_moves_the_plan_item_back_and_says_reopened()
    {
        var issue = SeedIssue(i =>
        {
            i.State = IssueState.Closed;
            i.UpdatedAt = T0.AddDays(-1);
        });
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = DoneId, PreviousColumnId = NextId, Priority = Priority.Normal, Rank = Rank });
        factory.GitHub.Map(Patch, IssuePath, _ => FakeGitHub.Json(GitHubIssue(issue, "open", "reopened", T0)));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Open" });

        var detail = await ReadAsync<IssueDetailDto>(response);
        Assert.Equal(IssueState.Open, detail.State);
        Assert.Equal((NextId, (long?)null), (detail.Plan!.ColumnId, detail.Plan.PreviousColumnId));
        var sent = JsonElement.Parse(Recorded(Patch, IssuePath).Body);
        Assert.Equal(("open", "reopened"), (sent.GetProperty("state").GetString(), sent.GetProperty("state_reason").GetString()));
    }

    [Fact]
    public async Task Set_labels_removes_the_left_out_labels_and_adds_the_new_ones_ignoring_case()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "Bug", Color = "d73a4a" }, new IssueLabel { Name = "wontfix", Color = "ffffff" }]);
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0, "Bug", "wontfix")];

        var response = await ActAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/labels", new { labels = BugAndQuestion });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["Bug", "question"], (await ReadAsync<IssueDetailDto>(response)).Labels.Select(l => l.Name));
        Assert.Equal(
            [(HttpMethod.Delete, $"{IssuePath}/labels/wontfix"), (HttpMethod.Post, $"{IssuePath}/labels")],
            factory.GitHub.Requests.Where(r => r.Path.StartsWith($"{IssuePath}/labels", StringComparison.Ordinal)).Select(r => (r.Method, r.Path)));
        Assert.Equal(
            [(OwnerWriteKind.RemoveLabel, "wontfix"), (OwnerWriteKind.AddLabel, "question")],
            (await WritesAsync()).Select(w => (w.Kind, w.Value)));
        var stored = await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct));
        Assert.Equal(["Bug", "question"], stored.Labels.Select(l => l.Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Label_change_on_the_way_counts_for_the_next_one(bool addFirst)
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0, "bug")];
        await using var host = ShortWait();
        using var client = await ClientAsync(host);
        string[] first = addFirst ? ["bug", "question"] : [];
        string[] second = addFirst ? ["bug"] : ["bug"];

        var queued = await client.PutAsJsonAsync($"/api/issues/{issue.Id}/labels", new { labels = first }, Ct);
        var next = await client.PutAsJsonAsync($"/api/issues/{issue.Id}/labels", new { labels = second }, Ct);

        Assert.Equal((HttpStatusCode.Accepted, HttpStatusCode.Accepted), (queued.StatusCode, next.StatusCode));
        Assert.Equal(
            addFirst ? [(OwnerWriteKind.AddLabel, "question"), (OwnerWriteKind.RemoveLabel, "question")] : [(OwnerWriteKind.RemoveLabel, "bug"), (OwnerWriteKind.AddLabel, "bug")],
            (await WritesAsync()).Select(w => (w.Kind, w.Value)));
        await host.Services.GetRequiredService<OwnerWriteRunner>().DrainAsync(Ct);
        var stored = await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct));
        Assert.Equal(["bug"], stored.Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task Removed_label_that_github_no_longer_had_answers_with_the_issue_read_from_github()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        await SeedAsync(issue);
        // Someone removed the label on GitHub, and its webhook has not come yet.
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0)];

        var response = await ActAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/labels", new { labels = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await ReadAsync<IssueDetailDto>(response)).Labels);
        Assert.Equal(OwnerWriteStatus.Unchanged, Assert.Single(await WritesAsync()).Status);
        Assert.Empty((await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct))).Labels);
    }

    [Fact]
    public async Task A_failure_answers_before_a_change_still_queued()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/labels", r => JsonElement.Parse(r.Body).GetProperty("labels")[0].GetString() == "a"
            ? FakeGitHub.Json(new { message = "no" }, HttpStatusCode.UnprocessableEntity)
            : FakeGitHub.Json(new { message = "slow down" }, HttpStatusCode.TooManyRequests));
        await using var host = ShortWait();

        var response = await ActAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/labels", new { labels = AAndB }, host);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("githubRejected", await CodeOfAsync(response));
        Assert.Equal([OwnerWriteStatus.Failed, OwnerWriteStatus.Queued], (await WritesAsync()).Select(w => w.Status));
    }

    [Fact]
    public async Task New_change_waits_behind_a_write_github_asked_to_wait()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");
        var waitUntil = DateTimeOffset.UtcNow.AddHours(1);
        await _seed.SaveAsync(db => db.OwnerWrites.Add(new OwnerWrite
        {
            Kind = OwnerWriteKind.AddLabel, IssueId = issue.Id, Value = "x", Status = OwnerWriteStatus.Queued, Origin = OwnerWriteOrigin.Agent,
            Attempts = 1, CreatedAt = DateTimeOffset.UtcNow, NotBefore = waitUntil,
        }));
        await using var host = ShortWait();

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it." }, host);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(0, CommentPosts());
        Assert.Equal(waitUntil, (await WritesAsync()).Single(w => w.Origin == OwnerWriteOrigin.Panel).NotBefore, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task Change_is_not_held_back_by_a_write_that_only_waits_for_its_turn()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");
        // As a close rule comment waits for its close, with no try counted.
        await _seed.SaveAsync(db => db.OwnerWrites.Add(new OwnerWrite
        {
            Kind = OwnerWriteKind.Comment, IssueId = 424242, Value = "Closed by the rule", Status = OwnerWriteStatus.Queued, Origin = OwnerWriteOrigin.Rule,
            CreatedAt = DateTimeOffset.UtcNow, NotBefore = DateTimeOffset.UtcNow.AddHours(1),
        }));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it." });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, CommentPosts());
    }

    [Fact]
    public async Task Label_change_that_already_went_out_does_not_count_for_the_next_one()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0, "bug")];
        // The panel added question earlier, and someone removed it on GitHub since.
        await _seed.SaveAsync(db => db.OwnerWrites.Add(new OwnerWrite
        {
            Kind = OwnerWriteKind.AddLabel, IssueId = issue.Id, Value = "question", Status = OwnerWriteStatus.Done, Origin = OwnerWriteOrigin.Panel,
            CreatedAt = DateTimeOffset.UtcNow, NotBefore = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow,
        }));

        var response = await ActAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/labels", new { labels = BugAndQuestion });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["bug", "question"], (await ReadAsync<IssueDetailDto>(response)).Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task Label_changes_queue_exactly_the_labels_added_and_removed()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }, new IssueLabel { Name = "wontfix", Color = "ffffff" }]);
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0, "bug", "wontfix")];
        // Signed in first, since a sign-in puts waiting writes back in the queue.
        using (await factory.SignedInClientAsync())
        {
        }
        // An add of customer is still on the way, and the stored labels do not show it yet.
        await _seed.SaveAsync(db => db.OwnerWrites.Add(new OwnerWrite
        {
            Kind = OwnerWriteKind.AddLabel, IssueId = issue.Id, Value = "customer", Status = OwnerWriteStatus.Waiting, Origin = OwnerWriteOrigin.Panel,
            CreatedAt = DateTimeOffset.UtcNow, NotBefore = DateTimeOffset.UtcNow,
        }));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = QuestionNames, remove = WontfixNames });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            [(OwnerWriteKind.AddLabel, "customer", OwnerWriteStatus.Waiting), (OwnerWriteKind.RemoveLabel, "wontfix", OwnerWriteStatus.Done),
                (OwnerWriteKind.AddLabel, "question", OwnerWriteStatus.Done)],
            (await WritesAsync()).Select(w => (w.Kind, w.Value, w.Status)));
        Assert.Equal(["bug", "question"], (await ReadAsync<IssueDetailDto>(response)).Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task Label_changes_refuse_an_empty_change()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = Array.Empty<string>(), remove = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await WritesAsync());
    }

    [Fact]
    public async Task Issue_read_again_after_a_lost_store_fires_the_label_rule()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0)];
        var rule = await _seed.WithDbAsync(async db =>
        {
            var added = new Rule
            {
                Name = "Questions get triaged", Enabled = true, Trigger = RuleTrigger.LabelAdded, TriggerLabel = "question",
                Actions = [new RuleAction { Kind = RuleActionKind.MarkTriaged }],
            };
            db.Rules.Add(added);
            await db.SaveChangesAsync(Ct);
            return added;
        });
        try
        {
            var fails = new LabelStoreFails(times: 1);
            await using var failing = factory.WithWebHostBuilder(b => b.ConfigureServices(s => s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(fails))));

            var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = QuestionNames, remove = Array.Empty<string>() }, failing);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(["question"], (await ReadAsync<IssueDetailDto>(response)).Labels.Select(l => l.Name));
            Assert.Contains(await _seed.WithDbAsync(db => db.RuleRuns.AsNoTracking().ToListAsync(Ct)), r => r.RuleId == rule.Id);
        }
        finally
        {
            await _seed.WithDbAsync(db => db.Rules.Where(r => r.Id == rule.Id).ExecuteDeleteAsync(Ct));
        }
    }

    [Fact]
    public async Task Issue_that_cannot_be_stored_again_answers_done()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0)];
        await using var failing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new LabelStoreFails(times: int.MaxValue)))));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = QuestionNames, remove = Array.Empty<string>() }, failing);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("done", (await ReadAsync<SentDto>(response)).Status);
    }

    [Fact]
    public async Task Panel_comment_is_no_repeat_of_the_same_agent_comment()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9001, "On it.");
        await _seed.SaveAsync(db => db.OwnerWrites.Add(new OwnerWrite
        {
            Kind = OwnerWriteKind.Comment, IssueId = issue.Id, Value = "On it.", Status = OwnerWriteStatus.Done, Origin = OwnerWriteOrigin.Agent,
            CreatedAt = DateTimeOffset.UtcNow, NotBefore = DateTimeOffset.UtcNow, FinishedAt = DateTimeOffset.UtcNow,
        }));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it." });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, CommentPosts());
    }

    [Fact]
    public async Task Writes_list_the_panel_changes_on_the_way_and_the_failed_ones_not_sent_again()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        var now = DateTimeOffset.UtcNow;
        OwnerWrite Row(OwnerWriteKind kind, string? value, OwnerWriteStatus status, string? code = null, OwnerWriteOrigin origin = OwnerWriteOrigin.Panel) => new()
        {
            Kind = kind, IssueId = issue.Id, Value = value, Status = status, Code = code, Origin = origin, CreatedAt = now, NotBefore = now,
            FinishedAt = status is OwnerWriteStatus.Queued or OwnerWriteStatus.Waiting ? null : now,
        };
        var longAgo = Row(OwnerWriteKind.Reopen, null, OwnerWriteStatus.Done);
        longAgo.FinishedAt = now - IssueActionEndpoints.DoneShown - TimeSpan.FromMinutes(1);
        await _seed.SaveAsync(db => db.OwnerWrites.AddRange(
            longAgo,
            Row(OwnerWriteKind.Comment, "Sent again later", OwnerWriteStatus.Failed, GitHubErrors.Forbidden),
            Row(OwnerWriteKind.Comment, "Maybe posted", OwnerWriteStatus.Failed, GitHubErrors.Unavailable),
            Row(OwnerWriteKind.Close, null, OwnerWriteStatus.Done),
            Row(OwnerWriteKind.AddLabel, "bug", OwnerWriteStatus.Waiting),
            Row(OwnerWriteKind.AddLabel, "agent", OwnerWriteStatus.Queued, origin: OwnerWriteOrigin.Agent),
            Row(OwnerWriteKind.Comment, "Sent again later", OwnerWriteStatus.Queued)));

        var response = await SendAsync(HttpMethod.Get, $"/api/issues/{issue.Id}/writes", new { });

        var writes = await ReadAsync<PanelWriteDto[]>(response);
        Assert.Equal(
            [(OwnerWriteKind.Comment, "failed", "commentMayHavePosted"), (OwnerWriteKind.Close, "done", null), (OwnerWriteKind.AddLabel, "waitingForSignIn", null),
                (OwnerWriteKind.Comment, "queued", null)],
            writes.Select(w => (w.Kind, w.Status, w.Code)));
    }

    [Fact]
    public async Task Set_labels_that_the_issue_has_already_answers_without_a_write()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        await SeedAsync(issue);

        var response = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/labels", new { labels = BugLabels });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["bug"], (await ReadAsync<IssueDetailDto>(response)).Labels.Select(l => l.Name));
        Assert.Empty(await WritesAsync());
        Assert.False(CalledRepoRoutes());
    }

    [Fact]
    public async Task No_github_token_waits_for_sign_in()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        using var signedIn = await factory.SignedInClientAsync();
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AspNetUserTokens\" WHERE \"LoginProvider\" = 'GitHub'", Ct));
        try
        {
            var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "Hello" });

            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            Assert.Equal("waitingForSignIn", await StatusOfAsync(response));
            Assert.Equal(OwnerWriteStatus.Waiting, Assert.Single(await WritesAsync()).Status);
            Assert.False(CalledRepoRoutes());
        }
        finally
        {
            factory.ForgetSignIns();
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable, "commentMayHavePosted")]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, "githubForbidden")]
    [InlineData(HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, "githubRejected")]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.NotFound, "issueGone")]
    public async Task Github_failures_give_their_own_answer(HttpStatusCode github, HttpStatusCode expected, string code)
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(new { message = "no" }, github));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "Hello" });

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(code, await CodeOfAsync(response));
        Assert.Equal(0, await _seed.WithDbAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(1, CommentPosts());
    }

    [Fact]
    public async Task Github_outage_answers_queued_and_the_close_is_tried_again()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(Patch, IssuePath, _ => throw new HttpRequestException("down"));
        await using var host = ShortWait();

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Closed" }, host);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal("queued", await StatusOfAsync(response));
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Queued, 1), (write.Status, write.Attempts));
        Assert.Equal(IssueState.Open, (await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct))).State);
    }

    [Fact]
    public async Task Actions_are_404_for_pull_requests_and_removed_repos_without_calling_github()
    {
        var pull = ReadSeed.Issue(Repo, 2, edit: i => i.IsPullRequest = true);
        var removedRepo = ReadSeed.Repo(820002, "repo-b", r => r.RemovedAt = T0);
        var inRemoved = ReadSeed.Issue(removedRepo, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(Repo, removedRepo);
            db.Issues.AddRange(pull, inRemoved);
        });

        foreach (var id in MissingIds(pull.Id, inRemoved.Id))
        {
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/issues/{id}/comments", new { body = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Post, $"/api/issues/{id}/state", new { state = "Closed" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/issues/{id}/labels", new { labels = BugLabels })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Put, $"/api/issues/{id}/plan", new { columnId = NextId, priority = "Normal", note = "" })).StatusCode);
        }
        Assert.False(CalledRepoRoutes());
    }

    [Fact]
    public async Task Plan_saves_locally_clears_previous_column_and_stores_an_empty_note_as_null()
    {
        var issue = SeedIssue();
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = DoneId, PreviousColumnId = NextId, Priority = Priority.Normal, Note = "old", Rank = Rank });

        var response = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId = DoingId, priority = "Low", note = "" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plan = await ReadAsync<PlanDto>(response);
        Assert.Equal((DoingId, (long?)null, Priority.Low, (string?)null), (plan.ColumnId, plan.PreviousColumnId, plan.Priority, plan.Note));
        Assert.False(CalledRepoRoutes());
    }

    [Fact]
    public async Task Plan_is_created_for_an_issue_without_one_at_the_top_of_its_column()
    {
        var issue = SeedIssue();
        var other = ReadSeed.Issue(Repo, 2);
        await SeedAsync(issue);
        await _seed.SaveAsync(db =>
        {
            db.Issues.Add(other);
            db.PlanItems.Add(new PlanItem { IssueId = other.Id, ColumnId = NextId, Rank = Rank });
        });

        var response = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId = NextId, priority = "High", note = "soon" });

        var plan = await ReadAsync<PlanDto>(response);
        Assert.Equal((NextId, Priority.High, "soon"), (plan.ColumnId, plan.Priority, plan.Note));
        Assert.True(string.CompareOrdinal(plan.Rank, Rank) < 0, plan.Rank);
    }

    [Fact]
    public async Task Plan_moved_to_another_column_goes_to_its_top_and_a_kept_column_keeps_its_place()
    {
        var issue = SeedIssue();
        var other = ReadSeed.Issue(Repo, 2);
        var ranks = RankKeys.Sequence(2);
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = InboxId, Rank = ranks[1] });
        await _seed.SaveAsync(db =>
        {
            db.Issues.Add(other);
            db.PlanItems.Add(new PlanItem { IssueId = other.Id, ColumnId = NextId, Rank = ranks[0] });
        });

        var kept = await ReadAsync<PlanDto>(await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId = InboxId, priority = "High", note = "" }));
        var moved = await ReadAsync<PlanDto>(await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId = NextId, priority = "High", note = "" }));

        Assert.Equal(ranks[1], kept.Rank);
        Assert.True(string.CompareOrdinal(moved.Rank, ranks[0]) < 0, moved.Rank);
    }

    [Theory]
    [InlineData(999, "Normal")]
    [InlineData(2, "Urgent")]
    [InlineData(2, "7")]
    public async Task Plan_refuses_an_unknown_column_or_priority(long columnId, string priority)
    {
        var issue = SeedIssue();
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = InboxId, Priority = Priority.Normal, Rank = Rank });

        var response = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId, priority, note = "" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        if (columnId == 999)
        {
            var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
            Assert.True(errors.TryGetProperty("columnId", out _), errors.ToString());
        }
        Assert.Equal(InboxId, (await _seed.WithDbAsync(db => db.PlanItems.SingleAsync(p => p.IssueId == issue.Id, Ct))).ColumnId);
    }

    [Fact]
    public async Task Plan_refuses_a_note_over_4000_characters()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);

        var tooLong = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId = NextId, priority = "Normal", note = new string('x', 4001) });
        var longest = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/plan", new { columnId = NextId, priority = "Normal", note = new string('x', 4000) });

        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Equal(HttpStatusCode.OK, longest.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Comment_refuses_an_empty_body(string body)
    {
        var issue = SeedIssue();
        await SeedAsync(issue);

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(CalledRepoRoutes());
    }

    [Fact]
    public async Task State_refuses_an_unknown_state()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Merged" });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Failed_store_after_github_took_the_comment_answers_with_the_stored_issue_or_issue_gone(bool issueRemovedMeanwhile)
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        MapComment(9002, "Posted");
        await using var failing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new CommentWriteFails(factory.ConnectionString, issueRemovedMeanwhile ? issue.Id : null)))));

        var response = await ActAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "Posted" }, failing);

        if (issueRemovedMeanwhile)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("issueGone", await CodeOfAsync(response));
        }
        else
        {
            // The stored issue does not show the comment yet, so the panel loads it again later.
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var sent = await ReadAsync<SentDto>(response);
            Assert.Equal(("done", (IssueDetailDto?)null), (sent.Status, sent.Issue));
        }
        Assert.Equal(OwnerWriteStatus.Done, Assert.Single(await WritesAsync()).Status);
        Assert.Equal(1, CommentPosts());
    }

    [Fact]
    public async Task Plan_changed_by_a_webhook_meanwhile_gives_plan_conflict()
    {
        var issue = SeedIssue();
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = DoingId, Priority = Priority.Normal, Rank = Rank });
        await using var racing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new PlanChangedMeanwhile(factory.ConnectionString, issue.Id)))));
        using var signedIn = await factory.SignedInClientAsync();
        using var client = racing.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;

        var response = await client.PutAsJsonAsync($"/api/issues/{issue.Id}/plan", new { columnId = NextId, priority = "High", note = "" }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("planConflict", await CodeOfAsync(response));
        Assert.Equal(DoneId, (await _seed.WithDbAsync(db => db.PlanItems.SingleAsync(p => p.IssueId == issue.Id, Ct))).ColumnId);
    }

    /// <summary>Fails the first <paramref name="times"/> saves that change an issue's labels, as a lost connection would.</summary>
    private sealed class LabelStoreFails(int times) : SaveChangesInterceptor
    {
        private int _left = times;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<Issue>().Any(e => e.State == EntityState.Modified) && Interlocked.Decrement(ref _left) >= 0
                ? throw new InvalidOperationException("The write failed.")
                : ValueTask.FromResult(result);
    }

    /// <summary>Moves the plan item to Done from another connection right before the save, as a webhook closing the issue would.</summary>
    private sealed class PlanChangedMeanwhile(string connectionString, long issueId) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!eventData.Context!.ChangeTracker.Entries<PlanItem>().Any(e => e.State == EntityState.Modified))
                return result;
            await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
            await other.PlanItems.Where(p => p.IssueId == issueId).ExecuteUpdateAsync(s => s.SetProperty(p => p.ColumnId, DoneId), cancellationToken);
            return result;
        }
    }

    /// <summary>Fails the save of a comment, after deleting the issue from another connection when asked, as a webhook handled meanwhile would.</summary>
    private sealed class CommentWriteFails(string connectionString, long? removeIssueId) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!eventData.Context!.ChangeTracker.Entries<Comment>().Any(e => e.State == EntityState.Added))
                return result;
            if (removeIssueId is { } id)
            {
                await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
                await other.Issues.Where(i => i.Id == id).ExecuteDeleteAsync(cancellationToken);
            }
            throw new InvalidOperationException("The write failed.");
        }
    }
}
