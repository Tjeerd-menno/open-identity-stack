using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OpenIdentityStack.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class AddDirectoryProvisioning : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "DirectoryDisabled",
            table: "Users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<bool>(
            name: "LocalSuspension",
            table: "Users",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.CreateTable(
            name: "DirectoryGroups",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Source = table.Column<string>(type: "text", nullable: false),
                ExternalId = table.Column<string>(type: "text", nullable: false),
                DisplayName = table.Column<string>(type: "text", nullable: false),
                NormalizedName = table.Column<string>(type: "text", nullable: false),
                FromLogin = table.Column<bool>(type: "boolean", nullable: false),
                LoginProviderId = table.Column<Guid>(type: "uuid", nullable: true),
                LocalId = table.Column<Guid>(type: "uuid", nullable: true),
                ApprovedAccess = table.Column<string>(type: "text", nullable: true),
                Revision = table.Column<long>(type: "bigint", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DirectoryGroups", x => x.Id);
                table.ForeignKey(
                    name: "FK_DirectoryGroups_Groups_LocalId",
                    column: x => x.LocalId,
                    principalTable: "Groups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.SetNull);
            });

        migrationBuilder.CreateTable(
            name: "DirectoryUsers",
            columns: table => new
            {
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                Source = table.Column<string>(type: "text", nullable: false),
                ExternalId = table.Column<string>(type: "text", nullable: false),
                UserName = table.Column<string>(type: "text", nullable: false),
                NormalizedName = table.Column<string>(type: "text", nullable: false),
                Deleted = table.Column<bool>(type: "boolean", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DirectoryUsers", x => x.UserId);
                table.ForeignKey(
                    name: "FK_DirectoryUsers_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ProvisioningEvents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Source = table.Column<string>(type: "text", nullable: false),
                Operation = table.Column<string>(type: "text", nullable: false),
                CorrelationId = table.Column<string>(type: "text", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                Timestamp = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ProvisioningEvents", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "DirectoryContributions",
            columns: table => new
            {
                ExternalGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false),
                GroupId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DirectoryContributions", x => new { x.ExternalGroupId, x.UserId });
                table.ForeignKey(
                    name: "FK_DirectoryContributions_DirectoryGroups_ExternalGroupId",
                    column: x => x.ExternalGroupId,
                    principalTable: "DirectoryGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_DirectoryContributions_Groups_GroupId",
                    column: x => x.GroupId,
                    principalTable: "Groups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_DirectoryContributions_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "DirectoryMember",
            columns: table => new
            {
                ExternalGroupId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<Guid>(type: "uuid", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DirectoryMember", x => new { x.ExternalGroupId, x.UserId });
                table.ForeignKey(
                    name: "FK_DirectoryMember_DirectoryGroups_ExternalGroupId",
                    column: x => x.ExternalGroupId,
                    principalTable: "DirectoryGroups",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_DirectoryMember_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryContributions_GroupId",
            table: "DirectoryContributions",
            column: "GroupId");

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryContributions_UserId",
            table: "DirectoryContributions",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryGroups_LocalId",
            table: "DirectoryGroups",
            column: "LocalId");

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryGroups_Source_ExternalId",
            table: "DirectoryGroups",
            columns: new[] { "Source", "ExternalId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryMember_UserId",
            table: "DirectoryMember",
            column: "UserId");

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryUsers_Source_ExternalId",
            table: "DirectoryUsers",
            columns: new[] { "Source", "ExternalId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_DirectoryUsers_Source_NormalizedName",
            table: "DirectoryUsers",
            columns: new[] { "Source", "NormalizedName" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProvisioningEvents_CorrelationId",
            table: "ProvisioningEvents",
            column: "CorrelationId");

        migrationBuilder.CreateIndex(
            name: "IX_ProvisioningEvents_Source_Timestamp",
            table: "ProvisioningEvents",
            columns: new[] { "Source", "Timestamp" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "DirectoryContributions");

        migrationBuilder.DropTable(
            name: "DirectoryMember");

        migrationBuilder.DropTable(
            name: "DirectoryUsers");

        migrationBuilder.DropTable(
            name: "ProvisioningEvents");

        migrationBuilder.DropTable(
            name: "DirectoryGroups");

        migrationBuilder.DropColumn(
            name: "DirectoryDisabled",
            table: "Users");

        migrationBuilder.DropColumn(
            name: "LocalSuspension",
            table: "Users");
    }
}
