using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence.Migrations;

namespace OpenIdentityStack.Infrastructure.Tests.Persistence;

public sealed class EmailVerificationEvidenceMigrationTests
{
    [Fact]
    public void BackfillsIndependentEvidenceOnlyForPreviouslyVerifiedLocalUsers()
    {
        string sql = new RecordIndependentEmailVerificationEvidence().UpOperations.OfType<SqlOperation>().Single().Sql;
        sql.ShouldContain("INSERT INTO \"UserEmailVerificationEvidence\"");
        sql.ShouldContain("\"Status\" <> 0");
        sql.ShouldContain("\"PasswordHash\" IS NOT NULL");
        sql.ShouldContain("\"NormalizedEmail\"");
    }

    [Fact]
    public void SubsequentMigrationRetainsIndependentEmailVerificationEvidenceMapping()
    {
        var migration = new BindFederationIssuers();

        Microsoft.EntityFrameworkCore.Metadata.IEntityType? evidence = migration.TargetModel
            .GetEntityTypes()
            .SingleOrDefault(entityType => entityType.GetTableName() == "UserEmailVerificationEvidence");

        evidence.ShouldNotBeNull();
        evidence.GetTableName().ShouldBe("UserEmailVerificationEvidence");
        evidence.FindProperty(nameof(EmailVerificationEvidence.NormalizedEmail)).ShouldNotBeNull();
        migration.TargetModel.FindEntityType(typeof(User))!
            .FindNavigation(nameof(User.EmailVerificationEvidence))
            .ShouldNotBeNull();
    }
}
