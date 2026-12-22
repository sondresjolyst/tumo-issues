using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261222083346_OwnerWrites : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "OwnerWrites",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Kind = table.Column<string>(type: "text", nullable: false),
                IssueId = table.Column<long>(type: "bigint", nullable: false),
                Value = table.Column<string>(type: "text", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                Code = table.Column<string>(type: "text", nullable: true),
                RuleRunId = table.Column<long>(type: "bigint", nullable: true),
                BulkRunId = table.Column<long>(type: "bigint", nullable: true),
                Position = table.Column<int>(type: "integer", nullable: false),
                Attempts = table.Column<int>(type: "integer", nullable: false),
                EchoPending = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                NotBefore = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_OwnerWrites", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_OwnerWrites_BulkRunId_Position",
            table: "OwnerWrites",
            columns: new[] { "BulkRunId", "Position" });

        migrationBuilder.CreateIndex(
            name: "IX_OwnerWrites_Status_NotBefore_Id",
            table: "OwnerWrites",
            columns: new[] { "Status", "NotBefore", "Id" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "OwnerWrites");
    }
}
