using System.Reflection;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Api.Common;
using OpenIdentityStack.Application;
using OpenIdentityStack.Application.Authorization;

namespace OpenIdentityStack.Api.UnitTests.Endpoints;

public sealed class AdminApiRouteMappingTests
{
    private static readonly Assembly ApiAssembly = typeof(PermissionRequirement).Assembly;

    [Fact]
    public void ConditionalRoleWrite_RequiresBothRolePermissions()
    {
        using WebApplication app = CreateApplication();
        InvokeMapMethod("OpenIdentityStack.Api.Admin.RolesApi", "MapRolesApi", app);
        Endpoint endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .Single(item => item.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "UpdateRoleConfiguration");
        endpoint.Metadata.OfType<IAuthorizeData>().Select(item => item.Policy).ShouldBe(
            [Permissions.Roles.Write, Permissions.Roles.Assign], ignoreOrder: true);
    }

    [Fact]
    public void ChangeImpact_RequiresAllReadPermissions()
    {
        using WebApplication app = CreateApplication();
        InvokeMapMethod("OpenIdentityStack.Api.Admin.RolesApi", "MapRolesApi", app);
        Endpoint endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .Single(item => item.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "PreviewChangeImpact");
        endpoint.Metadata.OfType<IAuthorizeData>().Select(item => item.Policy).ShouldBe(
            [Permissions.Roles.Read, Permissions.Users.Read, Permissions.Groups.Read, Permissions.ApplicationPermissions.Read],
            ignoreOrder: true);
    }

    [Theory]
    [MemberData(nameof(GetApiExpectations))]
    public void MapApi_RegistersExpectedEndpoints(ApiExpectation expectation)
    {
        using WebApplication app = CreateApplication();

        InvokeMapMethod(expectation.TypeName, expectation.MapMethodName, app);

        RouteEndpoint[] endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(static dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<ITagsMetadata>()?.Tags.Contains(expectation.Tag) == true)
            .ToArray();

        endpoints.Length.ShouldBe(expectation.Endpoints.Count);

        foreach (EndpointExpectation endpointExpectation in expectation.Endpoints)
        {
            RouteEndpoint endpoint = endpoints.Single(candidate =>
                string.Equals(
                    candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                    endpointExpectation.Name,
                    StringComparison.Ordinal));

            NormalizePattern(endpoint.RoutePattern.RawText).ShouldBe(NormalizePattern(endpointExpectation.Pattern));
            endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.ShouldContain(endpointExpectation.HttpMethod);
            endpoint.Metadata.OfType<IAuthorizeData>().Select(static metadata => metadata.Policy).ShouldContain(endpointExpectation.Policy);
        }
    }

