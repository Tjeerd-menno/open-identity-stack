using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddRoleAccessRequests : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RoleAccessRequests",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                RoleId = table.Column<Guid>(type: "uuid", nullable: false),
                DurationMinutes = table.Column<int>(type: "integer", nullable: false),
                Justification = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Approved = table.Column<bool>(type: "boolean", nullable: true),
                Reviewer = table.Column<string>(type: "text", nullable: true),
                ReviewedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                GrantedUntil = table.Column<long>(type: "bigint", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RoleAccessRequests", x => x.Id);
                table.ForeignKey(
                    name: "FK_RoleAccessRequests_Roles_RoleId",
                    column: x => x.RoleId,
                    principalTable: "Roles",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_RoleAccessRequests_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_RoleAccessRequests_RoleId",
            table: "RoleAccessRequests",
            column: "RoleId");

        migrationBuilder.CreateIndex(
            name: "IX_RoleAccessRequests_UserId_RoleId",
            table: "RoleAccessRequests",
            columns: new[] { "UserId", "RoleId" },
            unique: true,
            filter: "\"Approved\" IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "RoleAccessRequests");
    }
}
