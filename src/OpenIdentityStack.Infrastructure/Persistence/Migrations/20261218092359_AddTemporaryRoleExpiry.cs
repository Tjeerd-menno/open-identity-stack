using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddTemporaryRoleExpiry : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<long>(
            name: "ExpiresAtUnixSeconds",
            table: "RoleAssignments",
            type: "bigint",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_RoleAssignments_ExpiresAtUnixSeconds",
            table: "RoleAssignments",
            column: "ExpiresAtUnixSeconds");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A downgrade must never promote temporary assignments to permanent grants.
        migrationBuilder.Sql("""DELETE FROM "RoleAssignments" WHERE "ExpiresAtUnixSeconds" IS NOT NULL""");

        migrationBuilder.DropIndex(
            name: "IX_RoleAssignments_ExpiresAtUnixSeconds",
            table: "RoleAssignments");

        migrationBuilder.DropColumn(
            name: "ExpiresAtUnixSeconds",
            table: "RoleAssignments");
    }
}
