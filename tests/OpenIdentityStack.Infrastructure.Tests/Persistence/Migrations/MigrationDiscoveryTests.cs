using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using OpenIdentityStack.Infrastructure.Persistence;
using OpenIdentityStack.Infrastructure.Persistence.Migrations;
using OpenIdentityStack.Infrastructure.Tests.Common;

namespace OpenIdentityStack.Infrastructure.Tests.Persistence.Migrations;

public sealed class MigrationDiscoveryTests : IClassFixture<SqliteTestFixture>
{
    private readonly SqliteTestFixture fixture;

    public MigrationDiscoveryTests(SqliteTestFixture fixture)
    {
        this.fixture = fixture;
    }

    [Fact]
    public void AccessReviews_OnlyAddsEmptyTablesIndexesAndNullableMailColumns()
    {
        using OpenIdentityStackDbContext db = this.fixture.CreateDbContext();
        db.Database.GetMigrations().ShouldContain("20270101090427_AddAccessReviews");
        IReadOnlyList<MigrationOperation> changes = new AddAccessReviews().UpOperations;
        changes.OfType<CreateTableOperation>().Select(t => t.Name).Order().ShouldBe(["AccessReviewItems", "AccessReviews"]);
        changes.All(change => change is CreateTableOperation or CreateIndexOperation or
            AddColumnOperation { Table: "AccessRequestEmails", IsNullable: true, DefaultValue: null }).ShouldBeTrue();
    }

    [Fact]
    public void Migrations_IncludesApplicationPermissionReplacementGuidance()
    {
        using OpenIdentityStackDbContext context = this.fixture.CreateDbContext();

        context.Database.GetMigrations()
            .ShouldContain("20260530172000_AddApplicationPermissionReplacementGuidance");
    }

    [Fact]
    public void Migrations_IncludesEmergencyProofCredentialRevisionBinding()
    {
        using OpenIdentityStackDbContext context = this.fixture.CreateDbContext();

        context.Database.GetMigrations()
            .ShouldContain("20260906171053_BindEmergencyProofToCredentialRevision");
    }
}
