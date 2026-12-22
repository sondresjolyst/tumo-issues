using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261222082206_PullRequestLinks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PullRequestLinks",
            columns: table => new
            {
                RepositoryId = table.Column<long>(type: "bigint", nullable: false),
                PullRequestNumber = table.Column<int>(type: "integer", nullable: false),
                IssueNumber = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PullRequestLinks", x => new { x.RepositoryId, x.PullRequestNumber, x.IssueNumber });
                table.ForeignKey(
                    name: "FK_PullRequestLinks_Repositories_RepositoryId",
                    column: x => x.RepositoryId,
                    principalTable: "Repositories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PullRequestLinks_RepositoryId_IssueNumber",
            table: "PullRequestLinks",
            columns: new[] { "RepositoryId", "IssueNumber" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PullRequestLinks");
    }
}
