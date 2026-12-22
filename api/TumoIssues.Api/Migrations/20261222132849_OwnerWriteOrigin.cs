using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261222132849_OwnerWriteOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Origin",
            table: "OwnerWrites",
            type: "text",
            nullable: false,
            defaultValue: "Rule");

        // Before agents, a write without a bulk run came from a rule.
        migrationBuilder.Sql(
            """
            UPDATE "OwnerWrites" SET "Origin" = 'Bulk' WHERE "BulkRunId" IS NOT NULL;
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Origin",
            table: "OwnerWrites");
    }
}
