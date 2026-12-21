using System.Net;
using System.Net.Http.Json;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class IssueListTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository RepoA = ReadSeed.Repo(880001, "repo-a");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task<IssueListDto> ListAsync(string query = "")
    {
        using var client = await factory.SignedInClientAsync();
        return (await client.GetFromJsonAsync<IssueListDto>($"/api/issues{query}", ReadSeed.Json, Ct))!;
    }

    [Fact]
    public async Task Issue_list_filters_by_state_and_pages()
    {
        var open = Enumerable.Range(1, 60)
            .Select(n => ReadSeed.Issue(RepoA, n, edit: i => i.UpdatedAt = T0.AddMinutes(-n))).ToArray();
        var closed = ReadSeed.Issue(RepoA, 100, edit: i => i.State = IssueState.Closed);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(open);
            db.Issues.Add(closed);
        });

        var first = await ListAsync();
        Assert.Equal((60, 1, 50, 50), (first.Total, first.Page, first.PageSize, first.Items.Length));
        Assert.Equal(1, first.Items[0].Number);

        var second = await ListAsync("?page=2");
        Assert.Equal(10, second.Items.Length);
        Assert.Equal(60, second.Items[^1].Number);

        var onlyClosed = await ListAsync("?state=closed");
        Assert.Equal([closed.Id], onlyClosed.Items.Select(i => i.Id));
        Assert.Equal(61, (await ListAsync("?state=all")).Total);
    }

    [Theory]
    [InlineData("state=sideways", "state")]
    [InlineData("page=0", "page")]
    [InlineData("page=2147483647", "page")]
    [InlineData("repoIds=abc", "repoIds")]
    public async Task Bad_query_is_a_validation_problem(string query, string key)
    {
        using var client = await factory.SignedInClientAsync();
        var response = await client.GetAsync($"/api/issues?{query}", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{key}\"", await response.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Issue_list_counts_untriaged_entries()
    {
        var busy = ReadSeed.Issue(RepoA, 1);
        var c1 = ReadSeed.Comment(busy, 1, 5005, "a", T0.AddMinutes(1));
        var c2 = ReadSeed.Comment(busy, 2, 5005, "b", T0.AddMinutes(2));
        var c3 = ReadSeed.Comment(busy, 3, 9009, "c", T0.AddMinutes(3));
        var quiet = ReadSeed.Issue(RepoA, 2, edit: i => i.UpdatedAt = T0.AddDays(-20));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(busy, quiet);
            db.PlanItems.Add(new PlanItem { IssueId = busy.Id, ColumnId = 2, Priority = Priority.High, Rank = "k" });
            db.HiddenBots.Add(new HiddenBot { ActorId = 9009, Login = "bot[bot]" });
            db.Comments.AddRange(c1, c2, c3);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(busy, T0),
                ReadSeed.Entry(busy, T0.AddMinutes(1), comment: c1),
                ReadSeed.Entry(busy, T0.AddMinutes(2), comment: c2, edit: e => e.TriagedAt = T0),
                ReadSeed.Entry(busy, T0.AddMinutes(3), actorId: 9009, comment: c3));
        });

        var list = await ListAsync();
        var row = list.Items[0];
        Assert.Equal((busy.Id, 2, (long?)2, (Priority?)Priority.High), (row.Id, row.Untriaged, row.ColumnId, row.Priority));
        var other = list.Items[1];
        Assert.Equal((quiet.Id, 0, (long?)null, (Priority?)null), (other.Id, other.Untriaged, other.ColumnId, other.Priority));
    }
}
