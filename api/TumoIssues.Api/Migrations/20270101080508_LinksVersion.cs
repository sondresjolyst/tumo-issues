using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20270101080508_LinksVersion : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "LinksVersion",
            table: "Issues",
            type: "integer",
            nullable: false,
            defaultValue: 1);

        // Every stored pull request had its links built by version 1 of the rules on the last start. The app writes
        // the version on every insert, so the default goes back to 0 as for any column EF adds.
        migrationBuilder.AlterColumn<int>(
            name: "LinksVersion",
            table: "Issues",
            type: "integer",
            nullable: false,
            defaultValue: 0,
            oldClrType: typeof(int),
            oldType: "integer",
            oldDefaultValue: 1);

        migrationBuilder.CreateIndex(
            name: "IX_Issues_LinksVersion_Id",
            table: "Issues",
            columns: new[] { "LinksVersion", "Id" },
            filter: "\"IsPullRequest\" AND \"DeletedAt\" IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Issues_LinksVersion_Id",
            table: "Issues");

        migrationBuilder.DropColumn(
            name: "LinksVersion",
            table: "Issues");
    }
}
