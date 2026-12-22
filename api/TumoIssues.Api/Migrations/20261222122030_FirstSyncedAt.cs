using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261222122030_FirstSyncedAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "FirstSyncedAt",
            table: "SyncStates",
            type: "timestamp with time zone",
            nullable: true);

        // The first sync time was not kept before. The first sync creates no inbox entries, so a repository's
        // earliest entry comes after it. A repository with no entries takes the earliest entry of any repository,
        // because the first run synced every repository, and the last sync when there are no entries at all.
        migrationBuilder.Sql(
            """
            UPDATE "SyncStates" AS s
            SET "FirstSyncedAt" = COALESCE(
                (SELECT min(e."OccurredAt") FROM "InboxEntries" e JOIN "Issues" i ON i."Id" = e."IssueId" WHERE i."RepositoryId" = s."RepositoryId"),
                (SELECT min(e."OccurredAt") FROM "InboxEntries" e),
                s."LastSyncedAt")
            WHERE s."LastSyncedAt" IS NOT NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "FirstSyncedAt",
            table: "SyncStates");
    }
}
