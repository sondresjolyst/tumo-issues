using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace TumoIssues.Api.Migrations;

/// <inheritdoc />
public partial class _20261220204321_AddIssueModel : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "Repositories",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                FullName = table.Column<string>(type: "text", nullable: false),
                Private = table.Column<bool>(type: "boolean", nullable: false),
                Archived = table.Column<bool>(type: "boolean", nullable: false),
                HtmlUrl = table.Column<string>(type: "text", nullable: false),
                RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Repositories", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "WebhookDeliveries",
            columns: table => new
            {
                DeliveryId = table.Column<Guid>(type: "uuid", nullable: false),
                Event = table.Column<string>(type: "text", nullable: false),
                ReceivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WebhookDeliveries", x => x.DeliveryId);
            });

        migrationBuilder.CreateTable(
            name: "Issues",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false),
                RepositoryId = table.Column<long>(type: "bigint", nullable: false),
                Number = table.Column<int>(type: "integer", nullable: false),
                Title = table.Column<string>(type: "text", nullable: false),
                Body = table.Column<string>(type: "text", nullable: false),
                State = table.Column<string>(type: "text", nullable: false),
                StateReason = table.Column<string>(type: "text", nullable: true),
                AuthorId = table.Column<long>(type: "bigint", nullable: false),
                AuthorLogin = table.Column<string>(type: "text", nullable: false),
                AuthorIsBot = table.Column<bool>(type: "boolean", nullable: false),
                IsPullRequest = table.Column<bool>(type: "boolean", nullable: false),
                MergedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                ClosedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                HtmlUrl = table.Column<string>(type: "text", nullable: false),
                LastOwnerReplyAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastOtherActivityAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Labels = table.Column<string>(type: "jsonb", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Issues", x => x.Id);
                table.ForeignKey(
                    name: "FK_Issues_Repositories_RepositoryId",
                    column: x => x.RepositoryId,
                    principalTable: "Repositories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "SyncStates",
            columns: table => new
            {
                RepositoryId = table.Column<long>(type: "bigint", nullable: false),
                LastSyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastWebhookAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SyncStates", x => x.RepositoryId);
                table.ForeignKey(
                    name: "FK_SyncStates_Repositories_RepositoryId",
                    column: x => x.RepositoryId,
                    principalTable: "Repositories",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "Comments",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false),
                IssueId = table.Column<long>(type: "bigint", nullable: false),
                AuthorId = table.Column<long>(type: "bigint", nullable: false),
                AuthorLogin = table.Column<string>(type: "text", nullable: false),
                AuthorIsBot = table.Column<bool>(type: "boolean", nullable: false),
                Body = table.Column<string>(type: "text", nullable: false),
                CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Comments", x => x.Id);
                table.ForeignKey(
                    name: "FK_Comments_Issues_IssueId",
                    column: x => x.IssueId,
                    principalTable: "Issues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "PlanItems",
            columns: table => new
            {
                IssueId = table.Column<long>(type: "bigint", nullable: false),
                Column = table.Column<string>(type: "text", nullable: false),
                PreviousColumn = table.Column<string>(type: "text", nullable: true),
                Priority = table.Column<string>(type: "text", nullable: false),
                Note = table.Column<string>(type: "text", nullable: true),
                Rank = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PlanItems", x => x.IssueId);
                table.ForeignKey(
                    name: "FK_PlanItems_Issues_IssueId",
                    column: x => x.IssueId,
                    principalTable: "Issues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "InboxEntries",
            columns: table => new
            {
                Id = table.Column<long>(type: "bigint", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                IssueId = table.Column<long>(type: "bigint", nullable: false),
                CommentId = table.Column<long>(type: "bigint", nullable: true),
                Kind = table.Column<string>(type: "text", nullable: false),
                ActorId = table.Column<long>(type: "bigint", nullable: false),
                ActorLogin = table.Column<string>(type: "text", nullable: false),
                ActorIsBot = table.Column<bool>(type: "boolean", nullable: false),
                OccurredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                TriagedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InboxEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_InboxEntries_Comments_CommentId",
                    column: x => x.CommentId,
                    principalTable: "Comments",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_InboxEntries_Issues_IssueId",
                    column: x => x.IssueId,
                    principalTable: "Issues",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_Comments_IssueId_CreatedAt",
            table: "Comments",
            columns: new[] { "IssueId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_InboxEntries_CommentId",
            table: "InboxEntries",
            column: "CommentId");

        migrationBuilder.CreateIndex(
            name: "IX_InboxEntries_IssueId_CommentId",
            table: "InboxEntries",
            columns: new[] { "IssueId", "CommentId" },
            unique: true)
            .Annotation("Npgsql:NullsDistinct", false);

        migrationBuilder.CreateIndex(
            name: "IX_InboxEntries_TriagedAt_OccurredAt",
            table: "InboxEntries",
            columns: new[] { "TriagedAt", "OccurredAt" });

        migrationBuilder.CreateIndex(
            name: "IX_Issues_RepositoryId_Number",
            table: "Issues",
            columns: new[] { "RepositoryId", "Number" });

        migrationBuilder.CreateIndex(
            name: "IX_Issues_RepositoryId_State_IsPullRequest",
            table: "Issues",
            columns: new[] { "RepositoryId", "State", "IsPullRequest" });

        migrationBuilder.CreateIndex(
            name: "IX_Repositories_FullName",
            table: "Repositories",
            column: "FullName");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "InboxEntries");

        migrationBuilder.DropTable(
            name: "PlanItems");

        migrationBuilder.DropTable(
            name: "SyncStates");

        migrationBuilder.DropTable(
            name: "WebhookDeliveries");

        migrationBuilder.DropTable(
            name: "Comments");

        migrationBuilder.DropTable(
            name: "Issues");

        migrationBuilder.DropTable(
            name: "Repositories");
    }
}
