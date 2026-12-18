using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddAccessMailSettings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AccessMailSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                Revision = table.Column<Guid>(type: "uuid", nullable: false),
                Enabled = table.Column<bool>(type: "boolean", nullable: false),
                Host = table.Column<string>(type: "text", nullable: false),
                Port = table.Column<int>(type: "integer", nullable: false),
                Username = table.Column<string>(type: "text", nullable: true),
                ProtectedPassword = table.Column<string>(type: "text", nullable: true),
                From = table.Column<string>(type: "text", nullable: false),
                Administrators = table.Column<string[]>(type: "text[]", nullable: false),
                ReviewUrl = table.Column<string>(type: "text", nullable: false),
                AccountUrl = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccessMailSettings", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccessMailSettings");
    }
}
