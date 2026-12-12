using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Contract.Tests.Admin;

public sealed class AdministrativeApprovalContractTests
{
    [Theory]
    [InlineData("createRole")]
    [InlineData("updateRole")]
    [InlineData("enableRole")]
    [InlineData("setRolePermissions")]
    [InlineData("addRolePermission")]
    [InlineData("enableUser")]
    [InlineData("resetUserPassword")]
    [InlineData("assignRoleToUser")]
    [InlineData("addGroupMember")]
    [InlineData("createGroupMapping")]
    public void ApprovalProtectedMutationDocumentsApprovalProblem(string operationId)
    {
        string contract = ReadContract();
        int operation = contract.IndexOf($"operationId: {operationId}", StringComparison.Ordinal);
        operation.ShouldBeGreaterThan(0);
        int responses = contract.IndexOf("      responses:", operation, StringComparison.Ordinal);
        responses.ShouldBeGreaterThan(operation);
        int operationEnd = contract.IndexOf("      x-required-permissions:", responses, StringComparison.Ordinal);
        operationEnd.ShouldBeGreaterThan(responses);
        string responseContract = contract[responses..operationEnd];

        responseContract.ShouldContain("        '403':");
        responseContract.ShouldContain("$ref: '#/components/responses/AdministrativeApprovalRequired'");
    }

    [Theory]
    [InlineData("createRole")]
    [InlineData("updateRole")]
    [InlineData("enableRole")]
    [InlineData("setRolePermissions")]
    [InlineData("addRolePermission")]
    [InlineData("enableUser")]
    [InlineData("resetUserPassword")]
    [InlineData("assignRoleToUser")]
    [InlineData("addGroupMember")]
    [InlineData("createGroupMapping")]
    public void ApprovalProtectedMutationDocumentsConflict(string operationId)
    {
        string contract = ReadContract();
        int operation = contract.IndexOf($"operationId: {operationId}", StringComparison.Ordinal);
        operation.ShouldBeGreaterThan(0);
        int responses = contract.IndexOf("      responses:", operation, StringComparison.Ordinal);
        responses.ShouldBeGreaterThan(operation);
        int operationEnd = contract.IndexOf("      x-required-permissions:", responses, StringComparison.Ordinal);
        operationEnd.ShouldBeGreaterThan(responses);

        contract[responses..operationEnd].ShouldContain("        '409':");
    }

    [Fact]
    public void ConflictResponseReferenceResolvesToProblemDetails()
    {
        string contract = ReadContract();
        int response = contract.IndexOf("    Conflict:", StringComparison.Ordinal);
        response.ShouldBeGreaterThan(0);
        int responseEnd = contract.IndexOf("\n    NotFound:", response, StringComparison.Ordinal);
        responseEnd.ShouldBeGreaterThan(response);

        string definition = contract[response..responseEnd];
        definition.ShouldContain("application/problem+json:");
        definition.ShouldContain("$ref: '#/components/schemas/ProblemDetails'");
    }

    [Fact]
    public void ApprovalProblemDeclaresErrorCodeDiscriminatorAndSupportedCodes()
    {
        string contract = ReadContract();
        int schema = contract.IndexOf("    AdministrativeApprovalProblemDetails:", StringComparison.Ordinal);
        schema.ShouldBeGreaterThan(0);
        string definition = contract[schema..];

        definition.ShouldContain("required: [errorCode]");
        definition.ShouldContain("propertyName: errorCode");
        definition.ShouldContain("Forbidden.AdministrativeApproval.HumanRequired");
        definition.ShouldContain("Forbidden.AdministrativeApproval.AuthorityRequired");
        definition.ShouldContain("Forbidden.AdministrativeApproval.ReauthenticationRequired");
        definition.ShouldContain("Forbidden.AdministrativeApproval.AcknowledgementRequired");
    }

    [Fact]
    public void ApprovalProtectedForbiddenResponseAlsoAllowsOrdinaryPermissionDenials()
    {
        string contract = ReadContract();
        int response = contract.IndexOf("    AdministrativeApprovalRequired:", StringComparison.Ordinal);
        response.ShouldBeGreaterThan(0);
        int responseEnd = contract.IndexOf("\n    NotFound:", response, StringComparison.Ordinal);
        responseEnd.ShouldBeGreaterThan(response);
        string definition = contract[response..responseEnd];

        definition.ShouldContain("oneOf:");
        definition.ShouldContain("$ref: '#/components/schemas/ProblemDetails'");
        definition.ShouldContain("$ref: '#/components/schemas/AdministrativeApprovalProblemDetails'");
    }

    [Theory]
    [InlineData("createRole", "roles:write")]
    [InlineData("updateRole", "roles:write")]
    [InlineData("enableRole", "roles:write")]
    [InlineData("deleteRole", "roles:delete")]
    public void RoleMutationDocumentsRuntimePermission(string operationId, string permission)
    {
        string contract = ReadContract();
        string marker = $"operationId: {operationId}";
        int operation = contract.IndexOf(marker, StringComparison.Ordinal);
        operation.ShouldBeGreaterThan(0);
        int operationEnd = contract.IndexOf("operationId:", operation + marker.Length, StringComparison.Ordinal);
        operationEnd.ShouldBeGreaterThan(operation);

        contract[operation..operationEnd].ShouldContain($"x-required-permissions: ['{permission}']");
    }

    private static string ReadContract() =>
        RepositoryFiles.ReadAllText("contracts", "openapi", "001-openiddict-iam", "admin-api.yaml");
}
