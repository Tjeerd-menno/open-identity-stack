using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class SelfServiceAccounts : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ProfileRevision",
            table: "Users",
            type: "uuid",
            nullable: false,
            defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

        migrationBuilder.AddColumn<bool>(
            name: "RequiresPasswordChange",
            table: "Users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "AccountMail",
            table: "AccessRequestEmails",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<Guid>(
            name: "ActionRevision",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ProtectedAccountMessage",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AccountActions",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Purpose = table.Column<int>(type: "integer", nullable: false),
                Revision = table.Column<Guid>(type: "uuid", nullable: false),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: false),
                ExpiresAt = table.Column<long>(type: "bigint", nullable: false),
                RequestedAt = table.Column<long>(type: "bigint", nullable: false),
                Destination = table.Column<string>(type: "text", nullable: false),
                Proof = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccountActions", x => new { x.UserId, x.Purpose });
                table.ForeignKey(
                    name: "FK_AccountActions_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AccountActions_Revision",
            table: "AccountActions",
            column: "Revision",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccountActions");

        migrationBuilder.DropColumn(
            name: "ProfileRevision",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "RequiresPasswordChange",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "AccountMail",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "ActionRevision",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "ProtectedAccountMessage",
            table: "AccessRequestEmails");
    }
}
