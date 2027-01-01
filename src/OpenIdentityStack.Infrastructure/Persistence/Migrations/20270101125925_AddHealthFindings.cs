using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddHealthFindings : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "FindingId",
            table: "AccessRequestEmails",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "HealthNotice",
            table: "AccessRequestEmails",
            type: "text",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "HealthFindings",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Category = table.Column<string>(type: "text", nullable: false),
                Target = table.Column<string>(type: "text", nullable: false),
                Severity = table.Column<string>(type: "text", nullable: false),
                Threshold = table.Column<string>(type: "text", nullable: false),
                FirstSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                LastSeen = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                AcknowledgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                AcknowledgedBy = table.Column<string>(type: "text", nullable: true),
                AcknowledgedThreshold = table.Column<string>(type: "text", nullable: true),
                ResolvedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                Unknown = table.Column<bool>(type: "boolean", nullable: false),
                Revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HealthFindings", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "HealthObservations",
            columns: table => new
            {
                Category = table.Column<string>(type: "text", nullable: false),
                LastSuccess = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                AttemptedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                Unknown = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HealthObservations", x => x.Category);
            });

        migrationBuilder.CreateTable(
            name: "HealthSubscriptions",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                Revision = table.Column<Guid>(type: "uuid", nullable: false),
                Categories = table.Column<string[]>(type: "text[]", nullable: false),
                Severities = table.Column<string[]>(type: "text[]", nullable: false),
                Recipients = table.Column<string[]>(type: "text[]", nullable: false),
                Recovery = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_HealthSubscriptions", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AccessRequestEmails_FindingId_Administrator_HealthNotice",
            table: "AccessRequestEmails",
            columns: new[] { "FindingId", "Administrator", "HealthNotice" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_HealthFindings_Category_Target",
            table: "HealthFindings",
            columns: new[] { "Category", "Target" },
            unique: true,
            filter: "\"ResolvedAt\" IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "HealthFindings");

        migrationBuilder.DropTable(
            name: "HealthObservations");

        migrationBuilder.DropTable(
            name: "HealthSubscriptions");

        migrationBuilder.DropIndex(
            name: "IX_AccessRequestEmails_FindingId_Administrator_HealthNotice",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "FindingId",
            table: "AccessRequestEmails");

        migrationBuilder.DropColumn(
            name: "HealthNotice",
            table: "AccessRequestEmails");
    }
}
