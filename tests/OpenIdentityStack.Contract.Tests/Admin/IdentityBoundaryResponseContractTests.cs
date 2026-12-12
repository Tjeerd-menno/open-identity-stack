using System.Text.RegularExpressions;
using OpenIdentityStack.TestSupport;

namespace OpenIdentityStack.Contract.Tests.Admin;

public sealed class IdentityBoundaryResponseContractTests
{
    [Fact]
    public void UpdateUserUsesPutWithWritePermissionAndReturnsAnUpdateReceipt()
    {
        string contract = ReadContract();
        string path = ContractPathBlock(contract, "/users/{userId}:");
        path.ShouldNotContain("    patch:");
        string put = Regex.Match(path, @"^    put:\r?\n[\s\S]*?(?=^    \w|\z)", RegexOptions.Multiline).Value;
        put.ShouldContain("operationId: updateUser");
        put.ShouldContain("x-required-permissions: ['users:write']");
        put.ShouldMatch(@"requestBody:\s+required: true\s+content:\s+application/json:\s+schema:\s+\$ref: '#/components/schemas/UpdateUserRequest'");
        put.ShouldMatch(@"'200':\s+description: .+\s+content:\s+application/json:\s+schema:\s+\$ref: '#/components/schemas/UpdateUserResponse'");
        put.ShouldNotContain("#/components/schemas/UserResponse'");
        foreach (string status in new[] { "400", "404", "409" })
        {
            put.ShouldMatch($@"'{status}':\s+description: .+\s+content:\s+application/json:\s+schema:\s+\$ref: '#/components/schemas/ErrorResponse'");
        }

        string response = Schema(contract, "UpdateUserResponse");
        response.ShouldContain("required: [userId, updatedAt]");
        response.ShouldMatch(@"userId:\s+type: string\s+format: uuid");
        response.ShouldMatch(@"updatedAt:\s+type: string\s+format: date-time");
    }

    [Fact]
    public void UpdateUserAcceptsOptionalDisplayNameAndProfileButNotEmailOrVerificationClaims()
    {
        string contract = ReadContract();
        string request = Schema(contract, "UpdateUserRequest");
        request.ShouldNotContain("required:");
        request.ShouldContain("additionalProperties: false");
        request.ShouldNotContain("email:");
        request.ShouldMatch(@"displayName:\s+type: \[string, 'null'\]");
        request.ShouldMatch(@"profile:\s+\$ref: '#/components/schemas/UserProfileRequest'");

        string profile = Schema(contract, "UserProfileRequest");
        profile.ShouldNotContain("email:");
        profile.ShouldContain("preferredUsername:");
        profile.ShouldMatch(@"address:\s+\$ref: '#/components/schemas/UserAddressRequest'");
        Schema(contract, "UserAddressRequest").ShouldContain("streetAddress:");
        profile.ShouldContain("phoneNumber:");
        profile.ShouldMatch(@"phoneNumberVerified:\s+type: \[boolean, 'null'\]\s+enum: \[false, null\]");
    }

    [Fact]
    public void IdentityMigrationInventoryIsPartOfCanonicalAdminContract()
    {
        string contract = ReadContract();
        int pathStart = contract.IndexOf("  /users/identity-migration-inventory:", StringComparison.Ordinal);
        pathStart.ShouldBeGreaterThan(0);
        int pathEnd = contract.IndexOf("\n  /", pathStart + 1, StringComparison.Ordinal);
        string operation = contract[pathStart..pathEnd];

        operation.ShouldContain("operationId: GetIdentityMigrationInventory");
        operation.ShouldContain("$ref: '#/components/schemas/IdentityMigrationInventoryResponse'");
        operation.ShouldContain("x-required-permissions: ['users:read']");

        string inventory = Schema(contract, "IdentityMigrationInventoryResponse");
        inventory.ShouldContain("required: [items, totalCount, page, pageSize]");
        inventory.ShouldContain("$ref: '#/components/schemas/IdentityMigrationUser'");

        string user = Schema(contract, "IdentityMigrationUser");
        user.ShouldContain("required: [userId, displayName, status, hasPasswordCredential, candidateFederationProviderIds, migrationBlocked, recoveryRequired, identities]");
        user.ShouldContain("$ref: '#/components/schemas/IdentityMigrationLink'");

        string link = Schema(contract, "IdentityMigrationLink");
        link.ShouldContain("required: [providerId, providerName, subjectId, issuer, associationEvidence, isQuarantined]");
        link.ShouldMatch(@"issuer:\s+type: \[string, 'null'\]");
        link.ShouldNotContain("nullable: true");
    }

