using Microsoft.EntityFrameworkCore;
using TumoIssues.Api.Features.Rules;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Rules;

public sealed class PullRequestLinksTests(PostgresFixture postgres) : IAsyncLifetime
{
    private const long RepositoryId = 1;
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private string _connectionString = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _connectionString = await postgres.CreateDatabaseAsync();
        await using var db = NewContext();
        await db.Database.MigrateAsync(Ct);
        db.Repositories.Add(new Repository { Id = RepositoryId, Name = "r", FullName = "o/r", HtmlUrl = "https://github.test/o/r" });
        await db.SaveChangesAsync(Ct);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private AppDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(_connectionString).Options);

    /// <summary>Stores pull request <paramref name="number"/>, which closes issue <paramref name="number"/> - 100, with no links.</summary>
    private async Task StorePullAsync(int number, int linksVersion)
    {
        await using var db = NewContext();
        db.Issues.Add(new Issue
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
            LinksVersion = linksVersion,
        });
        await db.SaveChangesAsync(Ct);
    }

    private async Task RebuildAsync(int batchSize)
    {
        await using var db = NewContext();
        await PullRequestLinks.RebuildAsync(db, Ct, batchSize);
    }

    private async Task<List<(int Pull, int Issue)>> LinksAsync()
    {
        await using var db = NewContext();
        return (await db.PullRequestLinks.OrderBy(l => l.PullRequestNumber).ToListAsync(Ct))
            .Select(l => (l.PullRequestNumber, l.IssueNumber))
            .ToList();
    }

    [Fact]
    public async Task Rebuild_builds_and_stamps_every_stale_pull_request_across_batches()
    {
        for (var number = 101; number <= 105; number++)
            await StorePullAsync(number, linksVersion: PullRequestLinks.RulesVersion - 1);

        await RebuildAsync(batchSize: 2);

        Assert.Equal([(101, 1), (102, 2), (103, 3), (104, 4), (105, 5)], await LinksAsync());
        await using var db = NewContext();
        Assert.All(await db.Issues.Select(i => i.LinksVersion).ToListAsync(Ct), v => Assert.Equal(PullRequestLinks.RulesVersion, v));
    }

    [Fact]
    public async Task Rebuild_leaves_pull_requests_built_with_the_current_rules()
    {
        await StorePullAsync(101, linksVersion: PullRequestLinks.RulesVersion);

        await RebuildAsync(batchSize: 2);

        Assert.Empty(await LinksAsync());
    }
}
