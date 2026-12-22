using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Features;

public sealed class RuleTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await _seed.ResetAsync();
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "DELETE FROM \"Rules\" WHERE NOT \"IsBuiltIn\"; UPDATE \"Rules\" SET \"Enabled\" = true; TRUNCATE \"SavedReplies\"", Ct));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static RuleConditionsDto NoConditions => new([], null, [], null);

    private static RuleRequest Request(string name, params RuleActionDto[] actions) =>
        new(name, true, RuleTrigger.IssueOpened, null, NoConditions, actions);

    private static RuleActionDto AddLabel(string label) => new(RuleActionKind.AddLabel, label, null, null);

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, RuleRequest request) =>
        client.PostAsJsonAsync("/api/rules", request, ReadSeed.Json, Ct);

    private static async Task<string?> CodeOfAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(ReadSeed.Json, Ct)).GetProperty("code").GetString();

    private static async Task<RuleDto[]> ListAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<RuleDto[]>("/api/rules", ReadSeed.Json, Ct))!;

    private static string JsonOf(object value) => JsonSerializer.Serialize(value, ReadSeed.Json);

    [Fact]
    public async Task Rules_round_trip_with_conditions_and_actions()
    {
        var reply = await _seed.WithDbAsync(async db =>
        {
            var saved = new SavedReply { Title = "Thanks", Body = "Thanks for the report.", UpdatedAt = ReadSeed.T0 };
            db.SavedReplies.Add(saved);
            await db.SaveChangesAsync(Ct);
            return saved;
        });
        using var client = await factory.SignedInClientAsync();
        var request = new RuleRequest(
            "  Customer bugs  ",
            true,
            RuleTrigger.LabelAdded,
            "customer",
            new RuleConditionsDto([830001, 830002], AuthorKind.Person, ["bug"], "crash"),
            [
                AddLabel("triage"),
                new RuleActionDto(RuleActionKind.MoveToColumn, null, 2, null),
                new RuleActionDto(RuleActionKind.PostSavedReply, null, null, reply.Id),
                new RuleActionDto(RuleActionKind.MarkTriaged, null, null, null),
            ]);

        var response = await PostAsync(client, request);
        await PostAsync(client, Request("apple", AddLabel("x")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<RuleDto>(ReadSeed.Json, Ct))!;
        var read = (await client.GetFromJsonAsync<RuleDto>($"/api/rules/{created.Id}", ReadSeed.Json, Ct))!;
        Assert.Equal("Customer bugs", read.Name);
        Assert.Equal((true, false, RuleTrigger.LabelAdded, "customer", 0), (read.Enabled, read.IsBuiltIn, read.Trigger, read.TriggerLabel, read.RunsLast7Days));
        Assert.Equal(JsonOf(request.Conditions), JsonOf(read.Conditions));
        Assert.Equal(JsonOf(request.Actions), JsonOf(read.Actions));
        Assert.Equal(JsonOf(created), JsonOf(read));

        var rules = await ListAsync(client);
        Assert.Equal(["Close when all linked PRs merge", "apple", "Customer bugs"], rules.Select(r => r.Name));
        var builtIn = rules[0];
        Assert.Equal((true, true, RuleTrigger.PullRequestMerged), (builtIn.IsBuiltIn, builtIn.Enabled, builtIn.Trigger));
        Assert.Equal(JsonOf(NoConditions), JsonOf(builtIn.Conditions));
        Assert.Empty(builtIn.Actions);

        var update = request with { Name = "Customer bugs", Trigger = RuleTrigger.IssueOpened, TriggerLabel = null, Actions = [AddLabel("other")] };
        var updated = await client.PutAsJsonAsync($"/api/rules/{created.Id}", update, ReadSeed.Json, Ct);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.Equal(JsonOf(update.Actions), JsonOf((await updated.Content.ReadFromJsonAsync<RuleDto>(ReadSeed.Json, Ct))!.Actions));

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/rules/{created.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/rules/{created.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync($"/api/rules/{created.Id}", update, ReadSeed.Json, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync($"/api/rules/{created.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Runs_of_the_last_seven_days_are_counted()
    {
        using var client = await factory.SignedInClientAsync();
        await _seed.SaveAsync(db => db.RuleRuns.AddRange(
            new RuleRun { RuleId = Rule.CloseRuleId, EventKey = "a", IssueId = 1, RepoName = "repo", Number = 1, FiredAt = DateTimeOffset.UtcNow.AddDays(-1) },
            new RuleRun { RuleId = Rule.CloseRuleId, EventKey = "b", IssueId = 1, RepoName = "repo", Number = 1, FiredAt = DateTimeOffset.UtcNow.AddDays(-8) }));

        var builtIn = (await ListAsync(client)).Single(r => r.IsBuiltIn);

        Assert.Equal(1, builtIn.RunsLast7Days);
        await _seed.WithDbAsync(db => db.RuleRuns.ExecuteDeleteAsync(Ct));
    }

    [Fact]
    public async Task Rule_runs_show_each_step_with_its_write_status()
    {
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
        var write = new OwnerWrite
        {
            Kind = OwnerWriteKind.Close, IssueId = 7, Status = OwnerWriteStatus.Failed, Code = "githubUnavailable",
            CreatedAt = ReadSeed.T0, NotBefore = ReadSeed.T0,
        };
        var commentWrite = new OwnerWrite
        {
            Kind = OwnerWriteKind.Comment, IssueId = 7, Status = OwnerWriteStatus.Done, CreatedAt = ReadSeed.T0, NotBefore = ReadSeed.T0,
        };
        await _seed.SaveAsync(db => db.OwnerWrites.AddRange(commentWrite, write));
        var older = new RuleRun { RuleId = Rule.CloseRuleId, EventKey = "old", IssueId = 6, RepoName = "repo", Number = 6, FiredAt = ReadSeed.T0.AddHours(-2) };
        var newer = new RuleRun
        {
            RuleId = Rule.CloseRuleId, EventKey = "new", IssueId = 7, RepoName = "repo", Number = 7, FiredAt = ReadSeed.T0,
            Steps =
            [
                new RuleRunStep { Kind = RuleActionKind.PostSavedReply, Value = "Closed by #12.", Status = "Queued", OwnerWriteId = commentWrite.Id },
                new RuleRunStep { Kind = RuleActionKind.Close, Status = "Queued", OwnerWriteId = write.Id },
                new RuleRunStep { Kind = RuleActionKind.MoveToColumn, Value = "Done", Status = "Unchanged" },
            ],
        };
        await _seed.SaveAsync(db => db.RuleRuns.AddRange(older, newer));
        using var client = await factory.SignedInClientAsync();

        var runs = (await client.GetFromJsonAsync<RuleRunDto[]>($"/api/rules/{Rule.CloseRuleId}/runs", ReadSeed.Json, Ct))!;

        Assert.Equal([newer.Id, older.Id], runs.Select(r => r.Id));
        Assert.Equal(("repo", 7, 7L), (runs[0].RepoName, runs[0].Number, runs[0].IssueId));
        Assert.Equal(
            [
                (RuleActionKind.PostSavedReply, "Closed by #12.", "Done", (string?)null, true),
                (RuleActionKind.Close, null, "Failed", "githubUnavailable", false),
                (RuleActionKind.MoveToColumn, "Done", "Unchanged", null, false),
            ],
            runs[0].Steps.Select(s => (s.Kind, s.Value, s.Status, s.Code, s.ValueIsComment)));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/rules/999999/runs", Ct)).StatusCode);
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rule_switched_off_or_deleted_writes_nothing_more(bool delete)
    {
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
        using var client = await factory.SignedInClientAsync();
        var rule = (await (await PostAsync(client, Request("Customer", AddLabel("customer")))).Content.ReadFromJsonAsync<RuleDto>(ReadSeed.Json, Ct))!;
        OwnerWrite Write(OwnerWriteStatus status) => new()
        {
            Kind = OwnerWriteKind.AddLabel, IssueId = 7, Value = "customer", Status = status, CreatedAt = ReadSeed.T0, NotBefore = ReadSeed.T0,
        };
        // The owner is signed out, so one write waits for the next sign-in. Another rule's write is left alone.
        var mine = new[] { Write(OwnerWriteStatus.Done), Write(OwnerWriteStatus.Waiting), Write(OwnerWriteStatus.Queued) };
        var other = Write(OwnerWriteStatus.Queued);
        var myRun = new RuleRun { RuleId = rule.Id, EventKey = "a", IssueId = 7, RepoName = "repo", Number = 7, FiredAt = ReadSeed.T0 };
        var otherRun = new RuleRun { RuleId = Rule.CloseRuleId, EventKey = "b", IssueId = 7, RepoName = "repo", Number = 7, FiredAt = ReadSeed.T0 };
        await _seed.SaveAsync(db => db.RuleRuns.AddRange(myRun, otherRun));
        foreach (var w in mine)
            w.RuleRunId = myRun.Id;
        other.RuleRunId = otherRun.Id;
        await _seed.SaveAsync(db => db.OwnerWrites.AddRange([.. mine, other]));

        var response = delete
            ? await client.DeleteAsync($"/api/rules/{rule.Id}", Ct)
            : await client.PutAsJsonAsync($"/api/rules/{rule.Id}/enabled", new { enabled = false }, Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var writes = await _seed.WithDbAsync(db => db.OwnerWrites.AsNoTracking().OrderBy(w => w.Id).Select(w => new { w.Status, w.Code }).ToListAsync(Ct));
        Assert.Equal(
            [
                (OwnerWriteStatus.Done, (string?)null),
                (OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleOff),
                (OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleOff),
                (OwnerWriteStatus.Queued, null),
            ],
            writes.Select(w => (w.Status, w.Code)));
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
    }

    [Theory]
    [InlineData("actions", OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleChanged)]
    [InlineData("conditions", OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleChanged)]
    [InlineData("off", OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleOff)]
    [InlineData("name", OwnerWriteStatus.Queued, null)]
    public async Task Rule_edit_ends_the_writes_queued_under_its_old_version(string edit, OwnerWriteStatus status, string? code)
    {
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
        using var client = await factory.SignedInClientAsync();
        var request = Request("Customer", AddLabel("customer"));
        var rule = (await (await PostAsync(client, request)).Content.ReadFromJsonAsync<RuleDto>(ReadSeed.Json, Ct))!;
        var run = new RuleRun { RuleId = rule.Id, EventKey = "a", IssueId = 7, RepoName = "repo", Number = 7, FiredAt = ReadSeed.T0 };
        await _seed.SaveAsync(db => db.RuleRuns.Add(run));
        await _seed.SaveAsync(db => db.OwnerWrites.Add(new OwnerWrite
        {
            Kind = OwnerWriteKind.AddLabel, IssueId = 7, Value = "customer", Status = OwnerWriteStatus.Queued, RuleRunId = run.Id,
            CreatedAt = ReadSeed.T0, NotBefore = ReadSeed.T0,
        }));

        var update = edit switch
        {
            "actions" => request with { Actions = [AddLabel("bug")] },
            "conditions" => request with { Conditions = NoConditions with { Text = "crash" } },
            "off" => request with { Enabled = false },
            _ => request with { Name = "Customers" },
        };
        var response = await client.PutAsJsonAsync($"/api/rules/{rule.Id}", update, ReadSeed.Json, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var write = await _seed.WithDbAsync(db => db.OwnerWrites.AsNoTracking().SingleAsync(Ct));
        Assert.Equal((status, code), (write.Status, write.Code));
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
    }

    [Fact]
    public async Task Rule_edit_waits_for_a_run_in_progress_and_ends_its_writes()
    {
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
        var repo = ReadSeed.Repo(840001, "garge-app");
        var issue = ReadSeed.Issue(repo, 1);
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(repo);
            db.Issues.Add(issue);
        });
        using var client = await factory.SignedInClientAsync();
        var request = Request("Customer", AddLabel("customer"));
        var rule = (await (await PostAsync(client, request)).Content.ReadFromJsonAsync<RuleDto>(ReadSeed.Json, Ct))!;

        // The run loaded the rule and queued its write, and its transaction is still open when the edit comes.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(Ct);
            scope.ServiceProvider.GetRequiredService<RuleEvents>().Add(new RuleEvent(RuleTrigger.IssueOpened, "issue-opened:1", issue.Id, null, null));
            Assert.True(await scope.ServiceProvider.GetRequiredService<RuleEngine>().FireAsync(Ct));

            var edit = client.PutAsJsonAsync($"/api/rules/{rule.Id}", request with { Actions = [AddLabel("bug")] }, ReadSeed.Json, Ct);
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            await transaction.CommitAsync(Ct);
            Assert.Equal(HttpStatusCode.OK, (await edit).StatusCode);
        }

        var write = await _seed.WithDbAsync(db => db.OwnerWrites.AsNoTracking().SingleAsync(Ct));
        Assert.Equal((OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleChanged), (write.Status, write.Code));
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("TRUNCATE \"RuleRuns\", \"OwnerWrites\" CASCADE", Ct));
    }

    [Fact]
    public async Task Rule_name_taken_ignoring_case_is_refused()
    {
        using var client = await factory.SignedInClientAsync();
        await PostAsync(client, Request("Bugs", AddLabel("bug")));
        var other = (await (await PostAsync(client, Request("Docs", AddLabel("docs")))).Content.ReadFromJsonAsync<RuleDto>(ReadSeed.Json, Ct))!;

        var created = await PostAsync(client, Request("bUGS", AddLabel("bug")));
        var renamed = await client.PutAsJsonAsync($"/api/rules/{other.Id}", Request(" BUGS ", AddLabel("docs")), ReadSeed.Json, Ct);
        var builtInName = await PostAsync(client, Request("close when all linked prs merge", AddLabel("x")));
        var kept = await client.PutAsJsonAsync($"/api/rules/{other.Id}", Request("docs", AddLabel("docs")), ReadSeed.Json, Ct);

        Assert.Equal(HttpStatusCode.Conflict, created.StatusCode);
        Assert.Equal("ruleNameTaken", await CodeOfAsync(created));
        Assert.Equal(HttpStatusCode.Conflict, renamed.StatusCode);
        Assert.Equal("ruleNameTaken", await CodeOfAsync(renamed));
        Assert.Equal(HttpStatusCode.Conflict, builtInName.StatusCode);
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
    }

    [Fact]
    public async Task Built_in_rule_can_be_switched_off_but_not_edited_or_deleted()
    {
        using var client = await factory.SignedInClientAsync();

        var off = await client.PutAsJsonAsync($"/api/rules/{Rule.CloseRuleId}/enabled", new { enabled = false }, Ct);
        var edited = await client.PutAsJsonAsync($"/api/rules/{Rule.CloseRuleId}", Request("Renamed", AddLabel("x")), ReadSeed.Json, Ct);
        var deleted = await client.DeleteAsync($"/api/rules/{Rule.CloseRuleId}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, edited.StatusCode);
        Assert.Equal("ruleBuiltIn", await CodeOfAsync(edited));
        Assert.Equal(HttpStatusCode.Conflict, deleted.StatusCode);
        Assert.Equal("ruleBuiltIn", await CodeOfAsync(deleted));
        var builtIn = (await ListAsync(client)).Single();
        Assert.Equal(("Close when all linked PRs merge", false), (builtIn.Name, builtIn.Enabled));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/rules/999/enabled", new { enabled = true }, Ct)).StatusCode);
    }

    [Fact]
    public async Task Rule_with_an_unknown_column_or_saved_reply_is_refused()
    {
        using var client = await factory.SignedInClientAsync();

        var column = await PostAsync(client, Request("Move", AddLabel("x"), new RuleActionDto(RuleActionKind.MoveToColumn, null, 99, null)));
        var reply = await PostAsync(client, Request("Reply", new RuleActionDto(RuleActionKind.PostSavedReply, null, null, 99)));

        Assert.Equal(HttpStatusCode.BadRequest, column.StatusCode);
        Assert.Contains("\"actions[1].columnId\"", await column.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        Assert.Contains("\"actions[0].savedReplyId\"", await reply.Content.ReadAsStringAsync(Ct));
        Assert.DoesNotContain(await ListAsync(client), r => !r.IsBuiltIn);
    }

    [Fact]
    public async Task Trigger_label_is_refused_for_other_triggers()
    {
        using var client = await factory.SignedInClientAsync();

        var refused = await PostAsync(client, Request("Opened", AddLabel("x")) with { TriggerLabel = "bug" });
        var anyLabel = await PostAsync(client, Request("Any label", AddLabel("x")) with { Trigger = RuleTrigger.LabelAdded });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("\"triggerLabel\"", await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Created, anyLabel.StatusCode);
    }
}