    [Fact]
    public void ProviderTrustContractExposesMutationAndVerificationEvidence()
    {
        string contract = ReadContract();
        contract.ShouldContain("/providers/{providerId}/email-verification-trust:");
        contract.ShouldContain("operationId: setProviderEmailVerificationTrust");
        string operation = contract[contract.IndexOf("operationId: setProviderEmailVerificationTrust", StringComparison.Ordinal)..];
        operation = operation[..operation.IndexOf("      responses:", StringComparison.Ordinal)];
        operation.ShouldContain("tokens, authorizations, and sessions");
        operation.ShouldContain("Offline JWT");
        operation.ShouldContain("rely on their own expiration or revocation policy");
        operation.ShouldContain("RP sessions");
        operation.ShouldContain("remain active until logout or session expiry");
        Schema(contract, "ProviderEmailVerificationTrustRequest").ShouldMatch(@"trusted:\s+type: boolean");
        Schema(contract, "ProviderResponse").ShouldMatch(@"trustEmailVerification:\s+type: boolean");
        Schema(contract, "UserResponse").ShouldMatch(@"emailVerified:\s+type: boolean");
        Schema(contract, "UserResponse").ShouldContain("$ref: '#/components/schemas/EmailVerificationEvidenceResponse'");
        string evidence = Schema(contract, "EmailVerificationEvidenceResponse");
        foreach (string field in new[] { "email", "providerId", "issuer", "verifiedAt", "withdrawnAt" })
        {
            evidence.ShouldContain(field + ":");
        }
        evidence.ShouldMatch(@"providerId:\s+type: \[string, 'null'\]\s+format: uuid");
        evidence.ShouldMatch(@"issuer:\s+type: \[string, 'null'\]");
        evidence.ShouldMatch(@"withdrawnAt:\s+type: \[string, 'null'\]\s+format: date-time");
        evidence.ShouldNotContain("nullable: true");
    }

    [Fact]
    public void UpstreamIdentityContractIncludesRetainedEvidenceAndQuarantine()
    {
        string contract = ReadContract();
        string response = Schema(contract, "UpstreamIdentityResponse");
        response.ShouldContain("associationEvidence:");
        response.ShouldContain("enum: [Unknown, NewAccountProvisioning]");
        response.ShouldMatch(@"isQuarantined:\s+type: boolean");
        response.ShouldContain("providerId:");
        response.ShouldContain("subjectId:");
        response.ShouldContain("lastLoginAt:");
        response.ShouldMatch(@"issuer:\s+type: \[string, 'null'\]");
        response.ShouldMatch(@"email:\s+type: \[string, 'null'\]");
        response.ShouldMatch(@"lastLoginAt:\s+type: \[string, 'null'\]\s+format: date-time");
        response.ShouldNotContain("nullable: true");
        Schema(contract, "UpstreamIdentitiesResponse").ShouldContain("required: [items]");
        string operation = contract[contract.IndexOf("operationId: listUserUpstreamIdentities", StringComparison.Ordinal)..];
        operation[..operation.IndexOf("    post:", StringComparison.Ordinal)]
            .ShouldContain("$ref: '#/components/schemas/UpstreamIdentitiesResponse'");
    }

    [Fact]
    public void DeleteAndProviderIdentityUnlinkDocumentQuarantineRetentionProblem()
    {
        string contract = ReadContract();
        string deleteUser = ContractPathBlock(contract, "/users/{userId}:");
        string unlink = ContractPathBlock(contract, "/users/{userId}/upstream-identities/{providerId}:");

        deleteUser.ShouldContain("code: Forbidden.UpstreamIdentity.QuarantineRetentionRequired");
        unlink.ShouldContain("operationId: unlinkUpstreamIdentity");
        unlink.ShouldContain("code: Forbidden.UpstreamIdentity.QuarantineRetentionRequired");
    }

    private static string Schema(string contract, string name) =>
        Regex.Match(contract, @"^    " + name + @":\r?\n[\s\S]*?(?=^    \w|\z)", RegexOptions.Multiline).Value;

    private static string ContractPathBlock(string contract, string path) =>
        Regex.Match(contract, @"^  " + Regex.Escape(path) + @"\r?\n[\s\S]*?(?=^  /|^components:|\z)", RegexOptions.Multiline).Value;

    private static string ReadContract() =>
        RepositoryFiles.ReadAllText("contracts", "openapi", "001-openiddict-iam", "admin-api.yaml");
}
