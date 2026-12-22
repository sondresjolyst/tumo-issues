using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261222093849_BulkRuns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "BulkRuns",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Action = table.Column<string>(type: "text", nullable: false),
                Label = table.Column<string>(type: "text", nullable: true),
                Total = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_BulkRuns", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_BulkRuns_CreatedAt",
            table: "BulkRuns",
            column: "CreatedAt");

        migrationBuilder.AddForeignKey(
            name: "FK_OwnerWrites_BulkRuns_BulkRunId",
            table: "OwnerWrites",
            column: "BulkRunId",
            principalTable: "BulkRuns",
            principalColumn: "Id",
            onDelete: ReferentialAction.Cascade);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_OwnerWrites_BulkRuns_BulkRunId",
            table: "OwnerWrites");

        migrationBuilder.DropTable(
            name: "BulkRuns");
    }
}
