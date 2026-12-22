using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Inbox;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Features.Mcp;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Mcp;

public sealed class ReadToolsTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const long Next = 2;

    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository RepoA = ReadSeed.Repo(860001, "repo-a");
    private static readonly Repository RepoB = ReadSeed.Repo(860002, "repo-b");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Runs a tool on a fresh scope, as the MCP server does for each call.</summary>
    private async Task<CallToolResult> CallAsync(Func<ReadTools, Task<CallToolResult>> call)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await call(ActivatorUtilities.CreateInstance<ReadTools>(scope.ServiceProvider));
    }

    private static string Text(CallToolResult result) => Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    private static T Value<T>(CallToolResult result)
    {
        Assert.NotEqual(true, result.IsError);
        return JsonSerializer.Deserialize<T>(Text(result), ReadSeed.Json)!;
    }

    private static string Error(CallToolResult result)
    {
        Assert.True(result.IsError);
        return Text(result);
    }

    private async Task<T> GetAsync<T>(string url)
    {
        using var client = await factory.SignedInClientAsync();
        return (await client.GetFromJsonAsync<T>(url, ReadSeed.Json, Ct))!;
    }

    private static IssueLabel Label(string name) => new() { Name = name, Color = "d73a4a" };

    [Fact]
    public async Task Inbox_and_issue_lists_match_the_pages()
    {
        var loginBug = ReadSeed.Issue(RepoA, 1, edit: i => { i.Title = "Login fails"; i.Labels = [Label("bug")]; });
        var loginIdea = ReadSeed.Issue(RepoA, 2, edit: i => { i.Title = "Login with passkeys"; i.Labels = [Label("idea")]; });
        var otherBug = ReadSeed.Issue(RepoA, 3, edit: i => { i.Title = "Crash on save"; i.Labels = [Label("Bug")]; });
        var otherRepo = ReadSeed.Issue(RepoB, 4, edit: i => { i.Title = "Login is slow"; i.Labels = [Label("bug")]; });
        var comment = ReadSeed.Comment(loginBug, 1, 5005, "Same here", T0.AddHours(-1));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(loginBug, loginIdea, otherBug, otherRepo);
            db.Comments.Add(comment);
            db.InboxEntries.AddRange(
                ReadSeed.Entry(loginBug, T0.AddHours(-3)),
                ReadSeed.Entry(loginBug, T0.AddHours(-1), comment: comment),
                ReadSeed.Entry(loginIdea, T0.AddHours(-2), edit: e => e.TriagedAt = T0),
                ReadSeed.Entry(otherRepo, T0.AddHours(-4)));
        });

        var inboxPage = await GetAsync<InboxPageDto>($"/api/inbox?repoIds={RepoA.Id}&includeTriaged=true");
        var inboxTool = Value<InboxPageDto>(await CallAsync(t => t.ListInbox([RepoA.Id], includeTriaged: true, ct: Ct)));
        var listPage = await GetAsync<IssueListDto>($"/api/issues?repoIds={RepoA.Id}&labels=bug&q=login");
        var listTool = Value<IssueListDto>(await CallAsync(t => t.ListIssues([RepoA.Id], ["bug"], "login", ct: Ct)));

        Assert.Equal(3, inboxPage.Items.Length);
        Assert.Equal(inboxPage.Items.Select(i => (i.Id, i.Triaged)), inboxTool.Items.Select(i => (i.Id, i.Triaged)));
        Assert.Equal((inboxPage.Total, inboxPage.UntriagedCount), (inboxTool.Total, inboxTool.UntriagedCount));
        Assert.Equal([loginBug.Id], listPage.Items.Select(i => i.Id));
        Assert.Equal(listPage.Items.Select(i => i.Id), listTool.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task Get_issue_pages_comments_newest_first()
    {
        var issue = ReadSeed.Issue(RepoA, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.Add(issue);
            db.Comments.AddRange(Enumerable.Range(1, 120).Select(n => ReadSeed.Comment(issue, n, 5005, $"comment {n}", T0.AddMinutes(n - 200))));
        });

        var newest = Value<IssueDetailDto>(await CallAsync(t => t.GetIssue(issue.Id, ct: Ct)));
        var oldest = Value<IssueDetailDto>(await CallAsync(t => t.GetIssue(issue.Id, 50, 100, Ct)));

        Assert.Equal(120, newest.CommentCount);
        Assert.Equal(Enumerable.Range(71, 50).Reverse().Select(n => $"comment {n}"), newest.Comments.Select(c => c.Body));
        Assert.Equal(Enumerable.Range(1, 20).Reverse().Select(n => $"comment {n}"), oldest.Comments.Select(c => c.Body));
    }

    [Fact]
    public async Task Get_issue_shortens_a_very_large_issue_instead_of_refusing_it()
    {
        const string Shortened = "[shortened, read the issue on GitHub for the full text]";
        var issue = ReadSeed.Issue(RepoA, 1, edit: i => i.Body = new string('ø', 60_000));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.Add(issue);
            db.Comments.Add(ReadSeed.Comment(issue, 1, 5005, new string('å', 60_000), T0));
        });

        var result = await CallAsync(t => t.GetIssue(issue.Id, 1, ct: Ct));

        var detail = Value<IssueDetailDto>(result);
        Assert.InRange(System.Text.Encoding.UTF8.GetByteCount(Text(result)), 1, ToolResults.MaxBytes);
        Assert.Contains("øøø", Text(result), StringComparison.Ordinal);
        Assert.Equal(issue.HtmlUrl, detail.HtmlUrl);
        Assert.EndsWith(Shortened, detail.Body, StringComparison.Ordinal);
        Assert.EndsWith(Shortened, Assert.Single(detail.Comments).Body, StringComparison.Ordinal);
        Assert.All([detail.Body, detail.Comments[0].Body], body => Assert.InRange(body.Length, 20_000, 59_999));
    }

    [Fact]
    public async Task Too_large_results_answer_an_error_not_a_truncated_json()
    {
        var issues = Enumerable.Range(1, 120).Select(n => ReadSeed.Issue(RepoA, n, edit: i => i.Title = new string('x', 1000))).ToArray();
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(issues);
            db.PlanItems.AddRange(issues.Select(i => new PlanItem { IssueId = i.Id, ColumnId = Next, Rank = $"V{i.Number:D3}" }));
        });

        var result = await CallAsync(t => t.GetBoard(ct: Ct));

        Assert.Equal("The board is too large. Filter it by repoIds or labels.", Error(result));
    }

    [Fact]
    public async Task Pull_requests_and_deleted_issues_are_not_found()
    {
        var pull = ReadSeed.Issue(RepoA, 1, edit: i => i.IsPullRequest = true);
        var deleted = ReadSeed.Issue(RepoA, 2, edit: i => i.DeletedAt = T0);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(pull, deleted);
        });

        foreach (var id in new[] { pull.Id, deleted.Id })
            Assert.Equal("No issue with that ID. Pull requests and deleted issues are not shown.", Error(await CallAsync(t => t.GetIssue(id, ct: Ct))));
    }

    [Fact]
    public async Task Invalid_filters_name_the_field()
    {
        var repoIds = Enumerable.Range(1, 201).Select(n => (long)n).ToArray();

        var issues = await CallAsync(t => t.ListIssues(repoIds, ct: Ct));
        var inbox = await CallAsync(t => t.ListInbox(repoIds, ct: Ct));

        Assert.Contains("repoIds: At most 200 repositories.", Error(issues).Split('\n'));
        Assert.Equal("repoIds: At most 200 repositories.", Error(inbox));
    }
}
