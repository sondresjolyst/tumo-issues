using System.Net;
using System.Net.Http.Json;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class IssueReadTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository Repo = ReadSeed.Repo(810001, "repo-a");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<HttpResponseMessage> GetAsync(long id)
    {
        using var client = await factory.SignedInClientAsync();
        return await client.GetAsync($"/api/issues/{id}", Ct);
    }

    [Fact]
    public async Task Issue_detail_has_comments_in_order_labels_and_plan()
    {
        var issue = ReadSeed.Issue(Repo, 1, edit: i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.Add(issue);
            db.Comments.AddRange(
                ReadSeed.Comment(issue, 2, 5005, "second", T0.AddHours(-1)),
                ReadSeed.Comment(issue, 1, 5005, "first", T0.AddHours(-2)));
            db.PlanItems.Add(new PlanItem { IssueId = issue.Id, ColumnId = 2, Priority = Priority.High, Rank = "V", Note = "soon" });
        });

        var response = await GetAsync(issue.Id);

        var detail = (await response.Content.ReadFromJsonAsync<IssueDetailDto>(ReadSeed.Json, Ct))!;
        Assert.Equal(["first", "second"], detail.Comments.Select(c => c.Body));
        Assert.Equal("repo-a", detail.RepoName);
        Assert.Equal(Repo.Id, detail.RepositoryId);
        Assert.Equal(IssueState.Open, detail.State);
        Assert.Equal("bug", Assert.Single(detail.Labels).Name);
        Assert.Equal((2L, Priority.High, "soon"), (detail.Plan!.ColumnId, detail.Plan.Priority, detail.Plan.Note));
    }

    [Fact]
    public async Task Issue_detail_lists_linked_pull_requests_with_state()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        var open = ReadSeed.Issue(Repo, 12, 6006, i => i.IsPullRequest = true);
        var merged = ReadSeed.Issue(Repo, 11, 6007, i =>
        {
            i.IsPullRequest = true;
            i.State = IssueState.Closed;
            i.MergedAt = T0;
        });
        var closed = ReadSeed.Issue(Repo, 13, 6008, i =>
        {
            i.IsPullRequest = true;
            i.State = IssueState.Closed;
        });
        var unrelated = ReadSeed.Issue(Repo, 14, 6009, i => i.IsPullRequest = true);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.AddRange(issue, open, merged, closed, unrelated);
            db.PullRequestLinks.AddRange(
                new PullRequestLink { RepositoryId = Repo.Id, PullRequestNumber = 12, IssueNumber = 1 },
                new PullRequestLink { RepositoryId = Repo.Id, PullRequestNumber = 11, IssueNumber = 1 },
                new PullRequestLink { RepositoryId = Repo.Id, PullRequestNumber = 13, IssueNumber = 1 },
                new PullRequestLink { RepositoryId = Repo.Id, PullRequestNumber = 15, IssueNumber = 1 },
                new PullRequestLink { RepositoryId = Repo.Id, PullRequestNumber = 14, IssueNumber = 2 });
        });

        var response = await GetAsync(issue.Id);

        var detail = (await response.Content.ReadFromJsonAsync<IssueDetailDto>(ReadSeed.Json, Ct))!;
        Assert.Equal(
            [(11, "merged", "user6007"), (12, "open", "user6006"), (13, "closed", "user6008")],
            detail.LinkedPullRequests.Select(p => (p.Number, p.State, p.AuthorLogin)));
        Assert.Equal(("Issue 11", merged.HtmlUrl), (detail.LinkedPullRequests[0].Title, detail.LinkedPullRequests[0].HtmlUrl));
    }

    [Fact]
    public async Task Issue_detail_has_no_plan_before_planning()
    {
        var issue = ReadSeed.Issue(Repo, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.Add(issue);
        });

        var response = await GetAsync(issue.Id);

        var detail = (await response.Content.ReadFromJsonAsync<IssueDetailDto>(ReadSeed.Json, Ct))!;
        Assert.Null(detail.Plan);
    }

    [Fact]
    public async Task Issue_detail_is_404_for_a_pull_request()
    {
        var pullRequest = ReadSeed.Issue(Repo, 1, edit: i => i.IsPullRequest = true);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.Add(pullRequest);
        });

        var response = await GetAsync(pullRequest.Id);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Issue_detail_is_404_for_a_deleted_issue_and_a_removed_repo()
    {
        var removed = ReadSeed.Repo(810002, "removed", r => r.RemovedAt = T0);
        var deleted = ReadSeed.Issue(Repo, 1, edit: i => i.DeletedAt = T0);
        var inRemoved = ReadSeed.Issue(removed, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(Repo, removed);
            db.Issues.AddRange(deleted, inRemoved);
        });

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(deleted.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(inRemoved.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(999)).StatusCode);
    }
}
