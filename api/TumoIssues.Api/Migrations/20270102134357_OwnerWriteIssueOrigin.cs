using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20270102134357_OwnerWriteIssueOrigin : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_OwnerWrites_IssueId_Origin",
            table: "OwnerWrites",
            columns: new[] { "IssueId", "Origin" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_OwnerWrites_IssueId_Origin",
            table: "OwnerWrites");
    }
}
