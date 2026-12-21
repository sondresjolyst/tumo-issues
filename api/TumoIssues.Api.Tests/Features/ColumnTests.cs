using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class ColumnTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _seed.ResetAsync();
        // Other tests of this class add, rename and delete columns, so every test starts from the four seeded ones.
        await _seed.WithDbAsync(async db =>
        {
            await db.Database.ExecuteSqlRawAsync(
                "DELETE FROM \"Rules\" WHERE NOT \"IsBuiltIn\"; DELETE FROM \"BoardColumns\"; INSERT INTO \"BoardColumns\" (\"Id\", \"Name\", \"Position\", \"Role\") VALUES (1, 'Inbox', 0, 'Inbox'), (2, 'Next', 1, 'None'), (3, 'Doing', 2, 'None'), (4, 'Done', 3, 'Done')",
                Ct);
            return 0;
        });
    }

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

    [Fact]
    public async Task Done_counts_only_recently_closed_issues_like_the_board()
    {
        var repo = ReadSeed.Repo(830011, "repo-b");
        var recent = ReadSeed.Issue(repo, 1, edit: i => { i.State = IssueState.Closed; i.ClosedAt = DateTimeOffset.UtcNow.AddDays(-1); });
        var old = ReadSeed.Issue(repo, 2, edit: i => { i.State = IssueState.Closed; i.ClosedAt = DateTimeOffset.UtcNow.AddDays(-30); });
        var ranks = RankKeys.Sequence(2);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(repo);
            db.Issues.AddRange(recent, old);
            db.PlanItems.AddRange(
                new PlanItem { IssueId = recent.Id, ColumnId = 4, Rank = ranks[0] },
                new PlanItem { IssueId = old.Id, ColumnId = 4, Rank = ranks[1] });
        });
        using var client = await factory.SignedInClientAsync();

        var columns = await ColumnsAsync(client);

        Assert.Equal(1, columns.Single(c => c.Id == 4).CardCount);
    }

    private const long WebhookIssueId = 3100000042;

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(ReadSeed.Json, Ct))?.GetValueOrDefault("code");

    private static async Task<BoardColumnDto[]> ColumnsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<BoardColumnDto[]>("/api/board/columns", ReadSeed.Json, Ct))!;

    private static Task<HttpResponseMessage> PostColumnAsync(HttpClient client, string name) =>
        client.PostAsJsonAsync("/api/board/columns", new { name }, Ct);

    [Fact]
    public async Task New_column_goes_before_done()
    {
        using var client = await factory.SignedInClientAsync();

        var response = await PostColumnAsync(client, "  Review  ");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<BoardColumnDto>(ReadSeed.Json, Ct))!;
        Assert.Equal(("Review", BoardColumnRole.None, 3, 0), (created.Name, created.Role, created.Position, created.CardCount));
        Assert.True(created.Id > 4);
        var columns = await ColumnsAsync(client);
        Assert.Equal(["Inbox", "Next", "Doing", "Review", "Done"], columns.Select(c => c.Name));
        Assert.Equal([0, 1, 2, 3, 4], columns.Select(c => c.Position));
    }

    [Fact]
    public async Task Name_taken_ignoring_case_is_refused()
    {
        using var client = await factory.SignedInClientAsync();

        var created = await PostColumnAsync(client, "next");
        var renamed = await client.PutAsJsonAsync("/api/board/columns/3", new { name = "NEXT" }, Ct);

        Assert.Equal(HttpStatusCode.Conflict, created.StatusCode);
        Assert.Equal("columnNameTaken", await CodeOfAsync(created));
        Assert.Equal(HttpStatusCode.Conflict, renamed.StatusCode);
        Assert.Equal("columnNameTaken", await CodeOfAsync(renamed));
        Assert.Equal(4, (await ColumnsAsync(client)).Length);
    }

    [Fact]
    public async Task Rename_keeps_the_column_and_unknown_is_not_found()
    {
        using var client = await factory.SignedInClientAsync();

        var renamed = await client.PutAsJsonAsync("/api/board/columns/3", new { name = " Working " }, Ct);
        var recased = await client.PutAsJsonAsync("/api/board/columns/2", new { name = "NEXT" }, Ct);
        var unknown = await client.PutAsJsonAsync("/api/board/columns/99", new { name = "Anything" }, Ct);

        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, recased.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(["Inbox", "NEXT", "Working", "Done"], (await ColumnsAsync(client)).Select(c => c.Name));
    }

    [Fact]
    public async Task Thirteenth_column_is_refused()
    {
        using var client = await factory.SignedInClientAsync();
        for (var i = 1; i <= 8; i++)
            Assert.Equal(HttpStatusCode.Created, (await PostColumnAsync(client, $"Extra {i}")).StatusCode);

        var refused = await PostColumnAsync(client, "One too many");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("columnLimit", await CodeOfAsync(refused));
        Assert.Equal(12, (await ColumnsAsync(client)).Length);
    }

    [Fact]
    public async Task Name_must_be_one_to_forty_characters_after_trimming()
    {
        using var client = await factory.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await PostColumnAsync(client, "   ")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostColumnAsync(client, new string('a', 41))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await PostColumnAsync(client, new string('a', 40))).StatusCode);
    }

    [Fact]
    public async Task Order_sets_the_positions()
    {
        using var client = await factory.SignedInClientAsync();

        var response = await client.PutAsJsonAsync("/api/board/columns/order", new { ids = new long[] { 3, 1, 4, 2 } }, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var returned = (await response.Content.ReadFromJsonAsync<BoardColumnDto[]>(ReadSeed.Json, Ct))!;
        Assert.Equal([3L, 1, 4, 2], returned.Select(c => c.Id));
        Assert.Equal([0, 1, 2, 3], returned.Select(c => c.Position));
        Assert.Equal([3L, 1, 4, 2], (await ColumnsAsync(client)).Select(c => c.Id));
    }

    [Fact]
    public async Task Order_must_name_every_column_once()
    {
        using var client = await factory.SignedInClientAsync();

        var missing = await client.PutAsJsonAsync("/api/board/columns/order", new { ids = new long[] { 1, 2, 3 } }, Ct);
        var duplicate = await client.PutAsJsonAsync("/api/board/columns/order", new { ids = new long[] { 1, 2, 3, 3 } }, Ct);
        var unknown = await client.PutAsJsonAsync("/api/board/columns/order", new { ids = new long[] { 1, 2, 3, 99 } }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.Equal([1L, 2, 3, 4], (await ColumnsAsync(client)).Select(c => c.Id));
    }

    [Fact]
    public async Task Deleting_a_column_moves_cards_and_previous_columns_to_the_target()
    {
        var repo = ReadSeed.Repo(830010, "repo-b");
        var inNext = ReadSeed.Issue(repo, 1);
        var inDoing1 = ReadSeed.Issue(repo, 2);
        var inDoing2 = ReadSeed.Issue(repo, 3);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(repo);
            db.Issues.AddRange(inNext, inDoing1, inDoing2);
            db.PlanItems.AddRange(
                new PlanItem { IssueId = inNext.Id, ColumnId = 2, Rank = "m" },
                new PlanItem { IssueId = inDoing1.Id, ColumnId = 3, Rank = "b" },
                new PlanItem { IssueId = inDoing2.Id, ColumnId = 3, Rank = "c" });
        });
        // The webhook issue is closed from Doing, so it sits in Done and remembers Doing.
        await PostWebhookAsync("issues-opened.json");
        await _seed.WithDbAsync(async db =>
        {
            await db.PlanItems.Where(p => p.IssueId == WebhookIssueId).ExecuteUpdateAsync(s => s.SetProperty(p => p.ColumnId, 3L), Ct);
            return 0;
        });
        await PostWebhookAsync("issues-closed.json");
        using var client = await factory.SignedInClientAsync();

        var response = await client.DeleteAsync("/api/board/columns/3?moveTo=2", Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var plans = await _seed.WithDbAsync(db => db.PlanItems.AsNoTracking().ToListAsync(Ct));
        var inTarget = plans.Where(p => p.ColumnId == 2).OrderBy(p => p.Rank, StringComparer.Ordinal).Select(p => p.IssueId);
        Assert.Equal([inNext.Id, inDoing1.Id, inDoing2.Id], inTarget);
        Assert.DoesNotContain(plans, p => p.ColumnId == 3 || p.PreviousColumnId == 3);
        var closed = plans.Single(p => p.IssueId == WebhookIssueId);
        Assert.Equal((4L, (long?)2), (closed.ColumnId, closed.PreviousColumnId));
        var columns = await ColumnsAsync(client);
        Assert.Equal(["Inbox", "Next", "Done"], columns.Select(c => c.Name));
        Assert.Equal([0, 1, 2], columns.Select(c => c.Position));

        await PostWebhookAsync("issues-reopened.json");
        var reopened = await _seed.WithDbAsync(db => db.PlanItems.AsNoTracking().SingleAsync(p => p.IssueId == WebhookIssueId, Ct));
        Assert.Equal((2L, (long?)null), (reopened.ColumnId, reopened.PreviousColumnId));
    }

    [Fact]
    public async Task Delete_needs_another_existing_column_to_move_to()
    {
        using var client = await factory.SignedInClientAsync();

        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync("/api/board/columns/3", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync("/api/board/columns/3?moveTo=3", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.DeleteAsync("/api/board/columns/3?moveTo=99", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/board/columns/99?moveTo=2", Ct)).StatusCode);
        Assert.Equal(4, (await ColumnsAsync(client)).Length);
    }

    [Fact]
    public async Task Inbox_and_done_cannot_be_deleted()
    {
        using var client = await factory.SignedInClientAsync();

        var inbox = await client.DeleteAsync("/api/board/columns/1?moveTo=2", Ct);
        var done = await client.DeleteAsync("/api/board/columns/4?moveTo=2", Ct);

        Assert.Equal(HttpStatusCode.Conflict, inbox.StatusCode);
        Assert.Equal("columnLocked", await CodeOfAsync(inbox));
        Assert.Equal(HttpStatusCode.Conflict, done.StatusCode);
        Assert.Equal("columnLocked", await CodeOfAsync(done));
        Assert.Equal(4, (await ColumnsAsync(client)).Length);
    }

    [Fact]
    public async Task Column_used_by_a_rule_cannot_be_deleted()
    {
        using var client = await factory.SignedInClientAsync();
        var rule = new RuleRequest("Start work", true, RuleTrigger.LabelAdded, "doing", new RuleConditionsDto([], null, [], null),
            [new RuleActionDto(RuleActionKind.MoveToColumn, null, 3, null)]);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/rules", rule, ReadSeed.Json, Ct)).StatusCode);

        var refused = await client.DeleteAsync("/api/board/columns/3?moveTo=2", Ct);
        var other = await client.DeleteAsync("/api/board/columns/2?moveTo=3", Ct);

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        var body = (await refused.Content.ReadFromJsonAsync<Dictionary<string, string>>(ReadSeed.Json, Ct))!;
        Assert.Equal(("columnInRule", "Start work"), (body["code"], body["rule"]));
        Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        Assert.Equal(["Inbox", "Doing", "Done"], (await ColumnsAsync(client)).Select(c => c.Name));
    }

    private async Task PostWebhookAsync(string file)
    {
        var body = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Webhooks", "Payloads", file), Ct);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/github/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-GitHub-Event", Path.GetFileNameWithoutExtension(file).Split('-')[0]);
        request.Headers.Add("X-GitHub-Delivery", Guid.NewGuid().ToString());
        request.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(ApiFactory.WebhookSecret), Encoding.UTF8.GetBytes(body))));
        (await client.SendAsync(request, Ct)).EnsureSuccessStatusCode();
    }
}
