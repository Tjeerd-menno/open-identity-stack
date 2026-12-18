using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddMailTemplateVersions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AccessMailTemplateVersions",
            columns: table => new
            {
                Kind = table.Column<string>(type: "text", nullable: false),
                Number = table.Column<int>(type: "integer", nullable: false),
                Revision = table.Column<Guid>(type: "uuid", nullable: false),
                Subject = table.Column<string>(type: "text", nullable: false),
                Body = table.Column<string>(type: "text", nullable: false),
                PublishedBy = table.Column<string>(type: "text", nullable: true),
                PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                RestoredFrom = table.Column<int>(type: "integer", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AccessMailTemplateVersions", x => new { x.Kind, x.Number });
            });

        migrationBuilder.Sql("""
            INSERT INTO "AccessMailTemplateVersions" ("Kind", "Number", "Revision", "Subject", "Body")
            SELECT "Kind", 1, "Revision", "Subject", "Body" FROM "AccessMailTemplates";
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AccessMailTemplateVersions");
    }
}
