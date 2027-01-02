using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using TumoIssues.Api.Features.Board;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Sync;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Webhooks;

public sealed class WebhookTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const long RepositoryId = 700001;
    private const long IssueId = 3100000042;
    private const long BotId = 29139614;
    private const long CustomerId = 5005;
    private const long InboxColumnId = 1;
    private const long DoingColumnId = 3;
    private const long DoneColumnId = 4;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"SyncStates\", \"WebhookDeliveries\" CASCADE",
            Ct);
        var queue = factory.Services.GetRequiredService<SyncQueue>();
        while (queue.Reader.TryRead(out _))
        {
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string Payload(string file, Action<JsonNode>? edit = null)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Webhooks", "Payloads", file)))!;
        edit?.Invoke(node);
        return node.ToJsonString();
    }

    private static string Sign(string body, string secret = ApiFactory.WebhookSecret) =>
        "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)));

    private Task<HttpResponseMessage> PostAsync(string file, Action<JsonNode>? edit = null, Guid? delivery = null, string? signature = null) =>
        PostBodyAsync(factory.CreateClient(), Path.GetFileNameWithoutExtension(file).Split('-')[0], Payload(file, edit), delivery, signature);

    private static async Task<HttpResponseMessage> PostBodyAsync(HttpClient client, string eventName, string body, Guid? delivery = null, string? signature = null)
    {
        using (client)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/github/webhook")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("X-GitHub-Event", eventName);
            request.Headers.Add("X-GitHub-Delivery", (delivery ?? Guid.NewGuid()).ToString());
            request.Headers.Add("X-Hub-Signature-256", signature ?? Sign(body));
            return await client.SendAsync(request, Ct);
        }
    }

    private async Task<T> QueryAsync<T>(Func<AppDbContext, Task<T>> query)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<AppDbContext>());
    }

    private static void SetUser(JsonNode user, long id, string login, string type = "User")
    {
        user["id"] = id;
        user["login"] = login;
        user["type"] = type;
    }

    [Theory]
    [InlineData("sha256=0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("sha256=not-hex")]
    [InlineData("")]
    public async Task Bad_signature_is_refused_and_nothing_is_stored(string signature)
    {
        var response = await PostAsync("issues-opened.json", signature: signature);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Issues.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.Repositories.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.WebhookDeliveries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Body_signed_with_another_secret_is_refused()
    {
        var body = Payload("issues-opened.json");

        var response = await PostBodyAsync(factory.CreateClient(), "issues", body, signature: Sign(body, "another-secret"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Issues.CountAsync(Ct)));
    }

    [Fact]
    public async Task Unset_secret_refuses_a_body_signed_with_an_empty_key()
    {
        await using var unset = factory.WithWebHostBuilder(b => b.UseSetting("GitHub:WebhookSecret", ""));
        var body = Payload("issues-opened.json");

        var response = await PostBodyAsync(unset.CreateClient(), "issues", body, signature: Sign(body, ""));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Issues.CountAsync(Ct)));
    }

    [Fact]
    public async Task Replayed_delivery_changes_nothing()
    {
        var delivery = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("issues-opened.json", delivery: delivery)).StatusCode);

        var replay = await PostAsync("issues-opened.json", p => p["issue"]!["title"] = "Changed in the replay", delivery);

        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal("Sensor shows no humidity after update", issue.Title);
        Assert.Equal(1, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.WebhookDeliveries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Issue_opened_by_a_customer_creates_an_inbox_entry_and_a_plan_item()
    {
        var response = await PostAsync("issues-opened.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var repository = await QueryAsync(db => db.Repositories.SingleAsync(Ct));
        Assert.Equal("owner/garge-app", repository.FullName);
        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(IssueId, issue.Id);
        Assert.Equal(RepositoryId, issue.RepositoryId);
        Assert.Equal(["bug"], issue.Labels.Select(l => l.Name));
        Assert.Equal(issue.CreatedAt, issue.LastOtherActivityAt);
        Assert.Null(issue.LastOwnerReplyAt);
        var entry = await QueryAsync(db => db.InboxEntries.SingleAsync(Ct));
        Assert.Equal((IssueId, (long?)null, InboxKind.IssueOpened, CustomerId, false), (entry.IssueId, entry.CommentId, entry.Kind, entry.ActorId, entry.ActorIsBot));
        var plan = await QueryAsync(db => db.PlanItems.SingleAsync(Ct));
        Assert.Equal((InboxColumnId, Priority.Normal), (plan.ColumnId, plan.Priority));
        var sync = await QueryAsync(db => db.SyncStates.SingleAsync(Ct));
        Assert.Equal(RepositoryId, sync.RepositoryId);
        Assert.NotNull(sync.LastWebhookAt);
    }

    [Fact]
    public async Task Same_issue_and_comment_under_new_deliveries_create_no_second_inbox_entry()
    {
        await PostAsync("issues-opened.json");
        await PostAsync("issue_comment-created.json");

        await PostAsync("issues-opened.json");
        await PostAsync("issue_comment-created.json");

        Assert.Equal(2, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.PlanItems.CountAsync(Ct)));
    }

    [Fact]
    public async Task Issue_opened_by_the_owner_creates_an_untriaged_inbox_entry()
    {
        var response = await PostAsync("issues-opened.json", p => SetUser(p["issue"]!["user"]!, FakeGitHub.Owner.Id, "owner"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(Ct)));
        var entry = await QueryAsync(db => db.InboxEntries.SingleAsync(Ct));
        Assert.Equal((InboxKind.IssueOpened, FakeGitHub.Owner.Id, null), (entry.Kind, entry.ActorId, entry.TriagedAt));
        Assert.Equal(InboxColumnId, (await QueryAsync(db => db.PlanItems.SingleAsync(Ct))).ColumnId);
    }

    [Fact]
    public async Task Bot_comment_creates_an_inbox_entry_flagged_as_bot()
    {
        await PostAsync("issues-opened.json");

        var response = await PostAsync("issue_comment-created-by-bot.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entry = await QueryAsync(db => db.InboxEntries.SingleAsync(e => e.CommentId != null, Ct));
        Assert.Equal((InboxKind.CommentCreated, BotId, "renovate[bot]", true), (entry.Kind, entry.ActorId, entry.ActorLogin, entry.ActorIsBot));
        var comment = await QueryAsync(db => db.Comments.SingleAsync(Ct));
        Assert.True(comment.AuthorIsBot);
        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(issue.CreatedAt, issue.LastOtherActivityAt);
    }

    [Fact]
    public async Task Comment_on_a_pull_request_creates_no_inbox_entry()
    {
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("pull_request-opened.json")).StatusCode);

        var response = await PostAsync("issue_comment-created-on-pull-request.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var pull = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.True(pull.IsPullRequest);
        Assert.Equal(43, pull.Number);
        Assert.Equal(pull.Id, (await QueryAsync(db => db.Comments.SingleAsync(Ct))).IssueId);
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.PlanItems.CountAsync(Ct)));
    }

    [Fact]
    public async Task Owner_comment_sets_the_last_owner_reply()
    {
        await PostAsync("issues-opened.json");

        var response = await PostAsync("issue_comment-created-by-owner.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), issue.LastOwnerReplyAt);
        Assert.Equal(issue.CreatedAt, issue.LastOtherActivityAt);
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(e => e.CommentId != null, Ct)));
    }

    [Fact]
    public async Task Customer_comment_moves_the_last_other_activity()
    {
        await PostAsync("issues-opened.json");

        await PostAsync("issue_comment-created.json");

        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), issue.LastOtherActivityAt);
        Assert.Equal(1, await QueryAsync(db => db.InboxEntries.CountAsync(e => e.CommentId == 2600000001, Ct)));
    }

    [Fact]
    public async Task Deleted_comment_moves_the_last_activity_back()
    {
        await PostAsync("issues-opened.json");
        await PostAsync("issue_comment-created.json");
        await PostAsync("issue_comment-created-by-owner.json", p => p["comment"]!["id"] = 2600000002);
        var before = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero), before.LastOtherActivityAt);

        await PostAsync("issue_comment-created.json", p => p["action"] = "deleted");
        var afterCustomer = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(afterCustomer.CreatedAt, afterCustomer.LastOtherActivityAt);
        Assert.Equal(before.LastOwnerReplyAt, afterCustomer.LastOwnerReplyAt);

        await PostAsync("issue_comment-created-by-owner.json", p =>
        {
            p["action"] = "deleted";
            p["comment"]!["id"] = 2600000002;
        });
        var afterOwner = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(0, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Null(afterOwner.LastOwnerReplyAt);
    }

    [Fact]
    public async Task Closing_moves_to_done_and_reopening_restores_the_column()
    {
        await PostAsync("issues-opened.json");
        await SeedPlanInDoneAsync();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var plan = await db.PlanItems.SingleAsync(p => p.IssueId == IssueId, Ct);
            plan.ColumnId = DoingColumnId;
            // A rank that sorts after the card in Done, so only a new rank puts the closed card on top.
            plan.Rank = "z";
            await db.SaveChangesAsync(Ct);
        }

        await PostAsync("issues-closed.json");
        var closed = await QueryAsync(db => db.PlanItems.SingleAsync(p => p.IssueId == IssueId, Ct));
        Assert.Equal((DoneColumnId, (long?)DoingColumnId), (closed.ColumnId, closed.PreviousColumnId));
        Assert.Equal(IssueState.Closed, (await QueryAsync(db => db.Issues.SingleAsync(i => i.Id == IssueId, Ct))).State);
        var topOfDone = await QueryAsync(db => db.PlanItems.Where(p => p.ColumnId == DoneColumnId).OrderBy(p => p.Rank).FirstAsync(Ct));
        Assert.Equal(IssueId, topOfDone.IssueId);

        await PostAsync("issues-reopened.json");
        var reopened = await QueryAsync(db => db.PlanItems.SingleAsync(p => p.IssueId == IssueId, Ct));
        Assert.Equal((DoingColumnId, (long?)null), (reopened.ColumnId, reopened.PreviousColumnId));
        Assert.Equal(IssueState.Open, (await QueryAsync(db => db.Issues.SingleAsync(i => i.Id == IssueId, Ct))).State);
    }

    /// <summary>An issue of another repository already in Done, so a closed card has a card below it.</summary>
    private async Task SeedPlanInDoneAsync()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var repo = ReadSeed.Repo(700002, "other");
        var issue = ReadSeed.Issue(repo, 1, edit: i => i.State = IssueState.Closed);
        db.Repositories.Add(repo);
        db.Issues.Add(issue);
        db.PlanItems.Add(new PlanItem { IssueId = issue.Id, ColumnId = DoneColumnId, Rank = RankKeys.Sequence(1)[0] });
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task Closing_moves_to_the_done_column_after_a_rename()
    {
        await PostAsync("issues-opened.json");
        await QueryAsync(db => db.BoardColumns.Where(c => c.Id == DoneColumnId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Shipped"), Ct));
        try
        {
            await PostAsync("issues-closed.json");

            Assert.Equal(DoneColumnId, (await QueryAsync(db => db.PlanItems.SingleAsync(Ct))).ColumnId);
        }
        finally
        {
            await QueryAsync(db => db.BoardColumns.Where(c => c.Id == DoneColumnId).ExecuteUpdateAsync(s => s.SetProperty(c => c.Name, "Done"), Ct));
        }
    }

    [Fact]
    public async Task New_issue_lands_at_the_top_of_inbox()
    {
        await PostAsync("issues-opened.json");

        await PostAsync("issues-opened.json", p =>
        {
            p["issue"]!["id"] = IssueId + 1;
            p["issue"]!["number"] = 43;
        });

        var ranks = await QueryAsync(db => db.PlanItems.Where(p => p.ColumnId == InboxColumnId).ToDictionaryAsync(p => p.IssueId, p => p.Rank, Ct));
        Assert.True(string.CompareOrdinal(ranks[IssueId + 1], ranks[IssueId]) < 0, $"{ranks[IssueId + 1]} should sort before {ranks[IssueId]}");
    }

    [Fact]
    public async Task Older_delivery_does_not_overwrite_newer_data()
    {
        await PostAsync("issues-opened.json");
        await PostAsync("issues-closed.json");

        var late = await PostAsync("issues-opened.json", p =>
        {
            p["action"] = "edited";
            p["issue"]!["title"] = "Old title from a late delivery";
            p["issue"]!["updated_at"] = "2026-12-20T10:30:00Z";
        });

        Assert.Equal(HttpStatusCode.OK, late.StatusCode);
        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal(IssueState.Closed, issue.State);
        Assert.Equal("Sensor shows no humidity after update", issue.Title);
        Assert.Equal(DoneColumnId, (await QueryAsync(db => db.PlanItems.SingleAsync(Ct))).ColumnId);
    }

    [Theory]
    [InlineData("issues-deleted.json")]
    [InlineData("issues-transferred.json")]
    public async Task Transferred_or_deleted_issue_leaves_with_its_inbox_entries(string file)
    {
        await PostAsync("issues-opened.json");
        await PostAsync("issue_comment-created.json");
        Assert.Equal(2, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));

        var response = await PostAsync(file);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Issues.CountAsync(i => i.Id == IssueId, Ct)));
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.PlanItems.CountAsync(Ct)));
        Assert.Equal(1, await QueryAsync(db => db.Repositories.CountAsync(Ct)));
    }

    [Fact]
    public async Task Renamed_label_is_renamed_on_stored_issues()
    {
        await PostAsync("issues-opened.json");

        var response = await PostAsync("label-edited.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var issue = await QueryAsync(db => db.Issues.SingleAsync(Ct));
        Assert.Equal([("defect", "b60205")], issue.Labels.Select(l => (l.Name, l.Color)));
    }

    [Fact]
    public async Task Deleted_label_is_removed_from_stored_issues()
    {
        await PostAsync("issues-opened.json");

        var response = await PostAsync("label-edited.json", p =>
        {
            p["action"] = "deleted";
            p["label"]!["name"] = "bug";
            p.AsObject().Remove("changes");
        });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await QueryAsync(db => db.Issues.SingleAsync(Ct))).Labels);
    }

    [Theory]
    [InlineData("installation_repositories-removed.json")]
    [InlineData("repository-deleted.json")]
    public async Task Removed_repository_is_marked_removed(string file)
    {
        await PostAsync("issues-opened.json");

        var response = await PostAsync(file);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var repository = await QueryAsync(db => db.Repositories.SingleAsync(Ct));
        Assert.NotNull(repository.RemovedAt);
        Assert.Equal(1, await QueryAsync(db => db.PlanItems.CountAsync(Ct)));
    }

    [Fact]
    public async Task Added_repository_is_stored_and_queued_for_a_first_sync()
    {
        await PostAsync("issues-opened.json");
        await PostAsync("installation_repositories-removed.json");

        var response = await PostAsync("installation_repositories-added.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null((await QueryAsync(db => db.Repositories.SingleAsync(Ct))).RemovedAt);
        Assert.True(factory.Services.GetRequiredService<SyncQueue>().Reader.TryRead(out var queued));
        Assert.Equal(RepositoryId, queued);
    }

    [Theory]
    [InlineData("created")]
    [InlineData("unsuspend")]
    public async Task Installation_start_requests_a_full_sync(string action)
    {
        var response = await PostAsync("installation-created.json", p => p["action"] = action);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(factory.Services.GetRequiredService<SyncQueue>().TryTakeFullRunRequest());
    }

    [Fact]
    public async Task Installation_deleted_does_not_request_a_full_sync()
    {
        var queue = factory.Services.GetRequiredService<SyncQueue>();
        queue.TryTakeFullRunRequest();

        var response = await PostAsync("installation-created.json", p => p["action"] = "deleted");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(queue.TryTakeFullRunRequest());
    }

    [Fact]
    public async Task Event_for_a_repository_of_someone_else_is_ignored()
    {
        var response = await PostAsync("issues-opened.json", p => p["repository"]!["owner"]!["id"] = 9999);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Issues.CountAsync(Ct)));
    }

    [Fact]
    public async Task Opened_after_its_comment_still_creates_the_inbox_entry()
    {
        await PostAsync("issue_comment-created.json");

        var response = await PostAsync("issues-opened.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = await QueryAsync(db => db.InboxEntries.OrderBy(e => e.OccurredAt).ToListAsync(Ct));
        Assert.Equal([InboxKind.IssueOpened, InboxKind.CommentCreated], entries.Select(e => e.Kind));
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 9, 0, 0, TimeSpan.Zero), entries[0].OccurredAt);
    }

    [Fact]
    public async Task Opened_delivered_twice_creates_one_entry()
    {
        await PostAsync("issues-opened.json");

        var again = await PostAsync("issues-opened.json");

        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal(1, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Closing_an_unstored_issue_creates_no_inbox_entry()
    {
        var response = await PostAsync("issues-closed.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await QueryAsync(db => db.Issues.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Editing_an_unstored_comment_creates_no_inbox_entry()
    {
        var response = await PostAsync("issue_comment-created.json", p => p["action"] = "edited");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, await QueryAsync(db => db.Comments.CountAsync(Ct)));
        Assert.Equal(0, await QueryAsync(db => db.InboxEntries.CountAsync(Ct)));
    }

    [Fact]
    public async Task Pull_request_and_its_comment_racing_store_one_row()
    {
        // The repository is stored first, as it is by the time two deliveries for it can race.
        await PostAsync("issues-opened.json");
        var race = new PullRequestStoredMeanwhile(factory.ConnectionString);
        await using var racing = factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
            s.ConfigureDbContext<AppDbContext>(o => o.AddInterceptors(race))));

        var response = await PostBodyAsync(racing.CreateClient(), "issue_comment", Payload("issue_comment-created-on-pull-request.json"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(race.Fired);
        var pull = await QueryAsync(db => db.Issues.SingleAsync(i => i.Number == 43, Ct));
        Assert.Equal(PullRequestStoredMeanwhile.PullRequestId, pull.Id);
        Assert.Equal(pull.Id, (await QueryAsync(db => db.Comments.SingleAsync(Ct))).IssueId);
    }

    /// <summary>The issues pull request 43 closes, as text, so a test can compare them after an await.</summary>
    private async Task<string> LinkedIssueNumbersAsync() =>
        string.Join(",", await QueryAsync(db => db.PullRequestLinks.Where(l => l.PullRequestNumber == 43).OrderBy(l => l.IssueNumber).Select(l => l.IssueNumber).ToListAsync(Ct)));

    private Task<HttpResponseMessage> PostPullRequestAsync(string action, string body, string updatedAt) =>
        PostAsync("pull_request-opened.json", p =>
        {
            p["action"] = action;
            p["pull_request"]!["body"] = body;
            p["pull_request"]!["updated_at"] = updatedAt;
        });

    [Fact]
    public async Task Pull_request_edit_replaces_its_links()
    {
        await PostPullRequestAsync("opened", "Fixes #1 and fixes #2", "2026-12-20T09:30:00Z");
        Assert.Equal("1,2", await LinkedIssueNumbersAsync());

        await PostPullRequestAsync("edited", "Fixes #2", "2026-12-20T10:00:00Z");

        Assert.Equal("2", await LinkedIssueNumbersAsync());
    }

    [Fact]
    public async Task Older_pull_request_update_keeps_newer_links()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");
        await PostPullRequestAsync("edited", "Fixes #2", "2026-12-20T10:00:00Z");

        await PostPullRequestAsync("edited", "Fixes #3", "2026-12-20T09:45:00Z");

        Assert.Equal("2", await LinkedIssueNumbersAsync());
    }

    [Fact]
    public async Task Pull_request_write_stamps_the_current_link_rules()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");

        Assert.Equal(PullRequestLinks.RulesVersion, await QueryAsync(db => db.Issues.Where(i => i.Number == 43).Select(i => i.LinksVersion).SingleAsync(Ct)));
    }

    [Fact]
    public async Task Pull_request_write_keeps_links_that_newer_rules_built()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");
        // As a newer release stored them during a deploy.
        await QueryAsync(db => db.Issues.ExecuteUpdateAsync(s => s.SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion + 1), Ct));

        await PostPullRequestAsync("edited", "Fixes #2", "2026-12-20T10:00:00Z");

        Assert.Equal("1", await LinkedIssueNumbersAsync());
        Assert.Equal(PullRequestLinks.RulesVersion + 1, await LinksVersionAsync());
    }

    [Fact]
    public async Task Pull_request_write_waits_for_a_newer_rebuild_and_keeps_its_stamp()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");
        await QueryAsync(db => db.Issues.ExecuteUpdateAsync(s => s.SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion - 1), Ct));
        await using var newer = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);

        // A newer release's start rebuild, holding the pull request it just stamped.
        var held = await newer.Database.BeginTransactionAsync(Ct);
        await newer.Issues.Where(i => i.Number == 43).ExecuteUpdateAsync(s => s.SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion + 1), Ct);

        var edit = PostPullRequestAsync("edited", "Fixes #2", "2026-12-20T10:00:00Z");
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await QueryAsync(db => db.Database
                       .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                       .SingleAsync(Ct)) != 1)
            {
                Assert.False(edit.IsCompleted, "The webhook finished while a newer release held the pull request.");
                Assert.True(DateTime.UtcNow < deadline, "The webhook never waited on the pull request.");
                await Task.Delay(20, Ct);
            }
        }
        finally
        {
            await held.CommitAsync(CancellationToken.None);
            await held.DisposeAsync();
            (await edit.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None)).Dispose();
        }

        Assert.Equal(PullRequestLinks.RulesVersion + 1, await LinksVersionAsync());
        Assert.Equal("1", await LinkedIssueNumbersAsync());
    }

    [Fact]
    public async Task Stored_pull_request_written_outside_a_transaction_is_refused()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");
        await using var scope = factory.Services.CreateAsyncScope();
        var writer = scope.ServiceProvider.GetRequiredService<IssueWriter>();
        var pull = await scope.ServiceProvider.GetRequiredService<AppDbContext>().Issues.AsNoTracking().SingleAsync(i => i.Number == 43, Ct);
        var edited = new GhIssue(pull.Id, 43, pull.Title, "Fixes #2", "open", null, new GhUser(CustomerId, "customer", "User"), [],
            new GhPullRequestRef(null), pull.CreatedAt, pull.UpdatedAt.AddMinutes(5), null, pull.HtmlUrl);

        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.UpsertIssueAsync(edited, RepositoryId, isNew: false, Ct));

        Assert.Equal("1", await LinkedIssueNumbersAsync());
    }

    [Fact]
    public async Task Removing_a_pull_request_takes_its_row_before_its_links()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");
        var pullId = await QueryAsync(db => db.Issues.Where(i => i.Number == 43).Select(i => i.Id).SingleAsync(Ct));
        await using var holder = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(factory.ConnectionString).Options);
        var held = await holder.Database.BeginTransactionAsync(Ct);
        await holder.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Issues\" WHERE \"Id\" = {pullId} FOR NO KEY UPDATE", Ct);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var removing = Task.Run(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            await scope.ServiceProvider.GetRequiredService<IssueWriter>().RemoveIssueAsync(pullId, Ct);
            await transaction.CommitAsync(Ct);
        }, Ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await QueryAsync(q => q.Database
                       .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'")
                       .SingleAsync(Ct)) != 1)
            {
                Assert.False(removing.IsCompleted, "The removal finished while another write held the pull request.");
                Assert.True(DateTime.UtcNow < deadline, "The removal never waited on the pull request.");
                await Task.Delay(20, Ct);
            }

            // A pull request write holds the row and then takes its links, which the removal has not touched yet.
            Assert.Equal(1, await holder.Database
                .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM (SELECT 1 FROM \"PullRequestLinks\" WHERE \"PullRequestNumber\" = 43 FOR UPDATE NOWAIT) l")
                .SingleAsync(Ct));
        }
        finally
        {
            await held.RollbackAsync(CancellationToken.None);
            await held.DisposeAsync();
            await removing.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        }

        Assert.Equal("", await LinkedIssueNumbersAsync());
    }

    [Fact]
    public async Task Start_builds_links_for_pull_requests_stored_with_older_rules()
    {
        await PostPullRequestAsync("opened", "Fixes #1", "2026-12-20T09:30:00Z");
        // As stored before the rules changed.
        await QueryAsync(db => db.PullRequestLinks.ExecuteDeleteAsync(Ct));
        await QueryAsync(db => db.Issues.ExecuteUpdateAsync(s => s.SetProperty(i => i.LinksVersion, PullRequestLinks.RulesVersion - 1), Ct));

        await using var restarted = factory.StartAgain();
        restarted.CreateClient().Dispose();

        Assert.Equal("1", await LinkedIssueNumbersAsync());
        Assert.Equal(PullRequestLinks.RulesVersion, await QueryAsync(db => db.Issues.Where(i => i.Number == 43).Select(i => i.LinksVersion).SingleAsync(Ct)));
    }

    /// <summary>
    /// Stores pull request 43 from another connection right before the comment delivery inserts it, as a
    /// <c>pull_request</c> delivery handled at the same moment would. Both have missed the other's row by then.
    /// </summary>
    private sealed class PullRequestStoredMeanwhile(string connectionString) : SaveChangesInterceptor
    {
        public const long PullRequestId = 2900000043;

        public bool Fired { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var insertsPull = eventData.Context!.ChangeTracker.Entries<Issue>()
                .Any(e => e.State == EntityState.Added && e.Entity.Number == 43);
            if (insertsPull && !Fired)
            {
                Fired = true;
                await using var other = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
                other.Issues.Add(new Issue
                {
                    Id = PullRequestId,
                    RepositoryId = RepositoryId,
                    Number = 43,
                    Title = "Fix humidity reading",
                    IsPullRequest = true,
                    AuthorId = CustomerId,
                    AuthorLogin = "customer",
                    CreatedAt = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero),
                    UpdatedAt = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero),
                    HtmlUrl = "https://github.com/owner/garge-app/pull/43",
                    LastOtherActivityAt = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero),
                });
                await other.SaveChangesAsync(cancellationToken);
            }
            return result;
        }
    }

    [Fact]
    public async Task Ping_is_answered_and_other_events_are_skipped()
    {
        Assert.Equal(HttpStatusCode.OK, (await PostAsync("ping.json")).StatusCode);

        var body = Payload("issues-opened.json");
        var other = await PostBodyAsync(factory.CreateClient(), "star", body);

        Assert.Equal(HttpStatusCode.NoContent, other.StatusCode);
        Assert.Equal(0, await QueryAsync(db => db.Issues.CountAsync(Ct)));
    }

    private Task<int> LinksVersionAsync() =>
        QueryAsync(db => db.Issues.Where(i => i.Number == 43).Select(i => i.LinksVersion).SingleAsync(Ct));
}
