using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <summary>
/// Adds rules and their run log. The built-in close rule is inserted with SQL, because seeding does not take the
/// json complex properties. Its empty conditions match the json EF writes for a new <c>RuleConditions</c>.
/// </summary>
public partial class _20261221224605_Rules : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Rules",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:IdentitySequenceOptions", "'2', '1', '', '', 'False', '1'")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Name = table.Column<string>(type: "text", nullable: false),
                Enabled = table.Column<bool>(type: "boolean", nullable: false),
                IsBuiltIn = table.Column<bool>(type: "boolean", nullable: false),
                Trigger = table.Column<string>(type: "text", nullable: false),
                TriggerLabel = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Actions = table.Column<string>(type: "jsonb", nullable: false),
                Conditions = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Rules", x => x.Id);
            });

        // Names are unique ignoring case. The model cannot express an index on an expression.
        migrationBuilder.Sql("""CREATE UNIQUE INDEX "IX_Rules_Name_Lower" ON "Rules" (lower("Name"));""");

        migrationBuilder.Sql(
            """
            INSERT INTO "Rules" ("Id", "Name", "Enabled", "IsBuiltIn", "Trigger", "TriggerLabel", "CreatedAt", "UpdatedAt", "Actions", "Conditions")
            VALUES (1, 'Close when all linked PRs merge', true, true, 'PullRequestMerged', NULL, now(), now(), '[]',
                '{"Author": null, "Labels": [], "RepositoryIds": [], "Text": null}');
            """);

        migrationBuilder.CreateTable(
            name: "RuleRuns",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                RuleId = table.Column<long>(type: "bigint", nullable: false),
                EventKey = table.Column<string>(type: "text", nullable: false),
                IssueId = table.Column<long>(type: "bigint", nullable: false),
                RepoName = table.Column<string>(type: "text", nullable: false),
                Number = table.Column<int>(type: "integer", nullable: false),
                FiredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Steps = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RuleRuns", x => x.Id);
                table.ForeignKey(
                    name: "FK_RuleRuns_Rules_RuleId",
                    column: x => x.RuleId,
                    principalTable: "Rules",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RuleRuns_RuleId_EventKey",
            table: "RuleRuns",
            columns: new[] { "RuleId", "EventKey" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_RuleRuns_RuleId_FiredAt",
            table: "RuleRuns",
            columns: new[] { "RuleId", "FiredAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RuleRuns");

        migrationBuilder.DropTable(
            name: "Rules");
    }
}