    [Theory]
    [MemberData(nameof(GetApprovalProtectedEndpoints))]
    public void MapApi_ApprovalProtectedEndpointDeclaresForbiddenAndConflictResponses(ApprovalEndpointExpectation expectation)
    {
        using WebApplication app = CreateApplication();

        InvokeMapMethod(expectation.TypeName, expectation.MapMethodName, app);

        RouteEndpoint endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(static dataSource => dataSource.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(candidate => string.Equals(
                candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName,
                expectation.EndpointName,
                StringComparison.Ordinal));
        IProducesResponseTypeMetadata forbidden = endpoint.Metadata
            .OfType<IProducesResponseTypeMetadata>()
            .Single(metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);

        forbidden.Type.ShouldBe(typeof(AdministrativeApprovalProblemDetails));
        forbidden.ContentTypes.ShouldContain("application/problem+json");
        typeof(AdministrativeApprovalProblemDetails).GetProperty(nameof(AdministrativeApprovalProblemDetails.ErrorCode))
            .ShouldNotBeNull();

        IProducesResponseTypeMetadata conflict = endpoint.Metadata
            .OfType<IProducesResponseTypeMetadata>()
            .Single(metadata => metadata.StatusCode == StatusCodes.Status409Conflict);

        conflict.Type.ShouldBe(expectation.ConflictType);
        conflict.ContentTypes.ShouldContain(expectation.ConflictContentType);
    }

    public static IEnumerable<object[]> GetApprovalProtectedEndpoints()
    {
        const string roles = "OpenIdentityStack.Api.Admin.RolesApi";
        const string users = "OpenIdentityStack.Api.Users.UsersApi";
        const string groups = "OpenIdentityStack.Api.Groups.GroupsApi";
        const string applications = "OpenIdentityStack.Api.Applications.ApplicationsApi";

        foreach (ApprovalEndpointExpectation expectation in new ApprovalEndpointExpectation[]
        {
            new(roles, "MapRolesApi", "CreateRole", typeof(ProblemDetails), "application/problem+json"),
            new(roles, "MapRolesApi", "UpdateRole", typeof(ProblemDetails), "application/problem+json"),
            new(roles, "MapRolesApi", "EnableRole", typeof(ProblemDetails), "application/problem+json"),
            new(roles, "MapRolesApi", "SetRolePermissions", typeof(ProblemDetails), "application/problem+json"),
            new(roles, "MapRolesApi", "AddRolePermission", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "EnableUser", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "RequirePasswordChange", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "UpdateInvitation", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "ResetPassword", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "ResetAuthenticator", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "AssignTemporaryRole", typeof(ProblemDetails), "application/problem+json"),
            new(users, "MapUsersApi", "AssignRole", typeof(ProblemDetails), "application/problem+json"),
            new(groups, "MapGroupsApi", "AddGroupMember", typeof(ProblemDetails), "application/problem+json"),
            new(groups, "MapGroupsApi", "AddGroupMapping", typeof(ProblemDetails), "application/problem+json"),
            new(applications, "MapApplicationsApi", "ConfigureApplicationOAuth", typeof(ErrorResponse), "application/json"),
            new(applications, "MapApplicationsApi", "EnableApplication", typeof(ErrorResponse), "application/json"),
            new(applications, "MapApplicationsApi", "AddApplicationSecret", typeof(ErrorResponse), "application/json"),
            new(applications, "MapApplicationsApi", "AddApplicationCertificate", typeof(ErrorResponse), "application/json")
        })
        {
            yield return [expectation];
        }
    }

    [Fact]
    public void AdministrativeAccessEndpointsDeclareUnauthorizedResponses()
    {
        using WebApplication app = CreateApplication();
        InvokeMapMethod("OpenIdentityStack.Api.Applications.AdministrativeAccessApi", "MapAdministrativeAccessApi", app);

        RouteEndpoint[] endpoints = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(static source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToArray();

        foreach (string endpointName in new[] { "GetAdministrativeAccess", "SaveAdministrativeAccess" })
        {
            RouteEndpoint endpoint = endpoints.Single(candidate => candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == endpointName);
            endpoint.Metadata.OfType<IProducesResponseTypeMetadata>()
                .Select(static metadata => metadata.StatusCode)
                .ShouldContain(StatusCodes.Status401Unauthorized);
        }

        RouteEndpoint get = endpoints.Single(candidate => candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "GetAdministrativeAccess");
        IProducesResponseTypeMetadata forbidden = get.Metadata.OfType<IProducesResponseTypeMetadata>()
            .Single(metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);
        forbidden.Type.ShouldBe(typeof(ProblemDetails));
        forbidden.ContentTypes.ShouldContain("application/problem+json");
    }

    [Fact]
    public void SaveAdministrativeAccessDeclaresApprovalProblemDetails()
    {
        using WebApplication app = CreateApplication();
        InvokeMapMethod("OpenIdentityStack.Api.Applications.AdministrativeAccessApi", "MapAdministrativeAccessApi", app);
        RouteEndpoint endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(static source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(candidate => candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "SaveAdministrativeAccess");
        MethodInfo handler = endpoint.Metadata.GetMetadata<MethodInfo>()!;

        IProducesResponseTypeMetadata forbidden = endpoint.Metadata.OfType<IProducesResponseTypeMetadata>()
            .Single(metadata => metadata.StatusCode == StatusCodes.Status403Forbidden);

        forbidden.Type.ShouldBe(typeof(AdministrativeApprovalProblemDetails));
        forbidden.ContentTypes.ShouldContain("application/problem+json");
        IProducesResponseTypeMetadata validation = endpoint.Metadata.OfType<IProducesResponseTypeMetadata>()
            .Single(metadata => metadata.StatusCode == StatusCodes.Status400BadRequest);
        validation.Type.ShouldBe(typeof(ErrorResponse));
        validation.ContentTypes.ShouldContain("application/json");
        handler.GetParameters().Any(parameter =>
            parameter.GetCustomAttribute<FromHeaderAttribute>()?.Name == "X-OIS-Administrative-Approval").ShouldBeTrue();
    }

    [Fact]
    public void DeleteApplicationDeclaresProjectionConflictResponse()
    {
        using WebApplication app = CreateApplication();
        InvokeMapMethod("OpenIdentityStack.Api.Applications.ApplicationsApi", "MapApplicationsApi", app);
        RouteEndpoint endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(static source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(candidate => candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "DeleteApplication");

        IProducesResponseTypeMetadata? conflict = endpoint.Metadata.OfType<IProducesResponseTypeMetadata>()
            .SingleOrDefault(metadata => metadata.StatusCode == StatusCodes.Status409Conflict);

        conflict.ShouldNotBeNull();
        conflict.Type.ShouldBe(typeof(ErrorResponse));
        conflict.ContentTypes.ShouldContain("application/json");
    }

    [Theory]
    [InlineData("ConfigureApplicationOAuth")]
    [InlineData("EnableApplication")]
    [InlineData("AddApplicationSecret")]
    [InlineData("AddApplicationCertificate")]
    public void ApprovalProtectedApplicationMutationDeclaresAcknowledgementHeader(string endpointName)
    {
        using WebApplication app = CreateApplication();
        InvokeMapMethod("OpenIdentityStack.Api.Applications.ApplicationsApi", "MapApplicationsApi", app);
        RouteEndpoint endpoint = ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(static source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Single(candidate => candidate.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == endpointName);
        MethodInfo handler = endpoint.Metadata.GetMetadata<MethodInfo>()!;

        handler.GetParameters().Any(parameter =>
            parameter.GetCustomAttribute<FromHeaderAttribute>()?.Name == "X-OIS-Administrative-Approval").ShouldBeTrue();
    }

    public static IEnumerable<object[]> GetApiExpectations()
    {
        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Users.UsersApi",
            "MapUsersApi",
            "UsersApi",
            [
                new("InviteUser", "api/admin/users/invitations", "POST", Permissions.Users.Write),
                new("GetOnboarding", "api/admin/users/{id:guid}/onboarding", "GET", Permissions.Users.Read),
                new("UpdateInvitation", "api/admin/users/{id:guid}/invitations/{operation}", "POST", Permissions.Users.Write),
                new("RequirePasswordChange", "api/admin/users/{id:guid}/require-password-change", "POST", Permissions.Users.ResetPassword),
                new("CreateUser", "api/admin/users", "POST", Permissions.Users.Write),
                new("GetUser", "api/admin/users/{id:guid}", "GET", Permissions.Users.Read),
                new("ListUsers", "api/admin/users", "GET", Permissions.Users.Read),
                new("GetIdentityMigrationInventory", "api/admin/users/identity-migration-inventory", "GET", Permissions.Users.Read),
                new("UpdateUser", "api/admin/users/{id:guid}", "PUT", Permissions.Users.Write),
                new("DeleteUser", "api/admin/users/{id:guid}", "DELETE", Permissions.Users.Delete),
                new("DisableUser", "api/admin/users/{id:guid}/disable", "POST", Permissions.Users.Disable),
                new("EnableUser", "api/admin/users/{id:guid}/enable", "POST", Permissions.Users.Write),
                new("ResetPassword", "api/admin/users/{id:guid}/reset-password", "POST", Permissions.Users.ResetPassword),
                new("ResetAuthenticator", "api/admin/users/{id:guid}/reset-authenticator", "POST", Permissions.Users.ResetAuthenticator),
                new("GetUserRoles", "api/admin/users/{id:guid}/roles", "GET", Permissions.Roles.Read),
                new("AssignTemporaryRole", "api/admin/users/{userId:guid}/roles/{roleId:guid}/temporary", "POST", Permissions.Roles.Assign),
                new("AssignRole", "api/admin/users/{userId:guid}/roles/{roleId:guid}", "POST", Permissions.Roles.Assign),
                new("UnassignRole", "api/admin/users/{userId:guid}/roles/{roleId:guid}", "DELETE", Permissions.Roles.Assign),
                new("GetUserGroups", "api/admin/users/{id:guid}/groups", "GET", Permissions.Groups.Read),
                new("GetUpstreamIdentities", "api/admin/users/{userId:guid}/upstream-identities", "GET", Permissions.Users.Read),
                new("LinkUpstreamIdentity", "api/admin/users/{userId:guid}/upstream-identities", "POST", Permissions.Users.Write),
                new("UnlinkUpstreamIdentity", "api/admin/users/{userId:guid}/upstream-identities/{providerId:guid}", "DELETE", Permissions.Users.Write)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Admin.RolesApi",
            "MapRolesApi",
            "RolesApi",
            [
                new("PreviewChangeImpact", "api/admin/roles/{subjectId:guid}/change-impact", "GET", Permissions.Roles.Read),
                new("ListRoles", "api/admin/roles", "GET", Permissions.Roles.Read),
                new("GetRole", "api/admin/roles/{id:guid}", "GET", Permissions.Roles.Read),
                new("CreateRole", "api/admin/roles", "POST", Permissions.Roles.Write),
                new("UpdateRole", "api/admin/roles/{id:guid}", "PUT", Permissions.Roles.Write),
                new("UpdateRoleConfiguration", "api/admin/roles/{id:guid}/configuration", "PUT", Permissions.Roles.Write),
                new("DeleteRole", "api/admin/roles/{id:guid}", "DELETE", Permissions.Roles.Delete),
                new("DisableRole", "api/admin/roles/{id:guid}/disable", "POST", Permissions.Roles.Write),
                new("EnableRole", "api/admin/roles/{id:guid}/enable", "POST", Permissions.Roles.Write),
                new("GetRolePermissions", "api/admin/roles/{id:guid}/permissions", "GET", Permissions.Roles.Read),
                new("SetRolePermissions", "api/admin/roles/{id:guid}/permissions", "PUT", Permissions.Roles.Assign),
                new("AddRolePermission", "api/admin/roles/{id:guid}/permissions", "POST", Permissions.Roles.Assign),
                new("RemoveRolePermission", "api/admin/roles/{id:guid}/permissions/{permission}", "DELETE", Permissions.Roles.Assign)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Groups.GroupsApi",
            "MapGroupsApi",
            "GroupsApi",
            [
                new("ListGroups", "api/admin/groups", "GET", Permissions.Groups.Read),
                new("CreateGroup", "api/admin/groups", "POST", Permissions.Groups.Write),
                new("GetGroup", "api/admin/groups/{id:guid}", "GET", Permissions.Groups.Read),
                new("UpdateGroup", "api/admin/groups/{id:guid}", "PATCH", Permissions.Groups.Write),
                new("DeleteGroup", "api/admin/groups/{id:guid}", "DELETE", Permissions.Groups.Delete),
                new("ListGroupMembers", "api/admin/groups/{id:guid}/members", "GET", Permissions.Groups.Read),
                new("AddGroupMember", "api/admin/groups/{id:guid}/members/{userId:guid}", "POST", Permissions.Groups.ManageMembers),
                new("RemoveGroupMember", "api/admin/groups/{id:guid}/members/{userId:guid}", "DELETE", Permissions.Groups.ManageMembers),
                new("ListGroupMappings", "api/admin/groups/{id:guid}/mappings", "GET", Permissions.Groups.Read),
                new("AddGroupMapping", "api/admin/groups/{id:guid}/mappings", "POST", Permissions.Groups.Write),
                new("RemoveGroupMapping", "api/admin/groups/{id:guid}/mappings/{mappingId:guid}", "DELETE", Permissions.Groups.Write)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Audit.AuditEntriesApi",
            "MapAuditEntriesApi",
            "AuditEntriesApi",
            [
                new("ListAuditEntries", "api/admin/audit-entries", "GET", Permissions.AuditLogs.Read),
                new("ListAuditActions", "api/admin/audit-entries/actions", "GET", Permissions.AuditLogs.Read)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Sessions.SessionsApi",
            "MapSessionsApi",
            "SessionsApi",
            [
                new("ListSessions", "api/admin/sessions", "GET", Permissions.Sessions.Read),
                new("GetSession", "api/admin/sessions/{id:guid}", "GET", Permissions.Sessions.Read),
                new("RevokeSession", "api/admin/sessions/{id:guid}", "DELETE", Permissions.Sessions.Revoke),
                new("RevokeAllUserSessions", "api/admin/users/{userId:guid}/sessions", "DELETE", Permissions.Sessions.Revoke)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Admin.ApplicationPermissionsApi",
            "MapApplicationPermissionsApi",
            "ApplicationPermissionsApi",
            [
                new("RegisterApplicationPermissionManifest", "api/admin/application-permissions/applications", "POST", Permissions.ApplicationPermissions.Write),
                new("PreviewApplicationPermissionManifest", "api/admin/application-permissions/applications/{id:guid}/manifest/preview", "POST", Permissions.ApplicationPermissions.Read),
                new("ApplyApplicationPermissionManifest", "api/admin/application-permissions/applications/{id:guid}/manifest", "POST", Permissions.ApplicationPermissions.Write),
                new("PreviewRemoteApplicationPermissionManifest", "api/admin/application-permissions/applications/{id:guid}/import/preview", "POST", Permissions.ApplicationPermissions.Read),
                new("ApplyRemoteApplicationPermissionManifest", "api/admin/application-permissions/applications/{id:guid}/import", "POST", Permissions.ApplicationPermissions.Write),
                new("ImportApplicationPermissionManifest", "api/admin/application-permissions/applications/import", "POST", Permissions.ApplicationPermissions.Write),
                new("ListRegisteredApplications", "api/admin/application-permissions/applications", "GET", Permissions.ApplicationPermissions.Read),
                new("GetRegisteredApplication", "api/admin/application-permissions/applications/{id:guid}", "GET", Permissions.ApplicationPermissions.Read),
                new("ListAssignablePermissionCatalog", "api/admin/application-permissions/catalog", "GET", Permissions.ApplicationPermissions.Read),
                new("UpdateRegisteredApplication", "api/admin/application-permissions/applications/{id:guid}", "PATCH", Permissions.ApplicationPermissions.Write),
                new("AddRegisteredApplicationPermission", "api/admin/application-permissions/applications/{id:guid}/permissions", "POST", Permissions.ApplicationPermissions.Write),
                new("UpdateRegisteredApplicationPermission", "api/admin/application-permissions/permissions/{permissionId:guid}", "PATCH", Permissions.ApplicationPermissions.Write),
                new("GetApplicationPermissionDeletionImpact", "api/admin/application-permissions/permissions/{permissionId:guid}/deletion-impact", "GET", Permissions.ApplicationPermissions.Read),
                new("DeleteApplicationPermission", "api/admin/application-permissions/permissions/{permissionId:guid}", "DELETE", Permissions.ApplicationPermissions.Admin),
                new("GetRegisteredApplicationDeletionImpact", "api/admin/application-permissions/applications/{id:guid}/deletion-impact", "GET", Permissions.ApplicationPermissions.Read),
                new("DeleteRegisteredApplication", "api/admin/application-permissions/applications/{id:guid}", "DELETE", Permissions.ApplicationPermissions.Admin),
                new("ChangeRegisteredApplicationLifecycle", "api/admin/application-permissions/applications/{id:guid}/lifecycle", "POST", Permissions.ApplicationPermissions.Write),
                new("DisableRegisteredApplication", "api/admin/application-permissions/applications/{id:guid}/disable", "POST", Permissions.ApplicationPermissions.Write),
                new("EnableRegisteredApplication", "api/admin/application-permissions/applications/{id:guid}/enable", "POST", Permissions.ApplicationPermissions.Write),
                new("GetRegisteredApplicationPermissionDependencies", "api/admin/application-permissions/permissions/{permissionId:guid}/dependencies", "GET", Permissions.ApplicationPermissions.Read),
                new("UpdateRemovedApplicationPermissionReplacement", "api/admin/application-permissions/permissions/{permissionId:guid}/replacement", "PATCH", Permissions.ApplicationPermissions.Admin),
                new("ListApplicationPermissionHistory", "api/admin/application-permissions/history", "GET", Permissions.ApplicationPermissions.Admin),
                new("ListApplicationPermissionDiagnostics", "api/admin/application-permissions/diagnostics", "GET", Permissions.ApplicationPermissions.Admin),
                new("TransferRegisteredApplicationOwnership", "api/admin/application-permissions/applications/{id:guid}/ownership", "POST", Permissions.ApplicationPermissions.Admin),
                new("AddRegisteredApplicationMaintainer", "api/admin/application-permissions/applications/{id:guid}/maintainers", "POST", Permissions.ApplicationPermissions.Admin),
                new("RemoveRegisteredApplicationMaintainer", "api/admin/application-permissions/applications/{id:guid}/maintainers/{principalId}", "DELETE", Permissions.ApplicationPermissions.Admin)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Federation.ProvidersApi",
            "MapProvidersApi",
            "ProvidersApi",
            [
                new("ListProviders", "api/admin/providers", "GET", Permissions.Providers.Read),
                new("GetProvider", "api/admin/providers/{id:guid}", "GET", Permissions.Providers.Read),
                new("CreateProvider", "api/admin/providers", "POST", Permissions.Providers.Write),
                new("UpdateProvider", "api/admin/providers/{id:guid}", "PATCH", Permissions.Providers.Write),
                new("SetProviderEmailVerificationTrust", "api/admin/providers/{id:guid}/email-verification-trust", "PUT", Permissions.Providers.Write),
                new("DeleteProvider", "api/admin/providers/{id:guid}", "DELETE", Permissions.Providers.Delete),
                new("DisableProvider", "api/admin/providers/{id:guid}/disable", "POST", Permissions.Providers.Write),
                new("EnableProvider", "api/admin/providers/{id:guid}/enable", "POST", Permissions.Providers.Write)
            ])];

        yield return [new ApiExpectation(
            "OpenIdentityStack.Api.Settings.AuthenticationSettingsApi",
            "MapAuthenticationSettingsApi",
            "AuthenticationSettingsApi",
            [
                new("GetAuthenticationSettings", "api/admin/authentication-settings", "GET", Permissions.System.ManageSettings),
                new("ListAuthenticationProviders", "api/admin/authentication-settings/providers", "GET", Permissions.System.ManageSettings),
                new("SetDefaultProvider", "api/admin/authentication-settings/default-provider", "PUT", Permissions.System.ManageSettings),
                new("SetLocalFallback", "api/admin/authentication-settings/local-fallback", "PUT", Permissions.System.ManageSettings)
            ])];
    }

    private static WebApplication CreateApplication()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddApplication();
        builder.Services.AddScoped<AdministrativeRequestAuthorization>();
        return builder.Build();
    }


    private static string? NormalizePattern(string? pattern) =>
        string.IsNullOrEmpty(pattern) ? pattern : pattern.TrimEnd('/');

    private static void InvokeMapMethod(string typeName, string methodName, WebApplication app)
    {
        Type type = ApiAssembly.GetType(typeName) ?? throw new InvalidOperationException($"Could not find API type '{typeName}'.");
        MethodInfo method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)
            ?? throw new InvalidOperationException($"Could not find map method '{methodName}' on '{typeName}'.");

        object? result = method.Invoke(null, [app]);
        result.ShouldBeSameAs(app);
    }

    public sealed record ApiExpectation(
        string TypeName,
        string MapMethodName,
        string Tag,
        IReadOnlyList<EndpointExpectation> Endpoints);

    public sealed record EndpointExpectation(
        string Name,
        string Pattern,
        string HttpMethod,
        string Policy);

    public sealed record ApprovalEndpointExpectation(
        string TypeName,
        string MapMethodName,
        string EndpointName,
        Type ConflictType,
        string ConflictContentType);
}
