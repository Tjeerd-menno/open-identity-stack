using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddEmailDeliveryHistory : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKey(
            name: "PK_AccessRequestEmails",
            table: "AccessRequestEmails");

        migrationBuilder.AlterColumn<Guid>(
            name: "RequestId",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");

        migrationBuilder.AddColumn<Guid>(
            name: "Id",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: false,
            defaultValueSql: "gen_random_uuid()");

        migrationBuilder.AddColumn<long>(
            name: "LastAttemptAt",
            table: "AccessRequestEmails",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LastError",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "QueuedAt",
            table: "AccessRequestEmails",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<string>(
            name: "Recipient",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "SentAt",
            table: "AccessRequestEmails",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Status",
            table: "AccessRequestEmails",
            type: "text",
            nullable: false,
            defaultValue: "pending");

        migrationBuilder.Sql("""
            UPDATE "AccessRequestEmails" AS mail
            SET "QueuedAt" = (EXTRACT(EPOCH FROM CASE WHEN mail."Administrator" = ''
                THEN COALESCE(r."ReviewedAt", r."RequestedAt") ELSE r."RequestedAt" END) * 1000)::bigint,
                "Status" = CASE WHEN mail."Failures" > 0 THEN 'failed' ELSE 'pending' END,
                "LastError" = CASE WHEN mail."Failures" > 0 THEN 'Error details unavailable before history was enabled.' END
            FROM "RoleAccessRequests" AS r WHERE mail."RequestId" = r."Id";
            """);

        migrationBuilder.AddPrimaryKey(
            name: "PK_AccessRequestEmails",
            table: "AccessRequestEmails",
            column: "Id");

        migrationBuilder.CreateIndex(
            name: "IX_AccessRequestEmails_QueuedAt",
            table: "AccessRequestEmails",
            column: "QueuedAt");

        migrationBuilder.CreateIndex(
            name: "IX_AccessRequestEmails_RequestId_Administrator",
            table: "AccessRequestEmails",
            columns: new[] { "RequestId", "Administrator" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AccessRequestEmails_Status_QueuedAt",
            table: "AccessRequestEmails",
            columns: new[] { "Status", "QueuedAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DELETE FROM "AccessRequestEmails" WHERE "RequestId" IS NULL OR "Status" IN ('sent', 'skipped');
            """);

        migrationBuilder.DropPrimaryKey(
            name: "PK_AccessRequestEmails",
            table: "AccessRequestEmails");

        migrationBuilder.DropIndex(
            name: "IX_AccessRequestEmails_QueuedAt",
            table: "AccessRequestEmails");

        migrationBuilder.DropIndex(
            name: "IX_AccessRequestEmails_RequestId_Administrator",
            table: "AccessRequestEmails");

        migrationBuilder.DropIndex(
            name: "IX_AccessRequestEmails_Status_QueuedAt",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "Id",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "LastAttemptAt",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "LastError",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "QueuedAt",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "Recipient",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "SentAt",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "Status",
            table: "AccessRequestEmails");

        migrationBuilder.AlterColumn<Guid>(
            name: "RequestId",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
            oldClrType: typeof(Guid),
            oldType: "uuid",
            oldNullable: true);

        migrationBuilder.AddPrimaryKey(
            name: "PK_AccessRequestEmails",
            table: "AccessRequestEmails",
            columns: new[] { "RequestId", "Administrator" });
    }
}
