using Microsoft.EntityFrameworkCore;
using Npgsql;
using TumoIssues.Api.Infrastructure;
using TumoIssues.Api.Models;
using Xunit;

namespace TumoIssues.Api.Tests.Infrastructure;

public sealed class StartupSeedsTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long RepositoryId = 1;
    private const int Pulls = 50;
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly OwnerOptions Owner = new() { AllowedUserIds = [1001] };
    private string _connectionString = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _connectionString = await postgres.CreateDatabaseAsync();
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        db.Repositories.Add(new Repository { Id = RepositoryId, Name = "r", FullName = "o/r", HtmlUrl = "https://github.test/o/r" });
        // Pull requests whose links were never built, as after a change to the rules that read them.
        db.Issues.AddRange(Enumerable.Range(101, Pulls).Select(number => new Issue
        {
            Id = number,
            RepositoryId = RepositoryId,
            Number = number,
            Title = "Pull",
            Body = $"Fixes #{number - 100}",
            IsPullRequest = true,
            AuthorLogin = "someone",
            CreatedAt = Now,
            UpdatedAt = Now,
            LastOtherActivityAt = Now,
            HtmlUrl = $"https://github.test/o/r/pull/{number}",
            LinksVersion = 0,
        }));
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private AppDbContext NewContext(string? applicationName = null) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(_connectionString) { ApplicationName = applicationName }.ConnectionString)
            .Options);

    [Fact]
    public async Task Seeds_wait_while_another_instance_holds_the_seed_lock()
    {
        await using var holder = NewContext();
        var seederName = $"seed-{Guid.NewGuid():N}";
        await using var seeder = NewContext(seederName);
        await using var check = NewContext();

        await using var held = await holder.Database.BeginTransactionAsync(Ct);
        await holder.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({StartupSeeds.LockKey})", Ct);

        var seed = StartupSeeds.RunAsync(seeder, Owner, Ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await check.Database
                       .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE application_name = {seederName} AND wait_event_type = 'Lock'")
                       .SingleAsync(Ct) != 1)
            {
                Assert.False(seed.IsCompleted, "The seeds finished while another connection held the seed lock.");
                Assert.True(DateTime.UtcNow < deadline, "The seeds never waited on the seed lock.");
                await Task.Delay(20, Ct);
            }
        }
        finally
        {
            await ReleaseAsync(held, seed);
        }
        Assert.Equal(Pulls, await check.PullRequestLinks.CountAsync(Ct));
        Assert.Equal(0, await check.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_locks WHERE locktype = 'advisory' AND objsubid = 1 AND ((classid::bigint << 32) | objid::bigint) = {StartupSeeds.LockKey}")
            .SingleAsync(Ct));
    }

    [Fact]
    public async Task Seeds_hold_the_lock_until_they_commit()
    {
        await using var holder = NewContext();
        var seederName = $"seed-{Guid.NewGuid():N}";
        await using var seeder = NewContext(seederName);
        await using var check = NewContext();

        // The rebuild stamps this pull request, so the seeds stop there until the row is let go.
        await using var held = await holder.Database.BeginTransactionAsync(Ct);
        await holder.Database.ExecuteSqlAsync($"SELECT 1 FROM \"Issues\" WHERE \"Id\" = 101 FOR UPDATE", Ct);

        var seed = StartupSeeds.RunAsync(seeder, Owner, Ct);
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (await check.Database
                       .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE application_name = {seederName} AND wait_event_type = 'Lock'")
                       .SingleAsync(Ct) != 1)
            {
                Assert.True(DateTime.UtcNow < deadline, "The seeds never reached the held pull request.");
                await Task.Delay(20, Ct);
            }

            Assert.Equal(1, await check.Database
                .SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM pg_locks l JOIN pg_stat_activity a ON a.pid = l.pid
                    WHERE a.application_name = {seederName} AND l.locktype = 'advisory' AND l.granted AND l.objsubid = 1
                        AND ((l.classid::bigint << 32) | l.objid::bigint) = {StartupSeeds.LockKey}
                    """)
                .SingleAsync(Ct));
        }
        finally
        {
            await ReleaseAsync(held, seed);
        }
    }

    /// <summary>Lets the seeds go on and waits a bounded time for them, also when the test failed before.</summary>
    private static async Task ReleaseAsync(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction held, Task seed)
    {
        await held.CommitAsync(CancellationToken.None);
        await seed.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }
}
