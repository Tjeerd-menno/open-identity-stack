using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;
using static OpenIdentityStack.Contract.Tests.Admin.AdminContract;

namespace OpenIdentityStack.Contract.Tests.Admin.Applications;

public sealed class ApplicationsEndpointContractTests
{
    [Theory]
    [InlineData("delete", "/applications/{id}")]
    [InlineData("patch", "/applications/{id}")]
    [InlineData("put", "/applications/{id}/oauth")]
    [InlineData("post", "/applications/{id}/disable")]
    [InlineData("post", "/applications/{id}/enable")]
    [InlineData("post", "/applications/{id}/credentials/client-secrets")]
    [InlineData("post", "/applications/{id}/credentials/certificates")]
    [InlineData("delete", "/applications/{id}/credentials/{credentialId}")]
    public void FencedMutation_DocumentsConflictResponse(string method, string path)
    {
        string contract = File.ReadAllText(GetOpenApiContractPath());
        Match pathMatch = Regex.Match(contract, $"(?ms)^  {Regex.Escape(path)}:\\r?\\n(?<body>.*?)(?=^  /|\\z)");
        pathMatch.Success.ShouldBeTrue($"Path '{path}' must be documented.");
        Match operationMatch = Regex.Match(pathMatch.Groups["body"].Value,
            $"(?ms)^    {method}:\\r?\\n(?<body>.*?)(?=^    [a-z]+:|\\z)");
        operationMatch.Success.ShouldBeTrue($"Operation '{method}' must be documented for '{path}'.");
        string operationSection = operationMatch.Groups["body"].Value;

        operationSection.ShouldContain("\"409\":");
        operationSection.ShouldContain("#/components/responses/ConflictError");
    }

    [Theory]
    [InlineData("put", "/applications/{id}/oauth")]
    [InlineData("post", "/applications/{id}/enable")]
    [InlineData("post", "/applications/{id}/credentials/client-secrets")]
    [InlineData("post", "/applications/{id}/credentials/certificates")]
    public void ApprovalProtectedMutation_DocumentsForbiddenResponse(string method, string path)
    {
        foreach (string contractPath in GetOpenApiContractPaths())
        {
            string contract = File.ReadAllText(contractPath);
            Match pathMatch = Regex.Match(contract, $"(?ms)^  {Regex.Escape(path)}:\\r?\\n(?<body>.*?)(?=^  /|\\z)");
            pathMatch.Success.ShouldBeTrue($"Path '{path}' must be documented in '{contractPath}'.");
            Match operationMatch = Regex.Match(pathMatch.Groups["body"].Value,
                $"(?ms)^    {method}:\\r?\\n(?<body>.*?)(?=^    [a-z]+:|\\z)");
            operationMatch.Success.ShouldBeTrue($"Operation '{method}' must be documented for '{path}'.");

            string operationSection = operationMatch.Groups["body"].Value;
            operationSection.ShouldContain("\"403\":");
            operationSection.ShouldContain("#/components/responses/AdministrativeApprovalRequired");
            operationSection.ShouldContain("#/components/parameters/AdministrativeApprovalAcknowledgement");
            contract.ShouldNotContain("required: [status, errorCode]");
        }
    }

    [Fact]
    public void CreateApplication_DocumentsRequiredFieldsAndLifecycleOptions()
    {
        string contract = File.ReadAllText(GetOpenApiContractPath());
        Operation(ContractPathBlock(contract, "/applications:"), "post").ShouldContain("#/components/schemas/CreateApplicationRequest");
        Schema(contract, "CreateApplicationRequest").ShouldContain(
            "required: [clientId, displayName, type, clientType, redirectUris, postLogoutRedirectUris, allowedScopes, allowedGrantTypes, requirePkce, requireConsent]");
        Schema(contract, "ApplicationStatus").ShouldContain("enum: [Active, Disabled]");
        Schema(contract, "ApplicationProfile").ShouldContain("enum: [MachineToMachine, Web, SinglePage, Native, Device, Custom]");
        Schema(contract, "OAuthClientType").ShouldContain("enum: [Public, Confidential]");
    }

