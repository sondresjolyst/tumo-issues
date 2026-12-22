using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TumoIssues.Api.Models;
using TumoIssues.Api.Tests.Infrastructure;
using Xunit;

namespace TumoIssues.Api.Tests.Models;

public sealed class FirstSyncedAtMigrationTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migration_sets_every_first_sync_to_the_earliest_inbox_entry()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(connectionString).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("BulkRuns", Ct);

        // Repository 1's earliest entry is later than repository 2's, because only other people's activity made
        // entries. Repository 3 waits for its first sync.
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO "Repositories" ("Id", "Name", "FullName", "Private", "Archived", "HasIssues", "HtmlUrl")
            SELECT n, 'r' || n, 'o/r' || n, false, false, true, 'https://github.test/o/r' || n FROM generate_series(1, 3) AS n;
            INSERT INTO "SyncStates" ("RepositoryId", "LastSyncedAt") VALUES
                (1, '2026-12-22 12:00:00+00'), (2, '2026-12-22 12:00:00+00'), (3, NULL);
            INSERT INTO "Issues" ("Id", "RepositoryId", "Number", "Title", "Body", "State", "AuthorId", "AuthorLogin", "AuthorIsBot",
                "IsPullRequest", "CreatedAt", "UpdatedAt", "LastOtherActivityAt", "HtmlUrl", "Labels")
            VALUES (1, 1, 1, 'Issue', '', 'Open', 5, 'someone', false, false,
                '2026-12-22 09:00:00+00', '2026-12-22 09:00:00+00', '2026-12-22 09:00:00+00', 'https://github.test/o/r1/issues/1', '[]'),
                (2, 2, 1, 'Issue', '', 'Open', 5, 'someone', false, false,
                '2026-12-21 08:00:00+00', '2026-12-21 08:00:00+00', '2026-12-21 08:00:00+00', 'https://github.test/o/r2/issues/1', '[]');
            INSERT INTO "InboxEntries" ("IssueId", "CommentId", "Kind", "ActorId", "ActorLogin", "ActorIsBot", "OccurredAt") VALUES
                (1, NULL, 'IssueOpened', 5, 'someone', false, '2026-12-22 09:00:00+00'),
                (2, NULL, 'IssueOpened', 5, 'someone', false, '2026-12-21 08:00:00+00');
            """,
            Ct);

        await migrator.MigrateAsync(cancellationToken: Ct);

        var first = await db.SyncStates.AsNoTracking().OrderBy(s => s.RepositoryId).Select(s => s.FirstSyncedAt).ToListAsync(Ct);
        var entryAt = new DateTimeOffset(2026, 12, 21, 8, 0, 0, TimeSpan.Zero);
        Assert.Equal([entryAt, entryAt, null], first);
    }
}
