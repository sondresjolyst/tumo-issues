using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class BulkTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string RepoPath = "/repos/owner/repo-a/issues";
    private const long InboxId = 1;
    private const long NextId = 2;
    private const long DoingId = 3;
    private const long DoneId = 4;
    private static readonly HttpMethod Patch = new("PATCH");
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository Repo = ReadSeed.Repo(860001, "repo-a");
    private static readonly IReadOnlyList<string> Ranks = RankKeys.Sequence(4);

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Issue[] Issues(int count, params string[][] labels) =>
        [.. Enumerable.Range(1, count).Select(n => ReadSeed.Issue(Repo, n, edit: i =>
            i.Labels = [.. (n <= labels.Length ? labels[n - 1] : []).Select(l => new IssueLabel { Name = l, Color = "ededed" })]))];

    /// <summary>Stores the issues with a plan item in Inbox each, and puts GitHub's copy of them in the fake.</summary>
    private Task SeedAsync(params Issue[] issues)
    {
        factory.GitHub.Issues[Repo.FullName] = [.. issues.Select(i => GitHubIssue(i, "open", T0.AddDays(-10)))];
        return _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.AddRange(issues);
            db.PlanItems.AddRange(issues.Select((i, n) => new PlanItem { IssueId = i.Id, ColumnId = InboxId, Rank = Ranks[n] }));
        });
    }

    private static GhIssue GitHubIssue(Issue issue, string state, DateTimeOffset updated) => new(
        issue.Id, issue.Number, issue.Title, issue.Body, state, state == "closed" ? "completed" : null,
        new GhUser(issue.AuthorId, issue.AuthorLogin, "User"), [.. issue.Labels.Select(l => new GhLabel(l.Name, l.Color))], null,
        issue.CreatedAt, updated, state == "closed" ? updated : null, issue.HtmlUrl);

    /// <summary>GitHub closes the issue, or answers the status with the headers when one is given.</summary>
    private void MapClose(Issue issue, HttpStatusCode? failure = null, params (string Name, string Value)[] headers) =>
        factory.GitHub.Map(Patch, $"{RepoPath}/{issue.Number}", _ =>
        {
            if (failure is null)
                return FakeGitHub.Json(GitHubIssue(issue, "closed", T0));
            var response = FakeGitHub.Json(new { message = "no" }, failure.Value);
            foreach (var (name, value) in headers)
                response.Headers.Add(name, value);
            return response;
        });

    private async Task<BulkResultDto[]> BulkAsync(object body)
    {
        using var client = await factory.SignedInClientAsync();
        var response = await client.PostAsJsonAsync("/api/issues/bulk", body, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BulkResultDto[]>(ReadSeed.Json, Ct))!;
    }

    private static object Close(params Issue[] issues) => new { issueIds = issues.Select(i => i.Id), action = "close" };

    private List<RecordedRequest> RepoRequests() =>
        [.. factory.GitHub.Requests.Where(r => r.Path.StartsWith("/repos/", StringComparison.Ordinal))];

    private Task<int> RemoveGitHubTokensAsync() =>
        _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AspNetUserTokens\" WHERE \"LoginProvider\" = 'GitHub'", Ct));

    private Task<Issue> StoredAsync(Issue issue) => _seed.WithDbAsync(db => db.Issues.SingleAsync(i => i.Id == issue.Id, Ct));

    [Fact]
    public async Task Bulk_add_label_posts_once_per_issue_as_the_owner()
    {
        var issues = Issues(3, ["question"], ["bug"]);
        await SeedAsync(issues);

        var results = await BulkAsync(new { issueIds = issues.Select(i => i.Id), action = "addLabel", label = "bug" });

        Assert.Equal(
            [new(issues[0].Id, BulkOutcome.Done, null), new(issues[1].Id, BulkOutcome.Unchanged, null), new BulkResultDto(issues[2].Id, BulkOutcome.Done, null)],
            results);
        var posts = RepoRequests();
        Assert.Equal([$"{RepoPath}/1/labels", $"{RepoPath}/3/labels"], posts.Select(r => r.Path));
        Assert.All(posts, r =>
        {
            Assert.Equal(HttpMethod.Post, r.Method);
            Assert.Equal("Bearer gho_fake_access", r.Authorization);
            Assert.Equal(["bug"], JsonElement.Parse(r.Body).GetProperty("labels").EnumerateArray().Select(e => e.GetString()));
        });
        Assert.Equal(["question", "bug"], (await StoredAsync(issues[0])).Labels.Select(l => l.Name));
        Assert.Equal(["bug"], (await StoredAsync(issues[2])).Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task Bulk_remove_label_treats_a_missing_label_as_unchanged()
    {
        var issues = Issues(3, ["needs info"], ["bug"], ["needs info", "bug"]);
        await SeedAsync(issues);
        factory.GitHub.Map(HttpMethod.Delete, $"{RepoPath}/1/labels/{{name}}", _ => FakeGitHub.Json(new { message = "Label does not exist" }, HttpStatusCode.NotFound));

        var results = await BulkAsync(new { issueIds = issues.Select(i => i.Id), action = "removeLabel", label = "needs info" });

        Assert.Equal([BulkOutcome.Unchanged, BulkOutcome.Unchanged, BulkOutcome.Done], results.Select(r => r.Outcome));
        Assert.Equal([$"{RepoPath}/1/labels/needs%20info", $"{RepoPath}/3/labels/needs%20info"], RepoRequests().Select(r => r.Path));
        Assert.Equal(["bug"], (await StoredAsync(issues[2])).Labels.Select(l => l.Name));
    }

    [Fact]
    public async Task One_forbidden_issue_does_not_stop_the_run()
    {
        var issues = Issues(3);
        await SeedAsync(issues);
        MapClose(issues[0]);
        MapClose(issues[1], HttpStatusCode.Forbidden);
        MapClose(issues[2]);

        var results = await BulkAsync(Close(issues));

        Assert.Equal(
            [(BulkOutcome.Done, null), (BulkOutcome.Failed, "githubForbidden"), (BulkOutcome.Done, (string?)null)],
            results.Select(r => (r.Outcome, r.Code)));
        Assert.Equal(IssueState.Closed, (await StoredAsync(issues[2])).State);
    }

    [Fact]
    public async Task Rate_limit_stops_the_run_and_reports_the_rest()
    {
        var issues = Issues(3);
        await SeedAsync(issues);
        MapClose(issues[0]);
        MapClose(issues[1], HttpStatusCode.Forbidden, ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", $"{T0.AddMinutes(5).ToUnixTimeSeconds()}"));
        MapClose(issues[2]);

        var results = await BulkAsync(Close(issues));

        Assert.Equal(
            [(BulkOutcome.Done, null), (BulkOutcome.Failed, "githubUnavailable"), (BulkOutcome.NotAttempted, "githubUnavailable")],
            results.Select(r => (r.Outcome, r.Code)));
        Assert.DoesNotContain(RepoRequests(), r => r.Path == $"{RepoPath}/3");
        var first = await _seed.WithDbAsync(async db => (
            (await db.Issues.SingleAsync(i => i.Id == issues[0].Id, Ct)).State,
            (await db.PlanItems.SingleAsync(p => p.IssueId == issues[0].Id, Ct)).ColumnId));
        Assert.Equal((IssueState.Closed, DoneId), first);
    }

    [Fact]
    public async Task No_github_token_attempts_nothing()
    {
        var issues = Issues(3);
        await SeedAsync(issues);
        using var signedIn = await factory.SignedInClientAsync();
        await RemoveGitHubTokensAsync();
        try
        {
            var results = await BulkAsync(Close(issues));

            Assert.Equal(
                [(BulkOutcome.Failed, "githubSignInNeeded"), (BulkOutcome.NotAttempted, "githubSignInNeeded"), (BulkOutcome.NotAttempted, "githubSignInNeeded")],
                results.Select(r => (r.Outcome, r.Code)));
            Assert.Empty(RepoRequests());
        }
        finally
        {
            factory.ForgetSignIns();
        }
    }

    [Fact]
    public async Task Bulk_triage_leaves_entries_of_hidden_bots_alone()
    {
        var issues = Issues(1);
        await SeedAsync(issues);
        await _seed.SaveAsync(db =>
        {
            db.HiddenBots.Add(new HiddenBot { ActorId = 9009, Login = "bot[bot]" });
            db.InboxEntries.Add(ReadSeed.Entry(issues[0], T0, actorId: 9009));
        });
        using var signedIn = await factory.SignedInClientAsync();

        var triaged = await BulkAsync(new { issueIds = new[] { issues[0].Id }, action = "triage" });

        Assert.Equal([BulkOutcome.Unchanged], triaged.Select(r => r.Outcome));
    }

    [Fact]
    public async Task Bulk_move_and_triage_need_no_github_token()
    {
        var issues = Issues(4);
        await SeedAsync(issues);
        await _seed.SaveAsync(db =>
        {
            db.PlanItems.Where(p => p.IssueId == issues[0].Id).ExecuteUpdate(s => s
                .SetProperty(p => p.ColumnId, DoingId).SetProperty(p => p.PreviousColumnId, NextId));
            db.PlanItems.Where(p => p.IssueId == issues[2].Id || p.IssueId == issues[3].Id).ExecuteUpdate(s => s.SetProperty(p => p.ColumnId, NextId));
            db.InboxEntries.AddRange(ReadSeed.Entry(issues[0], T0), ReadSeed.Entry(issues[1], T0, edit: e => e.TriagedAt = T0));
        });
        using var signedIn = await factory.SignedInClientAsync();
        await RemoveGitHubTokensAsync();
        try
        {
            var moved = await BulkAsync(new { issueIds = new[] { issues[1].Id, issues[0].Id, issues[2].Id }, action = "move", columnId = NextId });
            var triaged = await BulkAsync(new { issueIds = new[] { issues[0].Id, issues[1].Id }, action = "triage" });

            Assert.Equal([BulkOutcome.Done, BulkOutcome.Done, BulkOutcome.Unchanged], moved.Select(r => r.Outcome));
            Assert.Equal([BulkOutcome.Done, BulkOutcome.Unchanged], triaged.Select(r => r.Outcome));
            var next = await _seed.WithDbAsync(db => db.PlanItems.Where(p => p.ColumnId == NextId).OrderBy(p => p.Rank).ToListAsync(Ct));
            Assert.Equal([issues[1].Id, issues[0].Id, issues[2].Id, issues[3].Id], next.Select(p => p.IssueId));
            Assert.All(next, p => Assert.Null(p.PreviousColumnId));
            Assert.Equal(0, await _seed.WithDbAsync(db => db.InboxEntries.CountAsync(e => e.TriagedAt == null, Ct)));
            Assert.Empty(RepoRequests());
        }
        finally
        {
            factory.ForgetSignIns();
        }
    }

    [Fact]
    public async Task Pull_request_in_a_bulk_request_fails_as_gone()
    {
        var issues = Issues(1);
        await SeedAsync(issues);
        var pull = ReadSeed.Issue(Repo, 2, edit: i => i.IsPullRequest = true);
        await _seed.SaveAsync(db => db.Issues.Add(pull));
        MapClose(issues[0]);

        var results = await BulkAsync(Close(pull, issues[0]));

        Assert.Equal([(BulkOutcome.Failed, "issueGone"), (BulkOutcome.Done, (string?)null)], results.Select(r => (r.Outcome, r.Code)));
        Assert.DoesNotContain(RepoRequests(), r => r.Path == $"{RepoPath}/2");
    }

    public static TheoryData<string> InvalidRequests => new()
    {
        """{ "issueIds": [], "action": "close" }""",
        """{ "issueIds": [1, 1], "action": "close" }""",
        $$"""{ "issueIds": [{{string.Join(", ", Enumerable.Range(1, 101))}}], "action": "close" }""",
        """{ "issueIds": [1], "action": "reopen" }""",
        """{ "issueIds": [1], "action": "addLabel", "label": "" }""",
        $$"""{ "issueIds": [1], "action": "removeLabel", "label": "{{new string('x', 51)}}" }""",
        """{ "issueIds": [1], "action": "move" }""",
        """{ "issueIds": [1], "action": "move", "columnId": 999 }""",
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task Bulk_refuses_an_invalid_request(string body)
    {
        using var client = await factory.SignedInClientAsync();
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");

        var response = await client.PostAsync("/api/issues/bulk", content, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(RepoRequests());
    }
}
