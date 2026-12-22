using System.Net;
using System.Net.Http.Json;
using TumoIssues.Api.Features.Inbox;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class InboxTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository RepoA = ReadSeed.Repo(800001, "repo-a");
    private static readonly Repository RepoB = ReadSeed.Repo(800002, "repo-b");
    private static readonly Repository RepoC = ReadSeed.Repo(800003, "repo-c");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<InboxPageDto> GetAsync(string query = "")
    {
        using var client = await factory.SignedInClientAsync();
        var response = await client.GetAsync("/api/inbox" + query, Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<InboxPageDto>(ReadSeed.Json, Ct))!;
    }

    [Fact]
    public async Task Inbox_with_triaged_puts_untriaged_first_then_newest()
    {
        var issues = Enumerable.Range(1, 3).Select(n => ReadSeed.Issue(RepoA, n)).ToArray();
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(issues);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(issues[0], T0.AddHours(-1), edit: e => { e.ActorLogin = "newest-triaged"; e.TriagedAt = T0; }),
                ReadSeed.Entry(issues[1], T0.AddHours(-5), edit: e => e.ActorLogin = "oldest-untriaged"),
                ReadSeed.Entry(issues[2], T0.AddHours(-3), edit: e => e.ActorLogin = "newer-untriaged"));
        });

        var page = await GetAsync("?includeTriaged=true");

        Assert.Equal(["newer-untriaged", "oldest-untriaged", "newest-triaged"], page.Items.Select(i => i.ActorLogin));
        Assert.Equal([false, false, true], page.Items.Select(i => i.Triaged));
        Assert.Equal(2, page.UntriagedCount);
        Assert.Equal(3, page.Total);
        Assert.Equal(1, page.Page);
        Assert.Equal(50, page.PageSize);
    }

    [Fact]
    public async Task Inbox_leaves_out_triaged_entries_by_default_and_pages_what_is_left()
    {
        var issues = Enumerable.Range(1, 60).Select(n => ReadSeed.Issue(RepoA, n)).ToArray();
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(issues);
            db.InboxEntries.AddRange(issues.Select((i, n) => ReadSeed.Entry(i, T0.AddMinutes(-n), edit: e => e.TriagedAt = n < 20 ? T0 : null)));
        });

        var page = await GetAsync();
        var second = await GetAsync("?page=2");

        Assert.Equal((40, 40), (page.Total, page.UntriagedCount));
        Assert.Equal(40, page.Items.Length);
        Assert.All(page.Items, i => Assert.False(i.Triaged));
        Assert.Empty(second.Items);
    }

    [Fact]
    public async Task Paging_is_stable_when_entries_share_a_time()
    {
        var issues = Enumerable.Range(1, 60).Select(n => ReadSeed.Issue(RepoA, n)).ToArray();
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(issues);
            db.InboxEntries.AddRange(issues.Select(i => ReadSeed.Entry(i, T0)));
        });

        var first = await GetAsync("?page=1");
        var second = await GetAsync("?page=2");

        Assert.Equal(50, first.Items.Length);
        Assert.Equal(10, second.Items.Length);
        var ids = first.Items.Concat(second.Items).Select(i => i.Id).ToList();
        Assert.Equal(60, ids.Distinct().Count());
        Assert.Equal(ids.OrderByDescending(i => i), ids);
    }

    [Fact]
    public async Task Hide_bots_leaves_out_bot_entries()
    {
        var issues = Enumerable.Range(1, 2).Select(n => ReadSeed.Issue(RepoA, n)).ToArray();
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(issues);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(issues[0], T0.AddHours(-1), edit: e => e.ActorLogin = "person"),
                ReadSeed.Entry(issues[1], T0.AddHours(-2), actorId: 29139614, edit: e => { e.ActorLogin = "dependabot[bot]"; e.ActorIsBot = true; }));
        });

        var all = await GetAsync();
        var people = await GetAsync("?hideBots=true");

        Assert.Equal(2, all.Total);
        Assert.Equal(["person"], people.Items.Select(i => i.ActorLogin));
        Assert.Equal(1, people.UntriagedCount);
    }

    [Fact]
    public async Task Repo_filter_takes_several_repos()
    {
        var a = ReadSeed.Issue(RepoA, 1);
        var b = ReadSeed.Issue(RepoB, 1);
        var c = ReadSeed.Issue(RepoC, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB, RepoC);
            db.Issues.AddRange(a, b, c);
            db.InboxEntries.AddRange(ReadSeed.Entry(a, T0), ReadSeed.Entry(b, T0), ReadSeed.Entry(c, T0));
        });

        var page = await GetAsync($"?repoIds={RepoA.Id},{RepoC.Id}");

        Assert.Equal(["repo-a", "repo-c"], page.Items.Select(i => i.RepoName).Order());
        Assert.Equal(2, page.UntriagedCount);
        Assert.Equal(3, page.RepoCount);
    }

    [Fact]
    public async Task Owner_is_never_a_first_time_actor()
    {
        var issue = ReadSeed.Issue(RepoA, 1, FakeGitHub.Owner.Id);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.Add(issue);
            db.InboxEntries.Add(ReadSeed.Entry(issue, issue.CreatedAt, FakeGitHub.Owner.Id));
        });

        var page = await GetAsync();

        Assert.False(Assert.Single(page.Items).ActorIsFirstTime);
    }

    [Fact]
    public async Task First_time_actor_is_flagged()
    {
        const long newcomer = 6006;
        const long regular = 7007;
        var first = ReadSeed.Issue(RepoA, 1, regular, i => i.CreatedAt = T0.AddDays(-9));
        var second = ReadSeed.Issue(RepoA, 2, newcomer, i => i.CreatedAt = T0.AddHours(-3));
        var otherRepo = ReadSeed.Issue(RepoB, 1, newcomer, i => i.CreatedAt = T0.AddDays(-20));
        var newcomerComment = ReadSeed.Comment(second, 1, newcomer, "Hello", T0.AddHours(-2));
        var regularComment = ReadSeed.Comment(second, 2, regular, "Me again", T0.AddHours(-1));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(first, second, otherRepo);
            db.Comments.AddRange(newcomerComment, regularComment);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(second, T0.AddHours(-3), newcomer),
                ReadSeed.Entry(second, T0.AddHours(-2), newcomer, newcomerComment),
                ReadSeed.Entry(second, T0.AddHours(-1), regular, regularComment));
        });

        var page = await GetAsync();

        var byTime = page.Items.OrderBy(i => i.OccurredAt).ToList();
        Assert.Equal([true, false, false], byTime.Select(i => i.ActorIsFirstTime));
    }

    [Fact]
    public async Task Comment_entries_carry_a_plain_excerpt_and_issue_entries_none()
    {
        var issue = ReadSeed.Issue(RepoA, 1, edit: i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        var comment = ReadSeed.Comment(issue, 1, 5005, "## Hi\nSee [the docs](https://x.test) and `code`.", T0.AddHours(-1));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.Add(issue);
            db.Comments.Add(comment);
            db.InboxEntries.AddRange(ReadSeed.Entry(issue, T0.AddHours(-2)), ReadSeed.Entry(issue, T0.AddHours(-1), 5005, comment));
        });

        var page = await GetAsync();

        Assert.Equal("Hi See the docs and code.", page.Items[0].Excerpt);
        Assert.Null(page.Items[1].Excerpt);
        Assert.Equal("bug", Assert.Single(page.Items[0].Labels).Name);
    }

    [Fact]
    public async Task Show_filter_keeps_issues_or_comments()
    {
        var issue = ReadSeed.Issue(RepoA, 1);
        var comment = ReadSeed.Comment(issue, 1, 5005, "Hi", T0.AddHours(-1));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.Add(issue);
            db.Comments.Add(comment);
            db.InboxEntries.AddRange(ReadSeed.Entry(issue, T0.AddHours(-2)), ReadSeed.Entry(issue, T0.AddHours(-1), 5005, comment));
        });

        var issues = await GetAsync("?show=issues");
        var comments = await GetAsync("?show=comments");

        Assert.Equal(InboxKind.IssueOpened, Assert.Single(issues.Items).Kind);
        Assert.Equal(InboxKind.CommentCreated, Assert.Single(comments.Items).Kind);
        Assert.Equal(2, issues.UntriagedCount);
    }

    [Fact]
    public async Task Inbox_leaves_out_pull_requests_deleted_issues_and_unlisted_repos()
    {
        var removed = ReadSeed.Repo(800010, "removed", r => r.RemovedAt = T0);
        var archived = ReadSeed.Repo(800011, "archived", r => r.Archived = true);
        var noIssues = ReadSeed.Repo(800012, "no-issues", r => r.HasIssues = false);
        var kept = ReadSeed.Issue(RepoA, 1);
        var pullRequest = ReadSeed.Issue(RepoA, 2, edit: i => i.IsPullRequest = true);
        var deleted = ReadSeed.Issue(RepoA, 3, edit: i => i.DeletedAt = T0);
        var inRemoved = ReadSeed.Issue(removed, 1);
        var inArchived = ReadSeed.Issue(archived, 1);
        var inNoIssues = ReadSeed.Issue(noIssues, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, removed, archived, noIssues);
            db.Issues.AddRange(kept, pullRequest, deleted, inRemoved, inArchived, inNoIssues);
            db.InboxEntries.AddRange(new[] { kept, pullRequest, deleted, inRemoved, inArchived, inNoIssues }.Select(i => ReadSeed.Entry(i, T0)));
        });

        var page = await GetAsync();

        Assert.Equal(kept.Id, Assert.Single(page.Items).IssueId);
        Assert.Equal(1, page.UntriagedCount);
        Assert.Equal(1, page.Total);
        Assert.Equal(1, page.RepoCount);
    }

    [Theory]
    [InlineData("?repoIds=abc")]
    [InlineData("?repoIds=1,,2")]
    [InlineData("?show=everything")]
    [InlineData("?page=0")]
    [InlineData("?page=2147483647")]
    public async Task Bad_query_answers_400(string query)
    {
        using var client = await factory.SignedInClientAsync();

        var response = await client.GetAsync("/api/inbox" + query, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Inbox_needs_a_signed_in_user()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/inbox", Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Triage_marks_entries()
    {
        var issues = Enumerable.Range(1, 2).Select(n => ReadSeed.Issue(RepoA, n)).ToArray();
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(issues);
            db.InboxEntries.AddRange(ReadSeed.Entry(issues[0], T0.AddHours(-1)), ReadSeed.Entry(issues[1], T0.AddHours(-2)));
        });
        var before = await GetAsync();
        var target = before.Items[0];
        using var client = await factory.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/inbox/triage", new { ids = new[] { target.Id } }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var after = await GetAsync();
        Assert.Equal(1, after.UntriagedCount);
        Assert.DoesNotContain(after.Items, i => i.Id == target.Id);
        var withTriaged = await GetAsync("?includeTriaged=true");
        Assert.True(withTriaged.Items.Single(i => i.Id == target.Id).Triaged);
    }

    [Fact]
    public async Task Triage_keeps_the_first_triaged_time()
    {
        var issue = ReadSeed.Issue(RepoA, 1);
        var entry = ReadSeed.Entry(issue, T0.AddHours(-1), edit: e => e.TriagedAt = T0.AddHours(-1));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.Add(issue);
            db.InboxEntries.Add(entry);
        });
        using var client = await factory.SignedInClientAsync();

        await client.PostAsJsonAsync("/api/inbox/triage", new { ids = new[] { entry.Id } }, Ct);

        var triagedAt = await _seed.WithDbAsync(db => Task.FromResult(db.InboxEntries.Single().TriagedAt));
        Assert.Equal(T0.AddHours(-1), triagedAt);
    }

    [Fact]
    public async Task Triage_refuses_more_than_200_ids()
    {
        using var client = await factory.SignedInClientAsync();

        var response = await client.PostAsJsonAsync("/api/inbox/triage", new { ids = Enumerable.Range(1, 201).Select(i => (long)i) }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
