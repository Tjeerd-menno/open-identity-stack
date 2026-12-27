using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using OpenIdentityStack.Infrastructure.Persistence.Migrations;

namespace OpenIdentityStack.Infrastructure.Tests.Persistence.Applications;

public sealed class ApplicationMigrationSqlTests
{
    [Theory]
    [InlineData(typeof(BackfillClientsToApplications))]
    [InlineData(typeof(BackfillServiceAccountsToApplications))]
    public void BackfillMigrations_GenerateNewApplicationIds(Type migrationType)
    {
        var migration = (Migration)Activator.CreateInstance(migrationType)!;
        string sql = string.Join(
            Environment.NewLine,
            migration.UpOperations.OfType<SqlOperation>().Select(operation => operation.Sql));

        sql.ShouldContain("gen_random_uuid()");
        sql.ShouldNotContain("c.\"Id\",");
        sql.ShouldNotContain("s.\"Id\",");
    }

    [Fact]
    public void CleanupMigration_DropsLegacyApplicationTablesInDependencyOrder()
    {
        string[] droppedTables = new DropLegacyApplicationTables().UpOperations
            .OfType<DropTableOperation>()
            .Select(operation => operation.Name)
            .ToArray();

        droppedTables.ShouldBe(
        [
            "ClientCertificates",
            "ClientCredentials",
            "ServiceAccounts",
            "Clients"
        ]);
    }

    [Fact]
    public void AddUnifiedApplications_CreatesProfileColumnAndIndex()
    {
        IReadOnlyList<MigrationOperation> operations = new AddUnifiedApplications().UpOperations;

        CreateTableOperation applications = operations
            .OfType<CreateTableOperation>()
            .Single(operation => operation.Name == "Applications");
        applications.Columns.Select(column => column.Name).ShouldContain("Profile");
        applications.Columns.Select(column => column.Name).ShouldNotContain("Type");

        CreateIndexOperation profileIndex = operations
            .OfType<CreateIndexOperation>()
            .Single(operation => operation.Table == "Applications" && operation.Name == "IX_Applications_Profile");
        profileIndex.Columns.ShouldBe(["Profile"]);
    }

    [Fact]
    public void RenameOpenIddictApplicationType_Migration_GuardsLegacyColumnRename()
    {
        IReadOnlyList<MigrationOperation> operations = new RenameOpenIddictApplicationType().UpOperations;
        operations.OfType<RenameColumnOperation>().ShouldBeEmpty();

        SqlOperation guardedRename = operations
            .OfType<SqlOperation>()
            .Single();

        guardedRename.Sql.ShouldContain("information_schema.columns");
        guardedRename.Sql.ShouldContain("OpenIddictApplications");
        guardedRename.Sql.ShouldContain("ApplicationProfile");
        guardedRename.Sql.ShouldContain("ApplicationType");
    }

    [Fact]
    public void AddExplicitResourceAccess_PreservesExistingMigrationProvenance()
    {
        string sql = new AddExplicitResourceAccess().UpOperations
            .OfType<SqlOperation>()
            .Single()
            .Sql;

        sql.ShouldContain("CASE");
        sql.ShouldContain("WHEN \"RequiresMigrationReview\" THEN \"MigrationSource\"");
        sql.ShouldContain("ELSE 'resource-access-boundary-v1'");
    }
}
