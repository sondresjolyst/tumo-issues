using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261220220818_InboxFirstTimeIndexes : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_Issues_RepositoryId_AuthorId_CreatedAt",
            table: "Issues",
            columns: new[] { "RepositoryId", "AuthorId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Comments_AuthorId_CreatedAt",
            table: "Comments",
            columns: new[] { "AuthorId", "CreatedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Issues_RepositoryId_AuthorId_CreatedAt",
            table: "Issues");

        migrationBuilder.DropIndex(
            name: "IX_Comments_AuthorId_CreatedAt",
            table: "Comments");
    }
}
