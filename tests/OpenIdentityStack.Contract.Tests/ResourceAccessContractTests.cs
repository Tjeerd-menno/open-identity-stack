using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Contract.Tests;

public sealed class ResourceAccessContractTests
{
    [Theory]
    [InlineData("ListEffectiveAccess", "false")]
    [InlineData("ExportEffectiveAccess", "true")]
    public void EffectiveAccess_RequiresAllExplorerReadsAndChecksRevisions(string operation, string required)
    {
        string contract = RepositoryFiles.ReadAllText("contracts", "openapi", "identity-resource-access.yaml");
        string definition = contract.Split("operationId: " + operation)[1].Split("operationId:")[0];
        definition.ShouldContain("x-required-permissions: ['applications:read', 'users:read', 'roles:read', 'groups:read', 'application-permissions:read']");
        definition.ShouldContain("name: permission, in: query, required: true");
        definition.ShouldContain("name: revision, in: query, required: " + required);
        definition.ShouldContain("#/components/schemas/EffectiveAccessReport");
        definition.ShouldContain("'409'");
    }

    [Fact]
    public void PublicContractDefinesRevisionCheckedGrantRevocation()
    {
        string contract = RepositoryFiles.ReadAllText("contracts", "openapi", "identity-resource-access.yaml");
        contract.ShouldContain("""
          /{id}/resource-grants/{resourceId}:
        """);
        int grantPath = contract.IndexOf("/{id}/resource-grants/{resourceId}:", StringComparison.Ordinal);
        int revokeOperation = contract.IndexOf("operationId: RevokeClientResourceGrant", StringComparison.Ordinal);
        int components = contract.IndexOf("components:", StringComparison.Ordinal);
        revokeOperation.ShouldBeGreaterThan(grantPath);
        revokeOperation.ShouldBeLessThan(components);
        contract.ShouldContain("name: expectedRevision");
        contract.ShouldContain("'204':");
        contract.ShouldContain("'409':");
        contract.ShouldContain("An empty subject-specific list withdraws token approval for that flow.");
    }
}
