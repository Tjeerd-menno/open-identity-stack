using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddAccessRequestEmails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AccessRequestEmails",
            columns: table => new
            {
                RequestId = table.Column<Guid>(type: "uuid", nullable: false),
                Administrator = table.Column<string>(type: "text", nullable: false),
                AvailableAt = table.Column<long>(type: "bigint", nullable: false),
                Failures = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccessRequestEmails", x => new { x.RequestId, x.Administrator });
                table.ForeignKey(
                    name: "FK_AccessRequestEmails_RoleAccessRequests_RequestId",
                    column: x => x.RequestId,
                    principalTable: "RoleAccessRequests",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AccessRequestEmails_AvailableAt",
            table: "AccessRequestEmails",
            column: "AvailableAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccessRequestEmails");
    }
}
