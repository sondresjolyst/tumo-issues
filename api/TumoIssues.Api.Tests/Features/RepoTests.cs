using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Features.Repos;
using TumoIssues.Api.Features.Status;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class RepoTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository RepoA = ReadSeed.Repo(820001, "repo-a");
    private static readonly Repository RepoB = ReadSeed.Repo(820002, "repo-b");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<RepoListDto> ListAsync()
    {
        using var client = await factory.SignedInClientAsync();
        var response = await client.GetAsync("/api/repos", Ct);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RepoListDto>(ReadSeed.Json, Ct))!;
    }

    [Fact]
    public async Task Repo_rows_count_open_untriaged_and_no_reply_without_prs()
    {
        // Open with no reply, 10 days old.
        var noReply = ReadSeed.Issue(RepoA, 1, edit: i => i.LastOtherActivityAt = T0.AddDays(-2));
        // Open and answered after the last activity from others.
        var answered = ReadSeed.Issue(RepoA, 2, edit: i =>
        {
            i.CreatedAt = T0.AddDays(-4);
            i.LastOtherActivityAt = T0.AddDays(-3);
            i.LastOwnerReplyAt = T0.AddDays(-2);
        });
        // The owner opened it, so nobody else has been active.
        var ownIssue = ReadSeed.Issue(RepoA, 3, edit: i =>
        {
            i.CreatedAt = T0.AddDays(-1);
            i.LastOtherActivityAt = IssueWriterSentinel;
        });
        var closed = ReadSeed.Issue(RepoA, 4, edit: i => i.State = IssueState.Closed);
        var pullRequest = ReadSeed.Issue(RepoA, 5, edit: i => i.IsPullRequest = true);
        var deleted = ReadSeed.Issue(RepoA, 6, edit: i => i.DeletedAt = T0);
        var other = ReadSeed.Issue(RepoB, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(noReply, answered, ownIssue, closed, pullRequest, deleted, other);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(noReply, T0),
                ReadSeed.Entry(answered, T0, edit: e => e.TriagedAt = T0),
                ReadSeed.Entry(pullRequest, T0),
                ReadSeed.Entry(deleted, T0),
                ReadSeed.Entry(other, T0));
        });

        var list = await ListAsync();

        var a = list.Rows.Single(r => r.Name == "repo-a");
        Assert.Equal((3, 1, 1), (a.Open, a.Untriaged, a.NoReply));
        Assert.Equal(1, a.OldestOpenNumber);
        Assert.Equal(10, a.OldestOpenDays);
        var b = list.Rows.Single(r => r.Name == "repo-b");
        Assert.Equal((1, 1, 1), (b.Open, b.Untriaged, b.NoReply));
        Assert.Equal(new RepoTotalsDto(4, 2, 2, 2), list.Totals);
    }

    private static readonly DateTimeOffset IssueWriterSentinel = TumoIssues.Api.Sync.IssueWriter.NoOtherActivity;

    [Fact]
    public async Task Repo_without_open_issues_has_no_oldest()
    {
        await _seed.SaveAsync(db => db.Repositories.Add(RepoA));

        var row = Assert.Single((await ListAsync()).Rows);

        Assert.Null(row.OldestOpenNumber);
        Assert.Null(row.OldestOpenDays);
        Assert.Null(row.LastActivityAt);
    }

    [Fact]
    public async Task Removed_repo_is_left_out()
    {
        var removed = ReadSeed.Repo(820010, "removed", r => r.RemovedAt = T0);
        var archived = ReadSeed.Repo(820011, "archived", r => r.Archived = true);
        var noIssues = ReadSeed.Repo(820012, "no-issues", r => r.HasIssues = false);
        var issue = ReadSeed.Issue(removed, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, removed, archived, noIssues);
            db.Issues.Add(issue);
        });

        var list = await ListAsync();

        Assert.Equal(["repo-a"], list.Rows.Select(r => r.Name));
        Assert.Equal(new RepoTotalsDto(0, 0, 0, 1), list.Totals);
    }

    [Fact]
    public async Task Labels_are_read_from_github_and_cached()
    {
        await _seed.SaveAsync(db => db.Repositories.Add(RepoA));
        factory.GitHub.Repos.Add(Gh(RepoA));
        factory.GitHub.Labels[RepoA.FullName] = [new GhLabel("question", "d876e3"), new GhLabel("bug", "d73a4a")];
        using var client = await factory.SignedInClientAsync();

        var first = await client.GetFromJsonAsync<IssueLabelDto[]>($"/api/repos/{RepoA.Id}/labels", ReadSeed.Json, Ct);
        var second = await client.GetFromJsonAsync<IssueLabelDto[]>($"/api/repos/{RepoA.Id}/labels", ReadSeed.Json, Ct);

        Assert.Equal(["bug", "question"], first!.Select(l => l.Name));
        Assert.Equal(first, second);
        Assert.Equal(1, factory.GitHub.Requests.Count(r => r.Path.EndsWith("/labels", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Labels_answer_503_with_a_code_when_github_is_down()
    {
        var repo = ReadSeed.Repo(820020, "down");
        await _seed.SaveAsync(db => db.Repositories.Add(repo));
        factory.GitHub.Repos.Add(Gh(repo));
        factory.GitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ => FakeGitHub.Json(new { message = "Bad gateway" }, HttpStatusCode.BadGateway));
        using var client = await factory.SignedInClientAsync();

        var response = await client.GetAsync($"/api/repos/{repo.Id}/labels", Ct);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("githubUnavailable", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Labels_answer_404_when_the_repo_is_gone_on_github()
    {
        var repo = ReadSeed.Repo(820021, "gone");
        await _seed.SaveAsync(db => db.Repositories.Add(repo));
        factory.GitHub.Repos.Add(Gh(repo));
        factory.GitHub.Map(HttpMethod.Get, "/repos/{owner}/{repo}/labels", _ => FakeGitHub.Json(new { message = "Not Found" }, HttpStatusCode.NotFound));
        using var client = await factory.SignedInClientAsync();

        var response = await client.GetAsync($"/api/repos/{repo.Id}/labels", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Labels_answer_404_for_an_unknown_or_removed_repo()
    {
        var removed = ReadSeed.Repo(820022, "removed", r => r.RemovedAt = T0);
        await _seed.SaveAsync(db => db.Repositories.Add(removed));
        using var client = await factory.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/repos/{removed.Id}/labels", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/repos/1/labels", Ct)).StatusCode);
    }

    [Fact]
    public async Task Status_gives_the_latest_webhook_and_catch_up_across_repos()
    {
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.SyncStates.AddRange(
                new SyncState { RepositoryId = RepoA.Id, LastSyncedAt = T0.AddHours(-3), LastWebhookAt = T0.AddHours(-1) },
                new SyncState { RepositoryId = RepoB.Id, LastSyncedAt = T0.AddHours(-2), LastWebhookAt = null });
        });
        using var client = await factory.SignedInClientAsync();

        var status = await client.GetFromJsonAsync<StatusDto>("/api/status", ReadSeed.Json, Ct);

        Assert.Equal(new StatusDto(T0.AddHours(-1), T0.AddHours(-2)), status);
    }

    [Fact]
    public async Task Status_is_empty_before_any_sync()
    {
        using var client = await factory.SignedInClientAsync();

        var status = await client.GetFromJsonAsync<StatusDto>("/api/status", ReadSeed.Json, Ct);

        Assert.Equal(new StatusDto(null, null), status);
    }

    private static GhRepository Gh(Repository repo) =>
        new(repo.Id, repo.Name, repo.FullName, repo.Private, false, repo.HtmlUrl, new GhRepositoryOwner(FakeGitHub.Owner.Id));
}
