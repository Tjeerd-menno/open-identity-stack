using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Npgsql;
using OpenIdentityStack.Infrastructure.Persistence.Migrations;

namespace OpenIdentityStack.Infrastructure.Tests.Persistence.Applications;

public sealed class ApplicationPermissionMigrationTests
{
    [Fact]
    public async Task Migration_MapsLegacyPermissionsAndKeepsFirstOccurrenceOrder()
    {
        string? server = Environment.GetEnvironmentVariable("OIS_FEDERATION_TEST_POSTGRES");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(server), "The application permission migration uses PostgreSQL jsonb.");

        await using var connection = new NpgsqlConnection(server);
        await connection.OpenAsync();
        await using NpgsqlTransaction transaction = await connection.BeginTransactionAsync();
        await using NpgsqlCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SET LOCAL search_path TO pg_temp;
            CREATE TEMP TABLE "Roles" ("Permissions" jsonb NOT NULL);
            INSERT INTO "Roles" VALUES ('[
                "clients:read", "users:read", "clients:manage-secrets",
                "service-accounts:rotate-secret", "service-accounts:manage-certificates",
                "clients:*", "service-accounts:*", "applications:*", "clients:delete",
                "clients:write", "service-accounts:read", "service-accounts:delete", "service-accounts:write"
            ]');
            """;
        await command.ExecuteNonQueryAsync();

        command.CommandText = new MigrateApplicationRolePermissions().UpOperations.Single().ShouldBeOfType<SqlOperation>().Sql;
        (await command.ExecuteNonQueryAsync()).ShouldBe(1);

        command.CommandText = """SELECT ARRAY(SELECT jsonb_array_elements_text("Permissions")) FROM "Roles" """;
        string[] permissions = (await command.ExecuteScalarAsync()).ShouldBeOfType<string[]>();
        permissions.ShouldBe([
            "applications:read", "users:read", "applications:manage-credentials",
            "applications:manage-certificates", "applications:*", "applications:delete", "applications:write"
        ]);
    }
}
