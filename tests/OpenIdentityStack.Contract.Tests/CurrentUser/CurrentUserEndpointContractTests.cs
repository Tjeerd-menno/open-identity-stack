using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Contract.Tests.CurrentUser;

public sealed class CurrentUserEndpointContractTests
{
    [Fact]
    public void Contract_DefinesCurrentUserEndpointAndSecurity()
    {
        string contract = ReadContract();

        contract.ShouldContain("/api/me:");
        contract.ShouldContain("operationId: getCurrentUser");
        contract.ShouldContain("bearerAuth:");
        contract.ShouldContain("'401':");
        contract.ShouldContain("'403':");
        contract.ShouldContain("$ref: '#/components/schemas/ProblemDetails'");
        contract.ShouldContain("ProblemDetails:");
    }

    [Fact]
    public void Contract_DefinesCurrentUserResponseShape()
    {
        string contract = ReadContract();

        contract.ShouldContain("CurrentUserResponse:");
        contract.ShouldContain("required:");
        contract.ShouldContain("- subject");
        contract.ShouldContain("- userName");
        contract.ShouldContain("- displayName");
        contract.ShouldContain("- email");
        contract.ShouldContain("- permissions");
    }

    private static string ReadContract() =>
        RepositoryFiles.ReadAllText("contracts", "openapi", "008-current-user-permissions", "current-user.openapi.yaml");
}
