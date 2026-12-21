using System.Net.Http.Json;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class ColumnTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Columns_come_in_order_and_count_only_listed_issues()
    {
        var repo = ReadSeed.Repo(830001, "repo-a");
        var removed = ReadSeed.Repo(830002, "gone", r => r.RemovedAt = ReadSeed.T0);
        var open = ReadSeed.Issue(repo, 1);
        var pull = ReadSeed.Issue(repo, 2, edit: i => i.IsPullRequest = true);
        var deleted = ReadSeed.Issue(repo, 3, edit: i => i.DeletedAt = ReadSeed.T0);
        var inRemoved = ReadSeed.Issue(removed, 1);
        var ranks = RankKeys.Sequence(4);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(repo, removed);
            db.Issues.AddRange(open, pull, deleted, inRemoved);
            db.PlanItems.AddRange(
                new PlanItem { IssueId = open.Id, ColumnId = 2, Rank = ranks[0] },
                new PlanItem { IssueId = pull.Id, ColumnId = 2, Rank = ranks[1] },
                new PlanItem { IssueId = deleted.Id, ColumnId = 2, Rank = ranks[2] },
                new PlanItem { IssueId = inRemoved.Id, ColumnId = 2, Rank = ranks[3] });
        });
        using var client = await factory.SignedInClientAsync();

        var columns = (await client.GetFromJsonAsync<BoardColumnDto[]>("/api/board/columns", ReadSeed.Json, Ct))!;

        Assert.Equal(["Inbox", "Next", "Doing", "Done"], columns.Select(c => c.Name));
        Assert.Equal([BoardColumnRole.Inbox, BoardColumnRole.None, BoardColumnRole.None, BoardColumnRole.Done], columns.Select(c => c.Role));
        Assert.Equal([0, 1, 0, 0], columns.Select(c => c.CardCount));
    }
}
