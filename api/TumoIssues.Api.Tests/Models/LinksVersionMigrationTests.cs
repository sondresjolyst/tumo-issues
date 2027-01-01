using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Models;

public sealed class LinksVersionMigrationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_marks_stored_pull_requests_built_with_version_1()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("OwnerWriteOrigin", Ct);

        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Repositories" ("Id", "Name", "FullName", "Private", "Archived", "HasIssues", "HtmlUrl")
            VALUES (1, 'r', 'o/r', false, false, true, 'https://github.test/o/r');
            INSERT INTO "Issues" ("Id", "RepositoryId", "Number", "Title", "Body", "State", "AuthorId", "AuthorLogin", "AuthorIsBot",
                "IsPullRequest", "CreatedAt", "UpdatedAt", "LastOtherActivityAt", "HtmlUrl", "Labels")
            VALUES (1, 1, 1, 'Pull', 'Fixes #2', 'Open', 5, 'someone', false, true,
                '2026-12-22 09:00:00+00', '2026-12-22 09:00:00+00', '2026-12-22 09:00:00+00', 'https://github.test/o/r/pull/1', '[]');
            """,
            Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        Assert.Equal(1, await db.Issues.AsNoTracking().Select(i => i.LinksVersion).SingleAsync(Ct));
    }
}
