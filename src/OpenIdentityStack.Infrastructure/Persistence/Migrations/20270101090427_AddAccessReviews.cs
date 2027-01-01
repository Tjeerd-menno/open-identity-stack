using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddAccessReviews : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ReviewId",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ReviewNotice",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ReviewerId",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AccessReviews",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Scope = table.Column<string>(type: "text", nullable: false),
                TargetId = table.Column<Guid>(type: "uuid", nullable: false),
                Target = table.Column<string>(type: "text", nullable: false),
                ReviewerId = table.Column<Guid>(type: "uuid", nullable: true),
                DueAt = table.Column<long>(type: "bigint", nullable: false),
                State = table.Column<string>(type: "text", nullable: false),
                Revision = table.Column<long>(type: "bigint", nullable: false),
                OpenedAt = table.Column<long>(type: "bigint", nullable: true),
                IntervalDays = table.Column<int>(type: "integer", nullable: false),
                NextRun = table.Column<long>(type: "bigint", nullable: true),
                Paused = table.Column<bool>(type: "boolean", nullable: false),
                ScheduleId = table.Column<Guid>(type: "uuid", nullable: true),
                Occurrence = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccessReviews", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "AccessReviewItems",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ReviewId = table.Column<Guid>(type: "uuid", nullable: false),
                Snapshot = table.Column<string>(type: "text", nullable: false),
                ReviewerId = table.Column<Guid>(type: "uuid", nullable: true),
                Revision = table.Column<long>(type: "bigint", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                Decision = table.Column<string>(type: "text", nullable: true),
                Reason = table.Column<string>(type: "text", nullable: true),
                DecidedBy = table.Column<Guid>(type: "uuid", nullable: true),
                DecidedAt = table.Column<long>(type: "bigint", nullable: true),
                Outcome = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccessReviewItems", x => x.Id);
                table.ForeignKey(
                    name: "FK_AccessReviewItems_AccessReviews_ReviewId",
                    column: x => x.ReviewId,
                    principalTable: "AccessReviews",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AccessRequestEmails_ReviewId_ReviewerId_ReviewNotice",
            table: "AccessRequestEmails",
            columns: new[] { "ReviewId", "ReviewerId", "ReviewNotice" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AccessReviewItems_ReviewerId_ReviewId",
            table: "AccessReviewItems",
            columns: new[] { "ReviewerId", "ReviewId" });

        migrationBuilder.CreateIndex(
            name: "IX_AccessReviewItems_ReviewId",
            table: "AccessReviewItems",
            column: "ReviewId");

        migrationBuilder.CreateIndex(
            name: "IX_AccessReviews_NextRun",
            table: "AccessReviews",
            column: "NextRun");

        migrationBuilder.CreateIndex(
            name: "IX_AccessReviews_ScheduleId_Occurrence",
            table: "AccessReviews",
            columns: new[] { "ScheduleId", "Occurrence" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccessReviewItems");

        migrationBuilder.DropTable(
            name: "AccessReviews");

        migrationBuilder.DropIndex(
            name: "IX_AccessRequestEmails_ReviewId_ReviewerId_ReviewNotice",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "ReviewId",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "ReviewNotice",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "ReviewerId",
            table: "AccessRequestEmails");
    }
}