    [Fact]
    public void ListApplications_ReturnsPagedApplicationSummaries()
    {
        string contract = File.ReadAllText(GetOpenApiContractPath());
        Operation(ContractPathBlock(contract, "/applications:"), "get").ShouldContain("#/components/schemas/ListApplicationsResponse");
        string page = Schema(contract, "ListApplicationsResponse");
        page.ShouldMatch(@"items:\s+type: array\s+items:\s+\$ref: ""#/components/schemas/ApplicationListItemResponse""");
        foreach (string field in new[] { "page", "pageSize", "totalCount", "totalPages" })
        {
            page.ShouldMatch($@"{field}:\s+type: integer");
        }

        page.ShouldMatch(@"hasPreviousPage:\s+type: boolean");
        page.ShouldMatch(@"hasNextPage:\s+type: boolean");
    }

    [Theory]
    [InlineData("ApplicationResponse")]
    [InlineData("ApplicationListItemResponse")]
    public void ApplicationDetailsAndSummary_ShareIdentityProfileAndGrantFields(string name)
    {
        string response = Schema(File.ReadAllText(GetOpenApiContractPath()), name);
        response.ShouldMatch(@"id:\s+type: string\s+format: uuid");
        response.ShouldMatch(@"clientId:\s+type: string");
        response.ShouldMatch(@"type:\s+\$ref: ""#/components/schemas/ApplicationProfile""");
        response.ShouldMatch(@"clientType:\s+\$ref: ""#/components/schemas/OAuthClientType""");
        response.ShouldMatch(@"status:\s+\$ref: ""#/components/schemas/ApplicationStatus""");
        response.ShouldMatch(@"allowedGrantTypes:\s+type: array\s+items:\s+type: string");
        response.ShouldMatch(@"credentialCount:\s+type: integer");
    }

    [Fact]
    public void ProfilePolicies_DescribeSelectableProfilesAndGrantOptions()
    {
        string contract = File.ReadAllText(GetOpenApiContractPath());
        string list = Operation(ContractPathBlock(contract, "/applications/policies/profiles:"), "get");
        list.ShouldMatch(@"type: array\s+items:\s+\$ref: ""#/components/schemas/ApplicationProfilePolicyResponse""");
        string policy = Schema(contract, "ApplicationProfilePolicyResponse");
        policy.ShouldMatch(@"applicationProfile:\s+\$ref: ""#/components/schemas/ApplicationProfile""");
        policy.ShouldMatch(@"defaultClientProfile:\s+\$ref: ""#/components/schemas/ClientProfile""");
        policy.ShouldMatch(@"isSelectable:\s+type: boolean");
        policy.ShouldMatch(@"allowedGrantTypes:\s+type: array\s+items:\s+type: string");
        policy.ShouldMatch(@"options:\s+type: object\s+additionalProperties:\s+\$ref: ""#/components/schemas/ApplicationOptionAvailability""");
        policy.ShouldMatch(@"requiresRedirectUris:\s+type: boolean");
    }

    [Fact]
    public void ListingCredentialsHidesTheSecretReturnedWhenAddingIt()
    {
        string contract = File.ReadAllText(GetOpenApiContractPath());
        string list = Operation(ContractPathBlock(contract, "/applications/{id}/credentials:"), "get");
        list.ShouldMatch(@"type: array\s+items:\s+\$ref: ""#/components/schemas/ApplicationCredentialResponse""");
        string metadata = Schema(contract, "ApplicationCredentialResponse");
        metadata.ShouldMatch(@"type:\s+\$ref: ""#/components/schemas/ApplicationCredentialType""");
        metadata.ShouldMatch(@"description:\s+type: string");
        metadata.ShouldNotContain("clientSecret:");
        metadata.ShouldNotContain("secretHash:");

        string add = Operation(ContractPathBlock(contract, "/applications/{id}/credentials/client-secrets:"), "post");
        add.ShouldContain("#/components/schemas/AddApplicationSecretResponse");
        string receipt = Schema(contract, "AddApplicationSecretResponse");
        receipt.ShouldMatch(@"credentialId:\s+type: string\s+format: uuid");
        receipt.ShouldMatch(@"clientSecret:\s+type: string");
        receipt.ShouldNotContain("secretHash:");
    }

    private static string GetOpenApiContractPath() =>
        RepositoryFiles.PathTo("contracts", "openapi", "006-unify-applications-model", "applications.openapi.yaml");

    private static IEnumerable<string> GetOpenApiContractPaths()
    {
        yield return GetOpenApiContractPath();
    }
}
