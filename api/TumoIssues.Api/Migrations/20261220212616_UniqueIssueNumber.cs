using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261220212616_UniqueIssueNumber : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Issues_RepositoryId_Number",
            table: "Issues");

        migrationBuilder.CreateIndex(
            name: "IX_Issues_RepositoryId_Number",
            table: "Issues",
            columns: new[] { "RepositoryId", "Number" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Issues_RepositoryId_Number",
            table: "Issues");

        migrationBuilder.CreateIndex(
            name: "IX_Issues_RepositoryId_Number",
            table: "Issues",
            columns: new[] { "RepositoryId", "Number" });
    }
}
