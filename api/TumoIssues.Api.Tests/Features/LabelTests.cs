using System.Net.Http.Json;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Features.Labels;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class LabelTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly Repository RepoA = ReadSeed.Repo(870001, "repo-a");
    private static readonly Repository RepoB = ReadSeed.Repo(870002, "repo-b");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Action<Issue> Labelled(string name, string color) => i => i.Labels = [new IssueLabel { Name = name, Color = color }];

    [Fact]
    public async Task Same_label_in_different_case_is_one_group()
    {
        var inA = ReadSeed.Issue(RepoA, 1, edit: Labelled("Bug", "d73a4a"));
        var inB = ReadSeed.Issue(RepoB, 1, edit: Labelled("bug", "000000"));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(inA, inB);
        });

        using var client = await factory.SignedInClientAsync();
        var groups = (await client.GetFromJsonAsync<LabelGroupDto[]>("/api/labels", ReadSeed.Json, Ct))!;
        var group = Assert.Single(groups);
        Assert.Equal(("Bug", "d73a4a", 2, 2), (group.Name, group.Color, group.Open, group.Repos));

        var list = (await client.GetFromJsonAsync<IssueListDto>("/api/issues?labels=BUG", ReadSeed.Json, Ct))!;
        Assert.Equal([inA.Id, inB.Id], list.Items.Select(i => i.Id).Order());
    }

    [Fact]
    public async Task Label_counts_leave_out_closed_issues_and_pull_requests()
    {
        var open = ReadSeed.Issue(RepoA, 1, edit: Labelled("bug", "d73a4a"));
        var closed = ReadSeed.Issue(RepoA, 2, edit: i =>
        {
            Labelled("bug", "d73a4a")(i);
            Labelled("closed-only", "ffffff")(i);
            i.State = IssueState.Closed;
        });
        var pullRequest = ReadSeed.Issue(RepoA, 3, edit: i =>
        {
            Labelled("pr-only", "ffffff")(i);
            i.IsPullRequest = true;
        });
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(open, closed, pullRequest);
        });

        using var client = await factory.SignedInClientAsync();
        var groups = (await client.GetFromJsonAsync<LabelGroupDto[]>("/api/labels", ReadSeed.Json, Ct))!;
        var group = Assert.Single(groups);
        Assert.Equal(("bug", 1, 1), (group.Name, group.Open, group.Repos));
    }
}
