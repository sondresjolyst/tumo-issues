using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace TumoIssues.Api.Migrations;

/// <summary>
/// Moves the plan items from fixed column names to board columns. The steps are ordered by hand, so the existing
/// plan items get their column IDs and ranks before the old columns go.
/// </summary>
public partial class _20261221171717_BoardColumns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BoardColumns",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:IdentitySequenceOptions", "'5', '1', '', '', 'False', '1'")
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Name = table.Column<string>(type: "text", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                Role = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BoardColumns", x => x.Id);
            });

        migrationBuilder.InsertData(
            table: "BoardColumns",
            columns: new[] { "Id", "Name", "Position", "Role" },
            values: new object[,]
            {
                { 1L, "Inbox", 0, "Inbox" },
                { 2L, "Next", 1, "None" },
                { 3L, "Doing", 2, "None" },
                { 4L, "Done", 3, "Done" }
            });

        migrationBuilder.CreateIndex(
            name: "IX_BoardColumns_Role",
            table: "BoardColumns",
            column: "Role",
            unique: true,
            filter: "\"Role\" <> 'None'");

        // Names are unique ignoring case. The model cannot express an index on an expression.
        migrationBuilder.Sql("""CREATE UNIQUE INDEX "IX_BoardColumns_Name_Lower" ON "BoardColumns" (lower("Name"));""");

        migrationBuilder.AddColumn<long>(
            name: "ColumnId",
            table: "PlanItems",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "PreviousColumnId",
            table: "PlanItems",
            type: "bigint",
            nullable: true);

        // An unknown name goes to the Inbox column.
        migrationBuilder.Sql(
            """
            UPDATE "PlanItems" AS p SET
                "ColumnId" = COALESCE((SELECT c."Id" FROM "BoardColumns" AS c WHERE c."Name" = p."Column"), 1),
                "PreviousColumnId" = CASE WHEN p."PreviousColumn" IS NULL THEN NULL
                    ELSE COALESCE((SELECT c."Id" FROM "BoardColumns" AS c WHERE c."Name" = p."PreviousColumn"), 1) END;
            """);

        // Each column is ranked by priority, then the newest issue first. The keys sort bytewise and never end in '0'.
        migrationBuilder.Sql(
            """
            UPDATE "PlanItems" AS p SET "Rank" = 'a' || lpad(r.n::text, 6, '0') || 'V'
            FROM (
                SELECT pi."IssueId", row_number() OVER (
                    PARTITION BY pi."ColumnId"
                    ORDER BY CASE pi."Priority" WHEN 'High' THEN 0 WHEN 'Normal' THEN 1 ELSE 2 END, i."CreatedAt" DESC, pi."IssueId") AS n
                FROM "PlanItems" AS pi
                JOIN "Issues" AS i ON i."Id" = pi."IssueId") AS r
            WHERE p."IssueId" = r."IssueId";
            """);

        migrationBuilder.AlterColumn<long>(
            name: "ColumnId",
            table: "PlanItems",
            type: "bigint",
            nullable: false,
            oldClrType: typeof(long),
            oldType: "bigint",
            oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Rank",
            table: "PlanItems",
            type: "text",
            nullable: false,
            collation: "C",
            oldClrType: typeof(string),
            oldType: "text");

        migrationBuilder.CreateIndex(
            name: "IX_PlanItems_ColumnId_Rank",
            table: "PlanItems",
            columns: new[] { "ColumnId", "Rank" });

        migrationBuilder.CreateIndex(
            name: "IX_PlanItems_PreviousColumnId",
            table: "PlanItems",
            column: "PreviousColumnId");

        migrationBuilder.AddForeignKey(
            name: "FK_PlanItems_BoardColumns_ColumnId",
            table: "PlanItems",
            column: "ColumnId",
            principalTable: "BoardColumns",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.AddForeignKey(
            name: "FK_PlanItems_BoardColumns_PreviousColumnId",
            table: "PlanItems",
            column: "PreviousColumnId",
            principalTable: "BoardColumns",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.DropColumn(
            name: "Column",
            table: "PlanItems");

        migrationBuilder.DropColumn(
            name: "PreviousColumn",
            table: "PlanItems");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Column",
            table: "PlanItems",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PreviousColumn",
            table: "PlanItems",
            type: "text",
            nullable: true);

        // The role columns get the names the old code looks for, whatever they are called now.
        migrationBuilder.Sql(
            """
            UPDATE "PlanItems" AS p SET
                "Column" = (SELECT CASE c."Role" WHEN 'Inbox' THEN 'Inbox' WHEN 'Done' THEN 'Done' ELSE c."Name" END
                    FROM "BoardColumns" AS c WHERE c."Id" = p."ColumnId"),
                "PreviousColumn" = (SELECT CASE c."Role" WHEN 'Inbox' THEN 'Inbox' WHEN 'Done' THEN 'Done' ELSE c."Name" END
                    FROM "BoardColumns" AS c WHERE c."Id" = p."PreviousColumnId");
            """);

        migrationBuilder.AlterColumn<string>(
            name: "Column",
            table: "PlanItems",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text",
            oldNullable: true);

        migrationBuilder.DropForeignKey(
            name: "FK_PlanItems_BoardColumns_ColumnId",
            table: "PlanItems");

        migrationBuilder.DropForeignKey(
            name: "FK_PlanItems_BoardColumns_PreviousColumnId",
            table: "PlanItems");

        migrationBuilder.DropIndex(
            name: "IX_PlanItems_ColumnId_Rank",
            table: "PlanItems");

        migrationBuilder.DropIndex(
            name: "IX_PlanItems_PreviousColumnId",
            table: "PlanItems");

        migrationBuilder.DropColumn(
            name: "ColumnId",
            table: "PlanItems");

        migrationBuilder.DropColumn(
            name: "PreviousColumnId",
            table: "PlanItems");

        migrationBuilder.AlterColumn<string>(
            name: "Rank",
            table: "PlanItems",
            type: "text",
            nullable: false,
            oldClrType: typeof(string),
            oldType: "text",
            oldCollation: "C");

        migrationBuilder.DropTable(
            name: "BoardColumns");
    }
}
