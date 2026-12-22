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

        // The first sync time was not kept before. The first run synced every repository and the first sync creates
        // no inbox entries, so the earliest entry of any repository comes just after it. A repository's own earliest
        // entry can come much later, because the owner's activity made no entries. With no entries at all the last
        // sync is used.
        migrationBuilder.Sql(
            """
            UPDATE "SyncStates"
            SET "FirstSyncedAt" = COALESCE((SELECT min("OccurredAt") FROM "InboxEntries"), "LastSyncedAt")
            WHERE "LastSyncedAt" IS NOT NULL;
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
