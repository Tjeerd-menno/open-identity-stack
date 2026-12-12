using static OpenIdentityStack.Contract.Tests.Admin.AdminContract;

namespace OpenIdentityStack.Contract.Tests.Admin;

public sealed class UserRoleAndGroupContractTests
{
    [Fact]
    public void ListUserRolesReturnsAssignedRolesForTheRequestedUser()
    {
        string contract = ReadContract();
        string path = ContractPathBlock(contract, "/users/{userId}/roles:");
        path.ShouldContain("#/components/parameters/UserId");
        path.ShouldNotContain("    post:");
        string operation = Operation(path, "get");
        operation.ShouldContain("operationId: listUserRoles");
        operation.ShouldContain("x-required-permissions: ['roles:read']");
        operation.ShouldMatch(@"name: activeOnly\s+in: query\s+schema:\s+type: boolean\s+default: true");
        operation.ShouldMatch(@"'200':\s+description: [^\n]+\s+content:\s+application/json:\s+schema:\s+\$ref: '#/components/schemas/UserRolesResponse'");

        string response = Schema(contract, "UserRolesResponse");
        response.ShouldContain("required: [userId, roles]");
        response.ShouldMatch(@"userId:\s+type: string\s+format: uuid");
        response.ShouldMatch(@"roles:\s+type: array\s+items:\s+\$ref: '#/components/schemas/RoleResponse'");
        string role = Schema(contract, "RoleResponse");
        role.ShouldContain("required: [id, name, displayName, description, isSystemRole, isActive, permissions]");
        role.ShouldMatch(@"description:\s+type: \[string, 'null'\]");
        role.ShouldMatch(@"displayName:\s+type: string");
        role.ShouldMatch(@"isActive:\s+type: boolean");
        role.ShouldMatch(@"permissions:\s+type: array\s+items:\s+type: string");
        role.ShouldNotContain("createdAt:");
    }

    [Fact]
    public void ListUserGroupsReturnsAnArrayOfGroups()
    {
        string contract = ReadContract();
        string path = ContractPathBlock(contract, "/users/{userId}/groups:");
        path.ShouldContain("#/components/parameters/UserId");
        string operation = Operation(path, "get");
        operation.ShouldContain("operationId: listUserGroups");
        operation.ShouldContain("x-required-permissions: ['groups:read']");
        operation.ShouldMatch(@"'200':\s+description: [^\n]+\s+content:\s+application/json:\s+schema:\s+type: array\s+items:\s+\$ref: '#/components/schemas/GroupResponse'");
        string group = Schema(contract, "GroupResponse");
        group.ShouldContain("required: [id, name, description, parentGroupId, createdAt]");
        group.ShouldMatch(@"description:\s+type: \[string, 'null'\]");
        group.ShouldMatch(@"parentGroupId:\s+type: \[string, 'null'\]\s+format: uuid");
    }

    [Theory]
    [InlineData("post", "assignRoleToUser", "AssignRoleResponse", "assignedAt")]
    [InlineData("delete", "unassignRoleFromUser", "UnassignRoleResponse", "unassignedAt")]
    public void RoleMutationUsesPathIdsAndReturnsReceipt(string method, string operationId, string schema, string timestamp)
    {
        string contract = ReadContract();
        string path = ContractPathBlock(contract, "/users/{userId}/roles/{roleId}:");
        path.ShouldContain("#/components/parameters/UserId");
        path.ShouldContain("#/components/parameters/RoleId");
        string operation = Operation(path, method);
        operation.ShouldContain($"operationId: {operationId}");
        operation.ShouldContain("x-required-permissions: ['roles:assign']");
        operation.ShouldNotContain("requestBody:");
        operation.ShouldNotContain("'201':");
        operation.ShouldNotContain("'204':");
        operation.ShouldMatch($@"'200':\s+description: [^\n]+\s+content:\s+application/json:\s+schema:\s+\$ref: '#/components/schemas/{schema}'");

        string receipt = Schema(contract, schema);
        receipt.ShouldContain($"required: [userId, roleId, {timestamp}]");
        receipt.ShouldMatch(@"userId:\s+type: string\s+format: uuid");
        receipt.ShouldMatch(@"roleId:\s+type: string\s+format: uuid");
        receipt.ShouldMatch($@"{timestamp}:\s+type: string\s+format: date-time");
    }

    [Fact]
    public void AssignmentDocumentsApprovalForUnrestrictedGrants()
    {
        string path = ContractPathBlock(ReadContract(), "/users/{userId}/roles/{roleId}:");
        string operation = Operation(path, "post");
        operation.ShouldContain("name: X-OIS-Administrative-Approval");
        operation.ShouldContain("in: header");
        operation.ShouldContain("enum: [acknowledge]");
        operation.ShouldNotContain("required: true");
        operation.ShouldMatch(@"'403':\s+\$ref: '#/components/responses/AdministrativeApprovalRequired'");
        operation.ShouldMatch(@"'409':\s+\$ref: '#/components/responses/Conflict'");
    }
}
