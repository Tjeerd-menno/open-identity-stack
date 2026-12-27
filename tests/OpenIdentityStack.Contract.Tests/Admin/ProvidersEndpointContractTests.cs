using static OpenIdentityStack.Contract.Tests.Admin.AdminContract;

namespace OpenIdentityStack.Contract.Tests.Admin;

public sealed class ProvidersEndpointContractTests
{
    [Fact]
    public void ListProviders_ReturnsProviderMetadataWithoutClientSecrets()
    {
        string contract = ReadContract();
        string list = Operation(ContractPathBlock(contract, "/providers:"), "get");
        list.ShouldMatch(@"type: array\s+items:\s+\$ref: '#/components/schemas/ProviderResponse'");
        list.ShouldNotContain("minItems:");

        string provider = Schema(contract, "ProviderResponse");
        provider.ShouldMatch(@"id:\s+type: string\s+format: uuid");
        provider.ShouldMatch(@"createdAt:\s+type: string\s+format: date-time");
        foreach (string field in new[] { "name", "displayName", "authority", "clientId" })
        {
            provider.ShouldMatch($@"(?m)^ +{field}:\s+type: string");
        }

        provider.ShouldMatch(@"status:\s+type: string\s+enum: \[Active, Disabled\]");
        provider.ShouldNotContain("clientSecret:");
    }

    [Fact]
    public void CreateRequiresProviderIdentityAndPatchAllowsPartialUpdates()
    {
        string contract = ReadContract();
        string create = Schema(contract, "CreateProviderRequest");
        create.ShouldContain("required: [name, authority, clientId]");
        create.ShouldMatch(@"authority:\s+type: string\s+format: uri");
        string update = Schema(contract, "UpdateProviderRequest");
        update.ShouldNotContain("required:");
        update.ShouldNotMatch(@"(?m)^ +name:");
        foreach (string request in new[] { create, update })
        {
            request.ShouldMatch(@"displayName:\s+type: \[string, 'null'\]");
            request.ShouldMatch(@"clientSecret:\s+type: string");
        }
    }

    [Theory]
    [InlineData("CreateProviderRequest")]
    [InlineData("UpdateProviderRequest")]
    [InlineData("ProviderResponse")]
    public void ProviderSettings_ExposeScopesAndProvisioning(string name)
    {
        string schema = Schema(ReadContract(), name);
        schema.ShouldMatch(@"scopes:\s+type: array\s+items:\s+type: string");
        schema.ShouldMatch(@"jitProvisioningEnabled:\s+type: boolean");
    }

    [Theory]
    [InlineData("/providers:", "post", "CreateProviderRequest")]
    [InlineData("/providers/{providerId}:", "patch", "UpdateProviderRequest")]
    public void ProviderWrites_DocumentValidationProblems(string path, string method, string request)
    {
        string contract = ReadContract();
        string operation = Operation(ContractPathBlock(contract, path), method);
        operation.ShouldContain($"#/components/schemas/{request}");
        operation.ShouldContain("#/components/schemas/ProviderResponse");
        operation.ShouldMatch(@"'400':\s+\$ref: '#/components/responses/BadRequest'");
        Schema(contract, "BadRequest").ShouldContain("#/components/schemas/ProblemDetails");
        string problem = Schema(contract, "ProblemDetails");
        problem.ShouldMatch(@"type:\s+type: string\s+format: uri");
        problem.ShouldMatch(@"title:\s+type: string");
        problem.ShouldMatch(@"status:\s+type: integer");
        problem.ShouldMatch(@"errors:\s+type: object\s+additionalProperties:\s+type: array\s+items:\s+type: string");
    }
}
