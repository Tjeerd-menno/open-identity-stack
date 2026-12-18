using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddAccountPasskeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PasskeyChallenges",
            columns: table => new
            {
                Id = table.Column<string>(type: "text", nullable: false),
                State = table.Column<string>(type: "text", nullable: false),
                ExpiresAt = table.Column<long>(type: "bigint", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: true),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PasskeyChallenges", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "Passkeys",
            columns: table => new
            {
                Id = table.Column<string>(type: "text", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                SecurityVersion = table.Column<long>(type: "bigint", nullable: false),
                Credential = table.Column<string>(type: "text", nullable: false),
                Revision = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Passkeys", x => x.Id);
                table.ForeignKey(
                    name: "FK_Passkeys_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_PasskeyChallenges_ExpiresAt",
            table: "PasskeyChallenges",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_Passkeys_UserId",
            table: "Passkeys",
            column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "PasskeyChallenges");

        migrationBuilder.DropTable(
            name: "Passkeys");
    }
}
