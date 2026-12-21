using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Models;

public sealed class BoardColumnMigrationTests(PostgresFixture postgres)
{
    /// <summary>The issues of the Next column as the migration should rank them.</summary>
    private static readonly long[] NextInOrder = [2, 1, 3];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AppDbContext NewContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);

    [Fact]
    public async Task Migration_maps_existing_plan_columns_and_ranks()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = NewContext(connectionString);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("PlanItemConcurrencyToken", Ct);

        // Rows as the foundation stored them, with the column as a name.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Repositories" ("Id", "Name", "FullName", "Private", "Archived", "HasIssues", "HtmlUrl")
            VALUES (1, 'r', 'o/r', false, false, true, 'https://github.test/o/r');
            INSERT INTO "Issues" ("Id", "RepositoryId", "Number", "Title", "Body", "State", "AuthorId", "AuthorLogin", "AuthorIsBot",
                "IsPullRequest", "CreatedAt", "UpdatedAt", "LastOtherActivityAt", "HtmlUrl", "Labels")
            SELECT n, 1, n, 'Issue', '', 'Open', 5, 'someone', false, false,
                now() - make_interval(days => n), now(), now(), 'https://github.test/o/r/issues/' || n, '[]'
            FROM generate_series(1, 5) AS n;
            INSERT INTO "PlanItems" ("IssueId", "Column", "PreviousColumn", "Priority", "Rank") VALUES
                (1, 'Next', NULL, 'Normal', ''),
                (2, 'Next', NULL, 'High', ''),
                (3, 'Next', NULL, 'Normal', ''),
                (4, 'Done', 'Doing', 'Low', ''),
                (5, 'Backlog', NULL, 'Normal', '');
            """,
            Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var plans = await db.PlanItems.AsNoTracking().ToDictionaryAsync(p => p.IssueId, Ct);
        Assert.Equal([2L, 2L, 2L, 4L, 1L], plans.OrderBy(p => p.Key).Select(p => p.Value.ColumnId));
        Assert.Equal(3L, plans[4].PreviousColumnId);
        Assert.All(plans.Values, p => Assert.NotEmpty(p.Rank));
        // High first, then the newest. Issue 1 is the newest of the two Normal ones.
        var next = NextInOrder.Select(id => plans[id].Rank).ToList();
        Assert.True(string.CompareOrdinal(next[0], next[1]) < 0 && string.CompareOrdinal(next[1], next[2]) < 0, string.Join(", ", next));
    }

    [Fact]
    public async Task Ranks_compare_bytewise()
    {
        // English sorting puts "a" before "Z", byte order puts "Z" first.
        var connectionString = await postgres.CreateDatabaseAsync(icuLocale: "en-US");
        await using var db = NewContext(connectionString);
        await db.Database.MigrateAsync(Ct);
        var repo = ReadSeed.Repo(1, "r");
        var lower = ReadSeed.Issue(repo, 1);
        var upper = ReadSeed.Issue(repo, 2);
        db.Repositories.Add(repo);
        db.Issues.AddRange(lower, upper);
        db.PlanItems.AddRange(
            new PlanItem { IssueId = lower.Id, ColumnId = 2, Rank = "a" },
            new PlanItem { IssueId = upper.Id, ColumnId = 2, Rank = "Z" });
        await db.SaveChangesAsync(Ct);

        var ranks = await db.PlanItems.Where(p => p.ColumnId == 2).OrderBy(p => p.Rank).Select(p => p.Rank).ToListAsync(Ct);

        Assert.Equal(["Z", "a"], ranks);
    }
}
