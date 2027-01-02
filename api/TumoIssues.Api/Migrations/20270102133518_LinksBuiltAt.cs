using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20270102133518_LinksBuiltAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "LinksBuiltAt",
            table: "Issues",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_Issues_LinksBuiltFromEarlierBody",
            table: "Issues",
            column: "Id",
            filter: "\"IsPullRequest\" AND \"DeletedAt\" IS NULL AND \"LinksBuiltAt\" <> \"UpdatedAt\"");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_Issues_LinksBuiltFromEarlierBody",
            table: "Issues");

        migrationBuilder.DropColumn(
            name: "LinksBuiltAt",
            table: "Issues");
    }
}
