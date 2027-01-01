using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20270101144838_OwnerWriteClaimedAt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "ClaimedAt",
            table: "OwnerWrites",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ClaimedAt",
            table: "OwnerWrites");
    }
}
