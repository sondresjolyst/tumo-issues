using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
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
    private static readonly string[] QuestionNames = ["question"];
    private static readonly string[] WontfixNames = ["wontfix"];
    private static readonly GhLabel[] QuestionLabel = [new("question", "ededed")];

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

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

    [Fact]
    public async Task Comment_posts_with_the_owner_token_and_stores_the_answer()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(
            new GhComment(9001, $"https://api.github.test{IssuePath}", Owner, "On it.", T0, T0), HttpStatusCode.Created));

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "On it." });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var comment = await ReadAsync<CommentDto>(response);
        Assert.Equal((9001L, "owner", "On it."), (comment.Id, comment.AuthorLogin, comment.Body));
        var sent = Recorded(HttpMethod.Post, $"{IssuePath}/comments");
        Assert.Equal("Bearer gho_fake_access", sent.Authorization);
        Assert.Equal("On it.", JsonElement.Parse(sent.Body).GetProperty("body").GetString());
        var stored = await _seed.WithDbAsync(async db => (
            await db.Comments.SingleAsync(c => c.Id == 9001, Ct),
            (await db.Issues.SingleAsync(i => i.Id == issue.Id, Ct)).LastOwnerReplyAt));
        Assert.Equal("On it.", stored.Item1.Body);
        Assert.Equal(T0, stored.Item2);
    }

    [Fact]
    public async Task Close_moves_the_plan_item_to_done()
    {
        var issue = SeedIssue();
        await SeedAsync(issue, new PlanItem { IssueId = issue.Id, ColumnId = DoingId, Priority = Priority.High, Rank = Rank });
        factory.GitHub.Map(Patch, IssuePath, _ => FakeGitHub.Json(GitHubIssue(issue, "closed", "completed", T0)));

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Closed" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await ReadAsync<IssueDetailDto>(response);
        Assert.Equal(IssueState.Closed, detail.State);
        Assert.Equal((DoneId, (long?)DoingId), (detail.Plan!.ColumnId, detail.Plan.PreviousColumnId));
        var sent = JsonElement.Parse(Recorded(Patch, IssuePath).Body);
        Assert.Equal(("closed", "completed"), (sent.GetProperty("state").GetString(), sent.GetProperty("state_reason").GetString()));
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

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Open" });

        var detail = await ReadAsync<IssueDetailDto>(response);
        Assert.Equal(IssueState.Open, detail.State);
        Assert.Equal((NextId, (long?)null), (detail.Plan!.ColumnId, detail.Plan.PreviousColumnId));
        var sent = JsonElement.Parse(Recorded(Patch, IssuePath).Body);
        Assert.Equal(("open", "reopened"), (sent.GetProperty("state").GetString(), sent.GetProperty("state_reason").GetString()));
    }

    [Fact]
    public async Task Set_labels_replaces_labels()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Put, $"{IssuePath}/labels", _ => FakeGitHub.Json(QuestionLabel));
        factory.GitHub.Map(HttpMethod.Get, IssuePath, _ => FakeGitHub.Json(GitHubIssue(issue, "open", null, T0, "question")));

        var response = await SendAsync(HttpMethod.Put, $"/api/issues/{issue.Id}/labels", new { labels = QuestionNames });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var detail = await ReadAsync<IssueDetailDto>(response);
        Assert.Equal(["question"], detail.Labels.Select(l => l.Name));
        var sent = JsonElement.Parse(Recorded(HttpMethod.Put, $"{IssuePath}/labels").Body);
        Assert.Equal(["question"], sent.GetProperty("labels").EnumerateArray().Select(e => e.GetString()));
        var stored = await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct));
        Assert.Equal(["question"], stored.Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task Label_changes_add_and_remove_only_the_named_labels()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }, new IssueLabel { Name = "wontfix", Color = "ffffff" }]);
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0, "bug", "wontfix")];

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = QuestionNames, remove = WontfixNames });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["bug", "question"], (await ReadAsync<IssueDetailDto>(response)).Labels.Select(l => l.Name));
        Assert.Equal(
            [(HttpMethod.Delete, $"{IssuePath}/labels/wontfix"), (HttpMethod.Post, $"{IssuePath}/labels")],
            factory.GitHub.Requests.Where(r => r.Path.StartsWith($"{IssuePath}/labels", StringComparison.Ordinal)).Select(r => (r.Method, r.Path)));
    }

    [Fact]
    public async Task Label_changes_store_what_went_through_before_github_refused_one()
    {
        var issue = SeedIssue(i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }, new IssueLabel { Name = "wontfix", Color = "ffffff" }]);
        await SeedAsync(issue);
        factory.GitHub.Issues[Repo.FullName] = [GitHubIssue(issue, "open", null, T0, "bug", "wontfix")];
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/labels", _ => FakeGitHub.Json(new { message = "no" }, HttpStatusCode.UnprocessableEntity));

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = QuestionNames, remove = WontfixNames });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("githubRejected", await CodeOfAsync(response));
        var stored = await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct));
        Assert.Equal(["bug"], stored.Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task Label_changes_refuse_an_empty_change()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/labels/changes", new { add = Array.Empty<string>(), remove = Array.Empty<string>() });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(CalledRepoRoutes());
    }

    [Fact]
    public async Task No_github_token_gives_sign_in_needed()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        using var signedIn = await factory.SignedInClientAsync();
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AspNetUserTokens\" WHERE \"LoginProvider\" = 'GitHub'", Ct));
        try
        {
            var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "Hello" });

            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("githubSignInNeeded", await CodeOfAsync(response));
            Assert.False(CalledRepoRoutes());
        }
        finally
        {
            factory.ForgetSignIns();
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable, "githubUnavailable")]
    [InlineData(HttpStatusCode.TooManyRequests, HttpStatusCode.ServiceUnavailable, "githubUnavailable")]
    [InlineData(HttpStatusCode.Unauthorized, HttpStatusCode.Conflict, "githubSignInNeeded")]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.Forbidden, "githubForbidden")]
    [InlineData(HttpStatusCode.UnprocessableEntity, HttpStatusCode.UnprocessableEntity, "githubRejected")]
    public async Task Github_failures_give_their_own_answer(HttpStatusCode github, HttpStatusCode expected, string code)
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(new { message = "no" }, github));

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "Hello" });

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(code, await CodeOfAsync(response));
        Assert.Equal(0, await _seed.WithDbAsync(db => db.Comments.CountAsync(Ct)));
    }

    [Fact]
    public async Task Github_outage_gives_unavailable()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(Patch, IssuePath, _ => throw new HttpRequestException("down"));

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/state", new { state = "Closed" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("githubUnavailable", await CodeOfAsync(response));
        Assert.Equal(IssueState.Open, (await _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct))).State);
    }

    [Fact]
    public async Task Github_404_gives_404()
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(new { message = "Not Found" }, HttpStatusCode.NotFound));

        var response = await SendAsync(HttpMethod.Post, $"/api/issues/{issue.Id}/comments", new { body = "Hello" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
    public async Task Failed_local_write_after_github_accepted_gives_the_comment_or_issue_gone(bool issueRemovedMeanwhile)
    {
        var issue = SeedIssue();
        await SeedAsync(issue);
        factory.GitHub.Map(HttpMethod.Post, $"{IssuePath}/comments", _ => FakeGitHub.Json(
            new GhComment(9002, $"https://api.github.test{IssuePath}", Owner, "Posted", T0, T0), HttpStatusCode.Created));
        await using var failing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(new CommentWriteFails(factory.ConnectionString, issueRemovedMeanwhile ? issue.Id : null)))));
        using var signedIn = await factory.SignedInClientAsync();
        using var client = failing.CreateClient();
        client.DefaultRequestHeaders.Authorization = signedIn.DefaultRequestHeaders.Authorization;

        var response = await client.PostAsJsonAsync($"/api/issues/{issue.Id}/comments", new { body = "Posted" }, Ct);

        if (issueRemovedMeanwhile)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("issueGone", await CodeOfAsync(response));
        }
        else
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var comment = await ReadAsync<CommentDto>(response);
            Assert.Equal((9002L, "owner", "Posted"), (comment.Id, comment.AuthorLogin, comment.Body));
        }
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
