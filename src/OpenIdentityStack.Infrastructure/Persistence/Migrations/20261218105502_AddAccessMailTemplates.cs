using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddAccessMailTemplates : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ProtectedTestMessage",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TemplateTestKind",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AccessMailTemplates",
            columns: table => new
            {
                Kind = table.Column<string>(type: "text", nullable: false),
                Revision = table.Column<Guid>(type: "uuid", nullable: false),
                Subject = table.Column<string>(type: "text", nullable: false),
                Body = table.Column<string>(type: "text", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccessMailTemplates", x => x.Kind);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccessMailTemplates");

        migrationBuilder.DropColumn(
            name: "ProtectedTestMessage",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "TemplateTestKind",
            table: "AccessRequestEmails");
    }
}
