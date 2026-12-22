using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Issues;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class BoardTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const long Inbox = 1;
    private const long Next = 2;
    private const long Doing = 3;
    private const long Done = 4;

    private static readonly DateTimeOffset T0 = ReadSeed.T0;
    private static readonly Repository RepoA = ReadSeed.Repo(850001, "repo-a");
    private static readonly Repository RepoB = ReadSeed.Repo(850002, "repo-b");

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await _seed.ResetAsync();

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static PlanItem Plan(Issue issue, long columnId, string rank) => new() { IssueId = issue.Id, ColumnId = columnId, Rank = rank };

    private async Task<BoardDto> BoardAsync(string query = "")
    {
        using var client = await factory.SignedInClientAsync();
        return (await client.GetFromJsonAsync<BoardDto>($"/api/board{query}", ReadSeed.Json, Ct))!;
    }

    private async Task<HttpResponseMessage> MoveAsync(long issueId, long columnId, long? aboveIssueId, long? belowIssueId)
    {
        using var client = await factory.SignedInClientAsync();
        return await client.PutAsJsonAsync($"/api/board/cards/{issueId}", new { columnId, aboveIssueId, belowIssueId }, Ct);
    }

    private Task<PlanItem[]> PlansAsync(long columnId) => _seed.WithDbAsync(db =>
        db.PlanItems.AsNoTracking().Where(p => p.ColumnId == columnId).OrderBy(p => p.Rank).ThenBy(p => p.IssueId).ToArrayAsync(Ct));

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ReadSeed.Json, Ct))?.GetValueOrDefault("code");

    [Fact]
    public async Task Board_lists_columns_in_order_with_cards_by_rank()
    {
        var first = ReadSeed.Issue(RepoA, 1, edit: i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        var second = ReadSeed.Issue(RepoA, 2);
        var third = ReadSeed.Issue(RepoB, 3);
        var unplanned = ReadSeed.Issue(RepoA, 4);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(first, second, third, unplanned);
            db.PlanItems.AddRange(Plan(first, Next, "k"), Plan(second, Next, "c"), Plan(third, Inbox, "V"));
        });

        var board = await BoardAsync();

        Assert.Equal(["Inbox", "Next", "Doing", "Done"], board.Columns.Select(c => c.Name));
        Assert.Equal([Inbox, Next, Doing, Done], board.Columns.Select(c => c.Id));
        var next = board.Columns[1];
        Assert.Equal([second.Id, first.Id], next.Cards.Select(c => c.IssueId));
        Assert.Equal(2, next.Total);
        var card = next.Cards[1];
        Assert.Equal((RepoA.Id, "repo-a", 1, "Issue 1", IssueState.Open, Priority.Normal, "k"), (card.RepositoryId, card.RepoName, card.Number, card.Title, card.State, card.Priority, card.Rank));
        Assert.Equal("bug", Assert.Single(card.Labels).Name);
        Assert.Equal((3, 2), (board.OpenCount, board.RepoCount));
    }

    [Fact]
    public async Task Board_leaves_out_pull_requests_and_old_closed_issues()
    {
        factory.Clock.Now = T0;
        var pull = ReadSeed.Issue(RepoA, 1, edit: i => i.IsPullRequest = true);
        var closedLongAgo = ReadSeed.Issue(RepoA, 2, edit: i => (i.State, i.ClosedAt) = (IssueState.Closed, T0.AddDays(-15)));
        var closedLately = ReadSeed.Issue(RepoA, 3, edit: i => (i.State, i.ClosedAt) = (IssueState.Closed, T0.AddDays(-2)));
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(pull, closedLongAgo, closedLately);
            db.PlanItems.AddRange(Plan(pull, Next, "V"), Plan(closedLongAgo, Done, "V"), Plan(closedLately, Done, "k"));
        });

        var board = await BoardAsync();

        Assert.Empty(board.Columns[1].Cards);
        Assert.Equal([closedLately.Id], board.Columns[3].Cards.Select(c => c.IssueId));
        Assert.Equal((0, 0), (board.OpenCount, board.RepoCount));
    }

    [Fact]
    public async Task Board_card_shows_pr_progress_while_a_linked_pr_is_open()
    {
        var partly = ReadSeed.Issue(RepoA, 1);
        var allMerged = ReadSeed.Issue(RepoA, 2);
        var noPull = ReadSeed.Issue(RepoA, 3);
        var onlyClosed = ReadSeed.Issue(RepoA, 4);
        var mergedPull = ReadSeed.Issue(RepoA, 11, edit: i => (i.IsPullRequest, i.State, i.MergedAt) = (true, IssueState.Closed, T0));
        var openPull = ReadSeed.Issue(RepoA, 12, edit: i => i.IsPullRequest = true);
        var closedPull = ReadSeed.Issue(RepoA, 13, edit: i => (i.IsPullRequest, i.State) = (true, IssueState.Closed));
        PullRequestLink Link(int pull, int issue) => new() { RepositoryId = RepoA.Id, PullRequestNumber = pull, IssueNumber = issue };
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(partly, allMerged, noPull, onlyClosed, mergedPull, openPull, closedPull);
            db.PlanItems.AddRange(Plan(partly, Next, "a"), Plan(allMerged, Next, "b"), Plan(noPull, Next, "c"), Plan(onlyClosed, Next, "d"));
            db.PullRequestLinks.AddRange(Link(11, 1), Link(12, 1), Link(13, 1), Link(11, 2), Link(13, 4));
        });

        var board = await BoardAsync();

        var cards = board.Columns[1].Cards.ToDictionary(c => c.Number);
        Assert.Equal(new PullRequestProgressDto(1, 2), cards[1].PullRequests);
        Assert.Null(cards[2].PullRequests);
        Assert.Null(cards[3].PullRequests);
        Assert.Null(cards[4].PullRequests);
    }

    [Fact]
    public async Task Board_filters_by_repos_labels_and_text()
    {
        var offline = ReadSeed.Issue(RepoA, 1, edit: i => (i.Title, i.Labels) = ("Works OFFLINE mode now", [new IssueLabel { Name = "Bug", Color = "d73a4a" }]));
        var customer = ReadSeed.Issue(RepoA, 2, edit: i => i.Labels = [new IssueLabel { Name = "customer", Color = "0e8a16" }]);
        var plain = ReadSeed.Issue(RepoA, 212);
        var otherRepo = ReadSeed.Issue(RepoB, 4, edit: i => i.Labels = [new IssueLabel { Name = "bug", Color = "d73a4a" }]);
        var underscore = ReadSeed.Issue(RepoA, 5, edit: i => i.Title = "offline_mode");
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(offline, customer, plain, otherRepo, underscore);
            db.PlanItems.AddRange(Plan(offline, Inbox, "c"), Plan(customer, Inbox, "k"), Plan(plain, Inbox, "r"), Plan(otherRepo, Inbox, "x"), Plan(underscore, Inbox, "y"));
        });

        static long[] Ids(BoardDto board) => board.Columns[0].Cards.Select(c => c.IssueId).ToArray();

        Assert.Equal([offline.Id, customer.Id, plain.Id, underscore.Id], Ids(await BoardAsync($"?repoIds={RepoA.Id}")));
        Assert.Equal([offline.Id, customer.Id, otherRepo.Id], Ids(await BoardAsync("?labels=bug&labels=customer")));
        Assert.Equal([offline.Id, underscore.Id], Ids(await BoardAsync("?q=offline")));
        Assert.Equal([underscore.Id], Ids(await BoardAsync("?q=e_m")));
        Assert.Equal([plain.Id], Ids(await BoardAsync("?q=%23212")));
        var filtered = await BoardAsync($"?repoIds={RepoA.Id}&labels=bug");
        Assert.Equal([offline.Id], Ids(filtered));
        Assert.Equal((1, 1), (filtered.OpenCount, filtered.RepoCount));
    }

    [Fact]
    public async Task Label_with_a_comma_filters_as_one_label()
    {
        var both = ReadSeed.Issue(RepoA, 1, edit: i => i.Labels = [new IssueLabel { Name = "needs info, urgent", Color = "d73a4a" }]);
        var urgent = ReadSeed.Issue(RepoA, 2, edit: i => i.Labels = [new IssueLabel { Name = "urgent", Color = "d73a4a" }]);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(both, urgent);
            db.PlanItems.AddRange(Plan(both, Inbox, "c"), Plan(urgent, Inbox, "k"));
        });

        // The app encodes the comma once per value, as the query string carries it.
        var board = await BoardAsync($"?labels={Uri.EscapeDataString("needs info, urgent")}");

        Assert.Equal([both.Id], board.Columns[0].Cards.Select(c => c.IssueId));
    }

    [Fact]
    public async Task Board_hides_bot_authored_issues_on_request()
    {
        var byBot = ReadSeed.Issue(RepoA, 1, 9001, i => (i.AuthorIsBot, i.AuthorLogin) = (true, "renovate[bot]"));
        var byPerson = ReadSeed.Issue(RepoA, 2);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(byBot, byPerson);
            db.PlanItems.AddRange(Plan(byBot, Inbox, "c"), Plan(byPerson, Inbox, "k"));
        });

        Assert.Equal([byBot.Id, byPerson.Id], (await BoardAsync()).Columns[0].Cards.Select(c => c.IssueId));
        Assert.Equal([byPerson.Id], (await BoardAsync("?hideBots=true")).Columns[0].Cards.Select(c => c.IssueId));
    }

    [Fact]
    public async Task Too_many_repos_or_labels_are_refused()
    {
        using var client = await factory.SignedInClientAsync();
        var repoIds = string.Join('&', Enumerable.Range(1, 201).Select(n => $"repoIds={n}"));
        var labels = string.Join('&', Enumerable.Range(1, 51).Select(n => $"labels=l{n}"));

        var tooManyRepos = await client.GetAsync($"/api/board?{repoIds}", Ct);
        var tooManyLabels = await client.GetAsync($"/api/board?{labels}", Ct);
        var notAnId = await client.GetAsync("/api/board?repoIds=abc", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, tooManyRepos.StatusCode);
        Assert.Contains("\"repoIds\"", await tooManyRepos.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, tooManyLabels.StatusCode);
        Assert.Contains("\"labels\"", await tooManyLabels.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, notAnId.StatusCode);
    }

    [Fact]
    public async Task Move_between_two_cards_lands_between_them()
    {
        var above = ReadSeed.Issue(RepoA, 1);
        var below = ReadSeed.Issue(RepoA, 2);
        var moving = ReadSeed.Issue(RepoA, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(above, below, moving);
            db.PlanItems.AddRange(Plan(above, Next, "c"), Plan(below, Next, "k"), Plan(moving, Inbox, "V"));
        });

        var response = await MoveAsync(moving.Id, Next, above.Id, below.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<PlanDto>(ReadSeed.Json, Ct))!;
        Assert.Equal(Next, plan.ColumnId);
        Assert.Equal([above.Id, moving.Id, below.Id], (await PlansAsync(Next)).Select(p => p.IssueId));
    }

    [Fact]
    public async Task Move_to_the_end_of_another_column()
    {
        var last = ReadSeed.Issue(RepoA, 1);
        var moving = ReadSeed.Issue(RepoA, 2);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(last, moving);
            db.PlanItems.AddRange(Plan(last, Doing, "V"), new PlanItem { IssueId = moving.Id, ColumnId = Next, PreviousColumnId = Doing, Rank = "V" });
        });

        var response = await MoveAsync(moving.Id, Doing, last.Id, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plan = (await response.Content.ReadFromJsonAsync<PlanDto>(ReadSeed.Json, Ct))!;
        Assert.Equal((Doing, (long?)null), (plan.ColumnId, plan.PreviousColumnId));
        Assert.Equal([last.Id, moving.Id], (await PlansAsync(Doing)).Select(p => p.IssueId));
    }

    [Fact]
    public async Task Move_of_an_unplanned_issue_creates_its_plan_at_the_drop_spot()
    {
        var above = ReadSeed.Issue(RepoA, 1);
        var below = ReadSeed.Issue(RepoA, 2);
        var unplanned = ReadSeed.Issue(RepoA, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(above, below, unplanned);
            db.PlanItems.AddRange(Plan(above, Next, "c"), Plan(below, Next, "k"));
        });

        var response = await MoveAsync(unplanned.Id, Next, above.Id, below.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([above.Id, unplanned.Id, below.Id], (await PlansAsync(Next)).Select(p => p.IssueId));
    }

    [Fact]
    public async Task Move_on_a_filtered_board_lands_between_the_visible_cards()
    {
        // The filter hides the middle card, so the owner drops between the two cards around it.
        var above = ReadSeed.Issue(RepoA, 1);
        var hidden = ReadSeed.Issue(RepoB, 2);
        var below = ReadSeed.Issue(RepoA, 3);
        var moving = ReadSeed.Issue(RepoA, 4);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(above, hidden, below, moving);
            db.PlanItems.AddRange(Plan(above, Next, "c"), Plan(hidden, Next, "g"), Plan(below, Next, "k"), Plan(moving, Inbox, "V"));
        });

        var response = await MoveAsync(moving.Id, Next, above.Id, below.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var order = (await PlansAsync(Next)).Select(p => p.IssueId).ToArray();
        Assert.True(Array.IndexOf(order, above.Id) < Array.IndexOf(order, moving.Id) && Array.IndexOf(order, moving.Id) < Array.IndexOf(order, below.Id));
    }

    [Fact]
    public async Task Move_to_the_top_goes_above_cards_a_filter_hides()
    {
        // A folded column shows no cards, and a filter can hide the first ones, so the board asks for the top.
        var hidden = ReadSeed.Issue(RepoB, 1);
        var shown = ReadSeed.Issue(RepoA, 2);
        var moving = ReadSeed.Issue(RepoA, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.AddRange(RepoA, RepoB);
            db.Issues.AddRange(hidden, shown, moving);
            db.PlanItems.AddRange(Plan(hidden, Next, "c"), Plan(shown, Next, "k"), Plan(moving, Inbox, "V"));
        });

        using var client = await factory.SignedInClientAsync();
        var response = await client.PutAsJsonAsync($"/api/board/cards/{moving.Id}", new { columnId = Next, aboveIssueId = (long?)null, belowIssueId = (long?)null, top = true }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([moving.Id, hidden.Id, shown.Id], (await PlansAsync(Next)).Select(p => p.IssueId));
    }

    [Fact]
    public async Task Stale_neighbours_give_board_conflict()
    {
        var nowDone = ReadSeed.Issue(RepoA, 1);
        var below = ReadSeed.Issue(RepoA, 2);
        var moving = ReadSeed.Issue(RepoA, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(nowDone, below, moving);
            db.PlanItems.AddRange(Plan(nowDone, Done, "c"), Plan(below, Next, "k"), Plan(moving, Inbox, "V"));
        });

        var response = await MoveAsync(moving.Id, Next, nowDone.Id, below.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("boardConflict", await CodeOfAsync(response));
        var plan = Assert.Single(await PlansAsync(Inbox));
        Assert.Equal((moving.Id, "V"), (plan.IssueId, plan.Rank));
    }

    [Fact]
    public async Task Equal_ranks_are_rebalanced_before_the_move()
    {
        var above = ReadSeed.Issue(RepoA, 1);
        var below = ReadSeed.Issue(RepoA, 2);
        var moving = ReadSeed.Issue(RepoA, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(above, below, moving);
            db.PlanItems.AddRange(Plan(above, Next, "V"), Plan(below, Next, "V"), Plan(moving, Inbox, "V"));
        });

        var response = await MoveAsync(moving.Id, Next, above.Id, below.Id);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var plans = await PlansAsync(Next);
        Assert.Equal([above.Id, moving.Id, below.Id], plans.Select(p => p.IssueId));
        Assert.True(string.CompareOrdinal(plans[0].Rank, plans[1].Rank) < 0 && string.CompareOrdinal(plans[1].Rank, plans[2].Rank) < 0);
    }

    [Fact]
    public async Task Crossed_neighbours_give_board_conflict()
    {
        var first = ReadSeed.Issue(RepoA, 1);
        var second = ReadSeed.Issue(RepoA, 2);
        var moving = ReadSeed.Issue(RepoA, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(first, second, moving);
            db.PlanItems.AddRange(Plan(first, Next, "c"), Plan(second, Next, "k"), Plan(moving, Inbox, "V"));
        });

        var response = await MoveAsync(moving.Id, Next, second.Id, first.Id);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("boardConflict", await CodeOfAsync(response));
        Assert.Equal((moving.Id, "V"), (await PlansAsync(Inbox)).Select(p => (p.IssueId, p.Rank)).Single());
    }

    [Fact]
    public async Task Move_of_a_pull_request_or_to_an_unknown_column_is_not_found()
    {
        var pull = ReadSeed.Issue(RepoA, 1, edit: i => i.IsPullRequest = true);
        var issue = ReadSeed.Issue(RepoA, 2);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(RepoA);
            db.Issues.AddRange(pull, issue);
        });

        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(pull.Id, Next, null, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await MoveAsync(issue.Id, 999, null, null)).StatusCode);
    }
}
