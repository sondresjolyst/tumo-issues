using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SjolystInnovation.AppKit.GitHub;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.GitHub;
using TumoIssues.Api.Models;
using TumoIssues.Api.Runner;
using TumoIssues.Api.Tests.Fakes;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Runner;

public sealed class OwnerWriteRunnerTests(ApiFactory factory) : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private const string RepoPath = "/repos/owner/repo-r/issues";
    private const string OwnerAuthorization = "Bearer gho_fake_access";
    private static readonly Repository Repo = ReadSeed.Repo(830001, "repo-r");
    private static readonly DateTimeOffset T0 = ReadSeed.T0;

    private readonly ReadSeed _seed = new(factory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        factory.GitHub.Reset();
        factory.Clock.Now = null;
        await _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync(
            "TRUNCATE \"Repositories\", \"Issues\", \"Comments\", \"InboxEntries\", \"PlanItems\", \"SyncStates\", \"WebhookDeliveries\", "
            + "\"RuleRuns\", \"OwnerWrites\", \"SavedReplies\" CASCADE; DELETE FROM \"Rules\" WHERE NOT \"IsBuiltIn\"",
            Ct));
        if (!await _seed.WithDbAsync(db => db.UserTokens.AnyAsync(t => t.LoginProvider == "GitHub", Ct)))
            await SignInAsync();
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task SignInAsync()
    {
        using var client = factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/external/github", ApiFactory.SignInBody(), Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private Task<int> RemoveGitHubTokensAsync() =>
        _seed.WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM \"AspNetUserTokens\" WHERE \"LoginProvider\" = 'GitHub'", Ct));

    /// <summary>Stores the repository and the issues, and gives the fake GitHub the same issues.</summary>
    private async Task SeedAsync(params Issue[] issues)
    {
        await _seed.SaveAsync(db =>
        {
            db.Repositories.Add(Repo);
            db.Issues.AddRange(issues);
        });
        factory.GitHub.Issues[Repo.FullName] = [.. issues.Select(i => GitHubIssue(i, i.State == IssueState.Closed ? "closed" : "open", i.UpdatedAt))];
    }

    private static Issue SeedIssue(int number, Action<Issue>? edit = null) => ReadSeed.Issue(Repo, number, edit: edit);

    private static GhIssue GitHubIssue(Issue issue, string state, DateTimeOffset updated) => new(
        issue.Id, issue.Number, issue.Title, issue.Body, state, state == "closed" ? "completed" : null,
        new GhUser(issue.AuthorId, issue.AuthorLogin, "User"), [.. issue.Labels.Select(l => new GhLabel(l.Name, l.Color))], null,
        issue.CreatedAt, updated, state == "closed" ? updated : null, issue.HtmlUrl);

    private static OwnerWrite Write(OwnerWriteKind kind, long issueId, string? value, OwnerWriteStatus status = OwnerWriteStatus.Queued) => new()
    {
        Kind = kind,
        IssueId = issueId,
        Value = value,
        Status = status,
        CreatedAt = T0.AddMinutes(-5),
        NotBefore = T0.AddMinutes(-5),
    };

    private async Task<OwnerWrite[]> QueueAsync(params OwnerWrite[] writes)
    {
        await _seed.SaveAsync(db => db.OwnerWrites.AddRange(writes));
        return writes;
    }

    private Task<List<OwnerWrite>> WritesAsync() =>
        _seed.WithDbAsync(db => db.OwnerWrites.AsNoTracking().OrderBy(w => w.Id).ToListAsync(Ct));

    private Task<List<RuleRun>> RunsAsync() => _seed.WithDbAsync(db => db.RuleRuns.AsNoTracking().ToListAsync(Ct));

    private List<RecordedRequest> RepoRequests() =>
        [.. factory.GitHub.Requests.Where(r => r.Path.StartsWith("/repos/", StringComparison.Ordinal))];

    private Task<Rule> AddRuleAsync(string triggerLabel, string addLabel) => _seed.WithDbAsync(async db =>
    {
        var rule = new Rule
        {
            Name = "Rule " + Guid.NewGuid().ToString("N"),
            Enabled = true,
            Trigger = RuleTrigger.LabelAdded,
            TriggerLabel = triggerLabel,
            Conditions = new RuleConditions(),
            Actions = [new RuleAction { Kind = RuleActionKind.AddLabel, Label = addLabel }],
        };
        db.Rules.Add(rule);
        await db.SaveChangesAsync(Ct);
        return rule;
    });

    [Fact]
    public async Task Runner_writes_queued_rows_in_order_as_the_owner()
    {
        var one = SeedIssue(1);
        var two = SeedIssue(2);
        await SeedAsync(one, two);
        await QueueAsync(
            Write(OwnerWriteKind.AddLabel, one.Id, "bug"),
            Write(OwnerWriteKind.AddLabel, two.Id, "customer"),
            Write(OwnerWriteKind.AddLabel, one.Id, "customer"));

        Assert.Equal(3, await factory.DrainAsync());

        var requests = RepoRequests();
        Assert.Equal([$"{RepoPath}/1/labels", $"{RepoPath}/2/labels", $"{RepoPath}/1/labels"], requests.Select(r => r.Path));
        Assert.All(requests, r => Assert.Equal(OwnerAuthorization, r.Authorization));
        Assert.All(await WritesAsync(), w => Assert.Equal((OwnerWriteStatus.Done, true), (w.Status, w.FinishedAt is not null)));
        var labels = await _seed.WithDbAsync(db => db.Issues.OrderBy(i => i.Number).Select(i => i.Labels.Select(l => l.Name).ToList()).ToListAsync(Ct));
        Assert.Equal([["bug", "customer"], ["customer"]], labels);
    }

    [Theory]
    [InlineData(OwnerWriteOrigin.Agent)]
    [InlineData(OwnerWriteOrigin.Panel)]
    public async Task Missing_token_tells_the_waiters_of_the_writes_it_parks(OwnerWriteOrigin origin)
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await RemoveGitHubTokensAsync();
        var first = Write(OwnerWriteKind.AddLabel, issue.Id, "a");
        var parked = Write(OwnerWriteKind.AddLabel, issue.Id, "b");
        first.Origin = parked.Origin = origin;
        await QueueAsync(first, parked);
        var told = factory.Services.GetRequiredService<OwnerWriteWaiter>().WaitAsync(parked.Id, TimeSpan.FromMinutes(1), Ct);

        await factory.DrainAsync();

        Assert.True(told.IsCompleted, "The waiter of the parked write was not told.");
        Assert.Equal(OwnerWriteStatus.Waiting, await told);
    }

    [Fact]
    public async Task Missing_token_parks_rule_writes_until_sign_in()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await RemoveGitHubTokensAsync();
        await QueueAsync(
            Write(OwnerWriteKind.AddLabel, issue.Id, "a"),
            Write(OwnerWriteKind.AddLabel, issue.Id, "b"),
            Write(OwnerWriteKind.AddLabel, issue.Id, "c"));

        await factory.DrainAsync();

        Assert.Empty(RepoRequests());
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Waiting, w.Status));

        await SignInAsync();
        await factory.DrainAsync();

        Assert.Equal(3, RepoRequests().Count);
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Done, w.Status));
    }

    [Fact]
    public async Task Writes_use_the_first_allowed_account_that_has_a_token()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"));
        // An account allowed before the owner's own signed in once, and its GitHub token is gone.
        var other = new User { UserName = "stranger", GitHubId = FakeGitHub.Stranger.Id, GitHubLogin = FakeGitHub.Stranger.Login };
        await _seed.SaveAsync(db => db.Users.Add(other));
        try
        {
            await using var restarted = factory.StartAgain(allowedUserIds: [FakeGitHub.Stranger.Id, FakeGitHub.Owner.Id]);

            Assert.Equal(1, await restarted.DrainAsync());

            Assert.Equal([OwnerAuthorization], RepoRequests().Select(r => r.Authorization));
            Assert.Equal(OwnerWriteStatus.Done, Assert.Single(await WritesAsync()).Status);
        }
        finally
        {
            await _seed.WithDbAsync(db => db.Users.Where(u => u.Id == other.Id).ExecuteDeleteAsync(Ct));
        }
    }

    [Fact]
    public async Task Tick_requeues_waiting_rows_when_a_token_is_back()
    {
        var issue = SeedIssue(1, i => i.Labels = [new IssueLabel { Name = "z", Color = "ededed" }]);
        await SeedAsync(issue);
        await QueueAsync(
            // Settled from the stored issue without a GitHub call, so it says nothing about the token.
            Write(OwnerWriteKind.AddLabel, issue.Id, "z", OwnerWriteStatus.Waiting),
            Write(OwnerWriteKind.AddLabel, issue.Id, "a", OwnerWriteStatus.Waiting),
            Write(OwnerWriteKind.AddLabel, issue.Id, "b", OwnerWriteStatus.Waiting),
            Write(OwnerWriteKind.AddLabel, issue.Id, "c", OwnerWriteStatus.Waiting));
        // A stored token GitHub refuses, as after a revoke, costs one request per tick and parks the rows again.
        var refused = true;
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", r => refused
            ? FakeGitHub.Json(new { message = "Bad credentials" }, HttpStatusCode.Unauthorized)
            : FakeGitHub.Json(new[] { new GhLabel(JsonNode.Parse(r.Body)!["labels"]![0]!.GetValue<string>(), "ededed") }));

        await factory.Runner.TickAsync(Ct);

        Assert.Single(RepoRequests());
        Assert.Equal(
            [OwnerWriteStatus.Unchanged, OwnerWriteStatus.Waiting, OwnerWriteStatus.Waiting, OwnerWriteStatus.Waiting],
            (await WritesAsync()).Select(w => w.Status));

        refused = false;
        await factory.Runner.TickAsync(Ct);

        Assert.Equal(
            [OwnerWriteStatus.Unchanged, OwnerWriteStatus.Done, OwnerWriteStatus.Queued, OwnerWriteStatus.Queued],
            (await WritesAsync()).Select(w => w.Status));
        await factory.DrainAsync();
        Assert.All((await WritesAsync()).Skip(1), w => Assert.Equal(OwnerWriteStatus.Done, w.Status));
        Assert.Equal(4, RepoRequests().Count);
    }

    [Fact]
    public async Task Tick_with_github_down_requeues_nothing()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(
            Write(OwnerWriteKind.AddLabel, issue.Id, "a", OwnerWriteStatus.Waiting),
            Write(OwnerWriteKind.AddLabel, issue.Id, "b", OwnerWriteStatus.Waiting));
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", _ => FakeGitHub.Json(new { message = "down" }, HttpStatusCode.BadGateway));

        await factory.Runner.TickAsync(Ct);

        Assert.Single(RepoRequests());
        Assert.Equal(
            [(OwnerWriteStatus.Queued, 1), (OwnerWriteStatus.Waiting, 0)],
            (await WritesAsync()).Select(w => (w.Status, w.Attempts)));
    }

    [Fact]
    public async Task Rate_limit_delays_rule_writes_and_gives_up_after_five_tries()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        var now = T0;
        factory.Clock.Now = now;
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"));
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", _ =>
        {
            var response = FakeGitHub.Json(new { message = "slow down" }, HttpStatusCode.TooManyRequests);
            response.Headers.Add("Retry-After", "60");
            return response;
        });

        await factory.DrainAsync();

        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Queued, now.AddSeconds(60), 1), (write.Status, write.NotBefore, write.Attempts));
        await factory.DrainAsync();
        Assert.Single(RepoRequests());

        for (var i = 0; i < 4; i++)
        {
            now = now.AddSeconds(60);
            factory.Clock.Now = now;
            await factory.DrainAsync();
        }

        write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Failed, GitHubErrors.Unavailable, 5), (write.Status, write.Code, write.Attempts));
        Assert.Equal(5, RepoRequests().Count);
    }

    [Fact]
    public async Task Stale_pending_write_checks_the_stored_issue_first()
    {
        var labelled = SeedIssue(1, i => i.Labels = [new IssueLabel { Name = "bug", Color = "ededed" }]);
        var closed = SeedIssue(2, i => i.State = IssueState.Closed);
        await SeedAsync(labelled, closed);
        await RemoveGitHubTokensAsync();
        await QueueAsync(
            Write(OwnerWriteKind.AddLabel, labelled.Id, "Bug", OwnerWriteStatus.Waiting),
            Write(OwnerWriteKind.Close, closed.Id, null, OwnerWriteStatus.Waiting),
            Write(OwnerWriteKind.Comment, Repo.Id * 1000 + 3, "Thanks.", OwnerWriteStatus.Waiting));

        await SignInAsync();
        await factory.DrainAsync();

        var writes = await WritesAsync();
        Assert.Equal(
            [(OwnerWriteStatus.Unchanged, null), (OwnerWriteStatus.Unchanged, null), (OwnerWriteStatus.Failed, GitHubErrors.IssueGone)],
            writes.Select(w => (w.Status, w.Code)));
        // No echo comes back for a write that never reached GitHub.
        Assert.All(writes, w => Assert.False(w.EchoPending));
        Assert.Empty(RepoRequests());
    }

    [Fact]
    public async Task Forbidden_write_fails_alone()
    {
        var one = SeedIssue(1);
        var two = SeedIssue(2);
        await SeedAsync(one, two);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, one.Id, "bug"), Write(OwnerWriteKind.AddLabel, two.Id, "bug"));
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", _ => FakeGitHub.Json(new { message = "no" }, HttpStatusCode.Forbidden));

        await factory.DrainAsync();

        Assert.Equal(
            [(OwnerWriteStatus.Failed, GitHubErrors.Forbidden), (OwnerWriteStatus.Done, null)],
            (await WritesAsync()).Select(w => (w.Status, w.Code)));
    }

    [Fact]
    public async Task Drain_fails_only_the_rows_running_longer_than_the_lease()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        var now = DateTimeOffset.UtcNow;
        var stale = Write(OwnerWriteKind.AddLabel, issue.Id, "bug", OwnerWriteStatus.Running);
        stale.ClaimedAt = now - OwnerWriteRunner.RunLease - TimeSpan.FromSeconds(10);
        var fresh = Write(OwnerWriteKind.AddLabel, issue.Id, "question", OwnerWriteStatus.Running);
        fresh.ClaimedAt = now - TimeSpan.FromMinutes(1);
        var olderRelease = Write(OwnerWriteKind.AddLabel, issue.Id, "docs", OwnerWriteStatus.Running);
        await QueueAsync(stale, fresh, olderRelease, Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));

        await factory.DrainAsync();

        var writes = await WritesAsync();
        Assert.Equal(
            [(OwnerWriteStatus.Failed, "interrupted"), (OwnerWriteStatus.Running, null), (OwnerWriteStatus.Running, null), (OwnerWriteStatus.Done, null)],
            writes.Select(w => (w.Status, w.Code)));
        Assert.NotNull(writes[0].FinishedAt);
        // A row an older release runs has no claim time, so the first look gives it one and the lease starts then.
        Assert.InRange(writes[2].ClaimedAt!.Value, now - TimeSpan.FromSeconds(5), DateTimeOffset.UtcNow);
        Assert.Single(RepoRequests());
    }

    [Fact]
    public async Task A_row_running_without_a_claim_time_fails_one_lease_after_the_first_look()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug", OwnerWriteStatus.Running));
        await factory.DrainAsync();
        Assert.Equal(OwnerWriteStatus.Running, Assert.Single(await WritesAsync()).Status);

        factory.Clock.Now = DateTimeOffset.UtcNow + OwnerWriteRunner.RunLease + TimeSpan.FromSeconds(10);
        await factory.DrainAsync();

        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Failed, "interrupted"), (write.Status, write.Code));
    }

    [Fact]
    public async Task A_row_back_in_the_queue_counts_its_lease_from_the_next_claim()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        var requeued = Write(OwnerWriteKind.AddLabel, issue.Id, "bug");
        requeued.ClaimedAt = DateTimeOffset.UtcNow - OwnerWriteRunner.RunLease - TimeSpan.FromMinutes(1);
        requeued.NotBefore = DateTimeOffset.UtcNow.AddMinutes(5);
        await QueueAsync(requeued);
        await factory.DrainAsync();

        // An older release takes the row again without a claim time of its own.
        await _seed.WithDbAsync(db => db.OwnerWrites.ExecuteUpdateAsync(s => s.SetProperty(w => w.Status, OwnerWriteStatus.Running), Ct));
        await factory.DrainAsync();

        Assert.Equal(OwnerWriteStatus.Running, Assert.Single(await WritesAsync()).Status);
    }

    [Fact]
    public async Task Lost_lock_stops_the_drain_before_the_next_claim()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"), Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));
        using var release = new SendGate();
        var sending = BlockFirstLabelSend(release);

        var drain = Task.Run(() => factory.DrainAsync(), Ct);
        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        Assert.Equal(1, await _seed.WithDbAsync(db => db.Database
            .SqlQuery<int>($"SELECT count(pg_terminate_backend(pid))::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND granted AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {SenderLock.Key} AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")
            .SingleAsync(Ct)));
        release.Set();
        await drain.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Single(RepoRequests());
        Assert.Equal([OwnerWriteStatus.Done, OwnerWriteStatus.Queued], (await WritesAsync()).Select(w => w.Status));
    }

    [Fact]
    public async Task Lock_wait_outlasts_the_command_timeout()
    {
        await using var holder = new Npgsql.NpgsqlConnection(factory.ConnectionString);
        await holder.OpenAsync(Ct);
        await using (var command = new Npgsql.NpgsqlCommand($"SELECT pg_advisory_lock({SenderLock.Key})", holder))
            await command.ExecuteNonQueryAsync(Ct);
        var services = new ServiceCollection()
            .AddDbContext<AppDbContext>(o => o.UseNpgsql(factory.ConnectionString + ";Command Timeout=1"))
            .BuildServiceProvider();
        await using var _ = services;

        var take = SenderLock.TakeAsync(services.GetRequiredService<IServiceScopeFactory>(), Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, Ct);
        await WaitUntilAsync(async () => await SenderLockWaitersAsync() == 1);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        Assert.False(take.IsCompleted);
        await using (var command = new Npgsql.NpgsqlCommand($"SELECT pg_advisory_unlock({SenderLock.Key})", holder))
            await command.ExecuteNonQueryAsync(Ct);

        await using var taken = await take.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task Second_instance_waits_while_the_first_sends_and_leaves_its_write_alone()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"), Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));
        using var release = new SendGate();
        var sending = BlockFirstLabelSend(release);
        await using var second = factory.StartAgain();
        var secondRunner = second.Runner;

        var first = Task.Run(() => factory.DrainAsync(), Ct);
        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        var other = Task.Run(() => secondRunner.DrainAsync(Ct), Ct);
        await WaitUntilAsync(async () => await SenderLockWaitersAsync() == 1 || RepoRequests().Count > 1
            || (await WritesAsync())[0].Status != OwnerWriteStatus.Running);

        Assert.Single(RepoRequests());
        Assert.Equal([OwnerWriteStatus.Running, OwnerWriteStatus.Queued], (await WritesAsync()).Select(w => w.Status));
        release.Set();
        await Task.WhenAll(first, other).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(2, RepoRequests().Count);
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Done, w.Status));
    }

    [Fact]
    public async Task Tick_on_a_second_instance_waits_while_the_first_sends()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"), Write(OwnerWriteKind.AddLabel, issue.Id, "customer", OwnerWriteStatus.Waiting));
        using var release = new SendGate();
        var sending = BlockFirstLabelSend(release);
        await using var second = factory.StartAgain();
        var secondRunner = second.Runner;

        var first = Task.Run(() => factory.DrainAsync(), Ct);
        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        var tick = Task.Run(() => secondRunner.TickAsync(Ct), Ct);
        await WaitUntilAsync(async () => await SenderLockWaitersAsync() == 1 || RepoRequests().Count > 1);

        Assert.Single(RepoRequests());
        release.Set();
        await Task.WhenAll(first, tick).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(2, RepoRequests().Count);
        Assert.All(await WritesAsync(), w => Assert.Equal(OwnerWriteStatus.Done, w.Status));
    }

    [Fact]
    public async Task Stop_during_a_send_lets_the_write_finish_and_takes_no_new_one()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"), Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));
        using var release = new SendGate();
        var sending = BlockFirstLabelSend(release);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var drain = Task.Run(() => factory.Runner.DrainAsync(stop.Token), Ct);
        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        await stop.CancelAsync();
        release.Set();
        await drain.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Single(RepoRequests());
        Assert.Equal([OwnerWriteStatus.Done, OwnerWriteStatus.Queued], (await WritesAsync()).Select(w => w.Status));
    }

    /// <summary>Makes the first label send wait for <paramref name="release"/>. The semaphore is released once it waits.</summary>
    private SemaphoreSlim BlockFirstLabelSend(SendGate release)
    {
        var sending = new SemaphoreSlim(0);
        var calls = 0;
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", _ =>
        {
            if (Interlocked.Increment(ref calls) > 1)
                return FakeGitHub.Json(new[] { new GhLabel("bug", "ededed"), new GhLabel("customer", "ededed") });
            sending.Release();
            release.Wait(TimeSpan.FromSeconds(30), Ct);
            return FakeGitHub.Json(new[] { new GhLabel("bug", "ededed") });
        });
        return sending;
    }

    /// <summary>Holds a fake send until <see cref="Set"/>. It also lets go when the test ends early, so no send waits on.</summary>
    private sealed class SendGate : IDisposable
    {
        private readonly ManualResetEventSlim _released = new();

        public void Set() => _released.Set();

        public bool Wait(TimeSpan timeout, CancellationToken ct) => _released.Wait(timeout, ct);

        public void Dispose() => _released.Set();
    }

    private Task<int> SenderLockWaitersAsync() => _seed.WithDbAsync(db => db.Database
        .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND NOT granted AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {SenderLock.Key} AND database = (SELECT oid FROM pg_database WHERE datname = current_database())")
        .SingleAsync(Ct));

    private static async Task WaitUntilAsync(Func<Task<bool>> done)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await done())
        {
            Assert.True(DateTime.UtcNow < deadline, "The second instance neither waited nor sent within 10 s.");
            await Task.Delay(20, Ct);
        }
    }

    /// <summary>
    /// A write queued by a rule transaction that began before the switch committed after it, so the switch did not
    /// see it. A close rule comment put back behind its close while the switch ran is queued again the same way.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Write_of_a_rule_switched_off_or_deleted_meanwhile_is_not_sent(bool delete)
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        var rule = await AddRuleAsync("triage", "customer");
        var run = new RuleRun { RuleId = rule.Id, EventKey = "a", IssueId = issue.Id, RepoName = Repo.Name, Number = 1, FiredAt = T0 };
        await _seed.SaveAsync(db => db.RuleRuns.Add(run));
        var write = Write(OwnerWriteKind.AddLabel, issue.Id, "customer");
        write.RuleRunId = run.Id;
        await QueueAsync(write);
        await _seed.WithDbAsync(db => delete
            ? db.Rules.Where(r => r.Id == rule.Id).ExecuteDeleteAsync(Ct)
            : db.Rules.Where(r => r.Id == rule.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Enabled, false), Ct));

        await factory.DrainAsync();

        Assert.Empty(RepoRequests());
        var ended = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.NotAttempted, RuleEndpoints.RuleOff, false), (ended.Status, ended.Code, ended.EchoPending));
    }

    [Fact]
    public async Task Rule_switch_off_waits_for_a_write_being_sent()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        var rule = await AddRuleAsync("triage", "customer");
        var run = new RuleRun { RuleId = rule.Id, EventKey = "a", IssueId = issue.Id, RepoName = Repo.Name, Number = 1, FiredAt = T0 };
        await _seed.SaveAsync(db => db.RuleRuns.Add(run));
        var write = Write(OwnerWriteKind.AddLabel, issue.Id, "customer");
        write.Origin = OwnerWriteOrigin.Rule;
        write.RuleRunId = run.Id;
        await QueueAsync(write);
        using var sending = new SemaphoreSlim(0);
        using var release = new SendGate();
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", _ =>
        {
            sending.Release();
            release.Wait(TimeSpan.FromSeconds(30), Ct);
            return FakeGitHub.Json(new[] { new GhLabel("customer", "ededed") });
        });
        using var client = await factory.SignedInClientAsync();

        var drain = Task.Run(() => factory.DrainAsync(), Ct);
        Assert.True(await sending.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        var off = client.PutAsJsonAsync($"/api/rules/{rule.Id}/enabled", new RuleEnabledRequest(false), Ct);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);
        var offWhileSending = off.IsCompleted;
        release.Set();

        Assert.Equal(HttpStatusCode.NoContent, (await off).StatusCode);
        await drain;
        Assert.False(offWhileSending);
        Assert.Equal(OwnerWriteStatus.Done, Assert.Single(await WritesAsync()).Status);
    }

    [Fact]
    public async Task Rule_write_stored_answer_fires_no_rules()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await AddRuleAsync("customer", "bug");
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));

        await factory.DrainAsync();

        Assert.Empty(await RunsAsync());
        var write = Assert.Single(await WritesAsync());
        Assert.Equal(OwnerWriteStatus.Done, write.Status);
        // The label is stored now, so its echo by webhook changes nothing and no flag is kept for it.
        Assert.False(write.EchoPending);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.Created)]
    public async Task Comment_that_github_may_have_posted_is_never_sent_again(HttpStatusCode status)
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        var now = T0;
        factory.Clock.Now = now;
        await QueueAsync(Write(OwnerWriteKind.Comment, issue.Id, "Thanks."));
        // A 502, or a 201 whose body never arrived whole, may come after GitHub posted the comment.
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/comments", _ => new HttpResponseMessage(status) { Content = new StringContent("") });

        await factory.DrainAsync();
        factory.Clock.Now = now.AddMinutes(10);
        await factory.DrainAsync();

        Assert.Single(RepoRequests());
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Failed, GitHubErrors.Unavailable), (write.Status, write.Code));
        // The comment may still come back by webhook, so the flag stays for it.
        Assert.True(write.EchoPending);
    }

    [Fact]
    public async Task Failure_after_github_was_called_ends_the_row()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"));
        // The request was on its way when something unexpected broke, so GitHub may have taken it.
        factory.GitHub.Map(HttpMethod.Post, $"{RepoPath}/1/labels", _ => throw new InvalidOperationException("The connection broke."));

        await factory.DrainAsync();

        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Failed, OwnerWriteRunner.Interrupted), (write.Status, write.Code));
        Assert.NotNull(write.FinishedAt);
        // The label may still come back by webhook, so the flag stays for it.
        Assert.True(write.EchoPending);
    }

    private sealed class BrokenTokens : IGitHubUserTokens
    {
        public Task<string?> GetAccessTokenAsync(string userId, CancellationToken ct) =>
            throw new InvalidOperationException("The database went away.");

        public Task RemoveTokensAsync(string userId, CancellationToken ct) => Task.CompletedTask;
    }

    [Fact]
    public async Task Failure_before_github_was_called_tries_the_row_again_with_no_try_counted()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"));
        // The token lookup fails before any request leaves, as when the database goes away during a token refresh.
        await using var broken = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.AddScoped<IGitHubUserTokens, BrokenTokens>()));

        await broken.Services.GetRequiredService<OwnerWriteRunner>().DrainAsync(Ct);

        Assert.Empty(RepoRequests());
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Queued, 0, false), (write.Status, write.Attempts, write.EchoPending));
        Assert.True(write.NotBefore > DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Row_that_fails_here_does_not_stop_the_rows_behind_it()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"), Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));
        // The first token lookup fails, as when the database drops a connection, and the next ones work.
        var tokens = new FlakyTokens(failures: 1);
        await using var flaky = factory.WithWebHostBuilder(b => b.ConfigureServices(services => tokens.WrapIn(services)));

        await flaky.Services.GetRequiredService<OwnerWriteRunner>().DrainAsync(Ct);

        var writes = await WritesAsync();
        Assert.Equal([(OwnerWriteStatus.Queued, 1), (OwnerWriteStatus.Done, 0)], writes.Select(w => (w.Status, w.LocalFailures)));
        var sent = Assert.Single(RepoRequests());
        Assert.Equal("customer", JsonElement.Parse(sent.Body).GetProperty("labels")[0].GetString());
    }

    [Fact]
    public async Task Row_that_keeps_failing_here_fails_after_the_cap()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "bug"));
        await using var broken = factory.WithWebHostBuilder(b => b.ConfigureServices(services =>
            services.AddScoped<IGitHubUserTokens, BrokenTokens>()));
        var runner = broken.Services.GetRequiredService<OwnerWriteRunner>();
        factory.Clock.Now = DateTimeOffset.UtcNow;

        for (var run = 0; run < OwnerWriteRunner.MaxLocalFailures; run++)
        {
            await runner.DrainAsync(Ct);
            factory.Clock.Now += OwnerWriteRunner.RetryWait;
        }

        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Failed, OwnerWriteRunner.LocalFailure, OwnerWriteRunner.MaxLocalFailures, 0),
            (write.Status, write.Code, write.LocalFailures, write.Attempts));
        Assert.Empty(RepoRequests());
    }

    /// <summary>Fails the first token lookups, then asks the tokens the app stores.</summary>
    private sealed class FlakyTokens(int failures)
    {
        private int _left = failures;

        public void WrapIn(IServiceCollection services)
        {
            var stored = services.Last(d => d.ServiceType == typeof(IGitHubUserTokens));
            services.Remove(stored);
            services.Add(new ServiceDescriptor(typeof(IGitHubUserTokens), sp => new Tokens(this, Create(sp, stored)), stored.Lifetime));
        }

        private static IGitHubUserTokens Create(IServiceProvider sp, ServiceDescriptor stored) =>
            stored.ImplementationInstance as IGitHubUserTokens
            ?? (IGitHubUserTokens)(stored.ImplementationFactory?.Invoke(sp) ?? ActivatorUtilities.CreateInstance(sp, stored.ImplementationType!));

        private sealed class Tokens(FlakyTokens flaky, IGitHubUserTokens inner) : IGitHubUserTokens
        {
            public Task<string?> GetAccessTokenAsync(string userId, CancellationToken ct) =>
                Interlocked.Decrement(ref flaky._left) >= 0
                    ? throw new InvalidOperationException("The database went away.")
                    : inner.GetAccessTokenAsync(userId, ct);

            public Task RemoveTokensAsync(string userId, CancellationToken ct) => inner.RemoveTokensAsync(userId, ct);
        }
    }

    [Fact]
    public async Task Rule_write_answer_still_fires_for_a_label_someone_else_added()
    {
        var issue = SeedIssue(1);
        await SeedAsync(issue);
        // Someone added "urgent" on GitHub a moment before, and its webhook has not arrived yet.
        factory.GitHub.Issues[Repo.FullName][0] = factory.GitHub.Issues[Repo.FullName][0] with { Labels = [new GhLabel("urgent", "ededed")] };
        var urgent = await AddRuleAsync("urgent", "triage");
        await AddRuleAsync("customer", "bug");
        await QueueAsync(Write(OwnerWriteKind.AddLabel, issue.Id, "customer"));

        await factory.DrainAsync();

        Assert.Equal([urgent.Id], (await RunsAsync()).Select(r => r.RuleId));
    }

    [Fact]
    public async Task Echo_delivered_while_the_write_runs_fires_no_rules()
    {
        await PostIssueEventAsync("opened", []);
        await AddRuleAsync("customer", "bug");
        await QueueAsync(Write(OwnerWriteKind.AddLabel, 3100000042, "customer"));
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var gate = new SendGate();
        factory.GitHub.Map(HttpMethod.Post, "/repos/owner/garge-app/issues/42/labels", _ =>
        {
            arrived.TrySetResult();
            gate.Wait(TimeSpan.FromSeconds(30), Ct);
            return FakeGitHub.Json(new[] { new GhLabel("customer", "ededed") });
        });

        var drain = Task.Run(() => factory.DrainAsync(), Ct);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await PostIssueEventAsync("labeled", ["customer"], "2026-12-20T09:10:00Z");
        gate.Set();
        await drain;

        Assert.Empty(await RunsAsync());
        var write = Assert.Single(await WritesAsync());
        Assert.Equal((OwnerWriteStatus.Done, false), (write.Status, write.EchoPending));
    }

    [Fact]
    public async Task Label_added_again_soon_after_a_rule_write_fires_rules()
    {
        await PostIssueEventAsync("opened", []);
        var rule = await AddRuleAsync("customer", "bug");
        await QueueAsync(Write(OwnerWriteKind.AddLabel, 3100000042, "customer"));
        factory.GitHub.Map(HttpMethod.Post, "/repos/owner/garge-app/issues/42/labels", _ => FakeGitHub.Json(new[] { new GhLabel("customer", "ededed") }));
        await factory.DrainAsync();

        // The echo changes nothing stored. Then someone removes the label and adds it again a few minutes later.
        await PostIssueEventAsync("labeled", ["customer"], "2026-12-20T09:10:00Z");
        await PostIssueEventAsync("unlabeled", [], "2026-12-20T09:12:00Z");
        await PostIssueEventAsync("labeled", ["customer"], "2026-12-20T09:14:00Z");

        Assert.Equal([rule.Id], (await RunsAsync()).Select(r => r.RuleId));
    }

    /// <summary>An <c>issues</c> event for issue 42 of owner/garge-app with the labels given.</summary>
    private async Task PostIssueEventAsync(string action, string[] labels, string? updatedAt = null)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Webhooks", "Payloads", "issues-opened.json")))!;
        node["action"] = action;
        node["issue"]!["labels"] = new JsonArray([.. labels.Select(n => (JsonNode)new JsonObject { ["name"] = n, ["color"] = "ededed" })]);
        if (updatedAt is not null)
            node["issue"]!["updated_at"] = updatedAt;
        var body = node.ToJsonString();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/github/webhook")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-GitHub-Event", "issues");
        request.Headers.Add("X-GitHub-Delivery", Guid.NewGuid().ToString());
        request.Headers.Add("X-Hub-Signature-256", "sha256=" + Convert.ToHexStringLower(
            HMACSHA256.HashData(Encoding.UTF8.GetBytes(ApiFactory.WebhookSecret), Encoding.UTF8.GetBytes(body))));
        var response = await client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
