using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class NativeLocalAuthentication : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "AuthenticatedAt",
            table: "UserSessions",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AuthenticationMethod",
            table: "UserSessions",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AuthenticationPolicy",
            table: "UserSessions",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "IsPasswordless",
            table: "Users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<string>(
            name: "RelyingParty",
            table: "Passkeys",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "FactorRecoveryCodes",
            columns: table => new
            {
                Id = table.Column<string>(type: "text", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FactorRecoveryCodes", x => x.Id);
                table.ForeignKey(
                    name: "FK_FactorRecoveryCodes_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "LocalChallenges",
            columns: table => new
            {
                Id = table.Column<string>(type: "text", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: false),
                Purpose = table.Column<string>(type: "text", nullable: false),
                Created = table.Column<long>(type: "bigint", nullable: false),
                Expires = table.Column<long>(type: "bigint", nullable: false),
                ProtectedState = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_LocalChallenges", x => x.Id);
                table.ForeignKey(
                    name: "FK_LocalChallenges_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FactorRecoveryCodes_UserId",
            table: "FactorRecoveryCodes",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_LocalChallenges_Expires",
            table: "LocalChallenges",
            column: "Expires");

        migrationBuilder.CreateIndex(
            name: "IX_LocalChallenges_UserId",
            table: "LocalChallenges",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "FactorRecoveryCodes");

        migrationBuilder.DropTable(
            name: "LocalChallenges");

        migrationBuilder.DropColumn(
            name: "AuthenticatedAt",
            table: "UserSessions");

        migrationBuilder.DropColumn(
            name: "AuthenticationMethod",
            table: "UserSessions");

        migrationBuilder.DropColumn(
            name: "AuthenticationPolicy",
            table: "UserSessions");

        migrationBuilder.DropColumn(
            name: "IsPasswordless",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "RelyingParty",
            table: "Passkeys");
    }
}
