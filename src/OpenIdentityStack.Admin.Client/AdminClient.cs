using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace OpenIdentityStack.Admin.Client;

public sealed record PagedResult<T>(T[] Items, int PageSize, int Page, int TotalCount, int TotalPages);
public sealed record ApplicationSummary(Guid Id, string ClientId, string DisplayName, string Profile, string ClientType, string Status)
{
    public long? Revision { get; init; }
}
public sealed record ApplicationDetails(Guid Id, string ClientId, string DisplayName, string Profile, string ClientType, string Status,
    string[] AllowedGrantTypes, string[] AllowedScopes, string[] RedirectUris, string[] PostLogoutRedirectUris,
    bool RequirePkce, bool RequireConsent, bool RequiresMigrationReview)
{
    public long? Revision { get; init; }
}
public sealed record UpdateApplication(long ExpectedRevision, string ClientId, string DisplayName, string Profile, string ClientType,
    string[] AllowedGrantTypes, string[] AllowedScopes, string[] RedirectUris, string[] PostLogoutRedirectUris,
    bool RequirePkce, bool RequireConsent);
public sealed record RegistrationDetails(Guid Id, string ApplicationIdentifier, string DisplayName, string ManifestVersion,
    string Status, uint ConcurrencyToken, RegisteredPermissionDetails[] Permissions);
public sealed record RegisteredPermissionDetails(string PermissionKey, string DisplayName);
public sealed record CreateApplication(string ClientId, string DisplayName, string Profile, string ClientType,
    string[] AllowedGrantTypes, string[] AllowedScopes, string[] RedirectUris, string[] PostLogoutRedirectUris,
    bool RequirePkce, bool RequireConsent, string? Description = null);
public sealed record ResourceConfiguration(string Audience, string Scope, string DisplayName, string[] PermissionNamespaces,
    bool Enabled = true, long? ExpectedRevision = null);
public sealed record ProtectedResource(Guid Id, string Audience, string Scope, string DisplayName,
    string[] PermissionNamespaces, bool Enabled, bool IsAdministrative, long Revision);
public sealed record GrantConfiguration(string[] DelegatedPermissions, string[] ApplicationPermissions, long? ExpectedRevision = null);
public sealed record ResourceGrant(Guid ResourceId, string[] DelegatedPermissions, string[] ApplicationPermissions, long Revision);
public sealed record RegisteredApplication(Guid Id, string ApplicationIdentifier, string DisplayName);
public sealed record ManifestApplication(string Id, string DisplayName, string Version);
public sealed record PermissionDefinition(string Key, string DisplayName);
public sealed record PermissionManifest(ManifestApplication Application, PermissionDefinition[] Permissions, string SchemaVersion = "1.0.0");
public sealed record RegisterPermissions(PermissionManifest Manifest, string OwnerId, string OwnerType);
public sealed record Role(Guid Id, string Name, string DisplayName, string[] Permissions, bool IsActive, bool IsSystemRole = false)
{
    public long? Revision { get; init; }
}
public sealed record UpdateRole(long ExpectedRevision, string Name, string DisplayName, string[] Permissions);
public sealed record RoleImpact(string? Notice, int TotalCount, int? RetainedCount = null);
public sealed record CreateRole(string Name, string DisplayName, string[] Permissions, string? Description = null,
    bool AcknowledgeWildcardGrant = false);

public sealed record GroupConfiguration(Guid Id, string Name, string Description, long Revision, bool Protected);
public sealed record ProviderConfiguration(Guid Id, string Name, string DisplayName, long Revision);
public sealed record UpdateGroupDescription(string Name, string Description, long ExpectedRevision);
public sealed record UpdateProviderLabel(string Name, string DisplayName, long ExpectedRevision);

public enum AdminFailure { Validation, Unauthorized, Forbidden, Conflict, Unsupported, Other }
public sealed record AdminProblem(AdminFailure Failure, string? Code, Dictionary<string, string[]>? Errors);
public sealed record AdminResult<T>(HttpStatusCode Status, string CorrelationId, T? Value, AdminProblem? Problem)
{
    public T RequireValue() => Problem is null && Value is not null ? Value
        : throw new InvalidOperationException($"Admin API returned {(int)Status}. Correlation ID {CorrelationId}.");
}

public sealed class AdminClient
{
    private static readonly JsonSerializerOptions responseOptions = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };
    private readonly HttpClient http;
    private const string applications = "api/admin/applications";
    private const string registry = "api/admin/application-permissions/applications";
    private const string roles = "api/admin/roles";

    public AdminClient(HttpClient http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (http.BaseAddress is not { Scheme: "https", UserInfo: "", Query: "", Fragment: "" } address || !address.AbsoluteUri.EndsWith('/'))
        {
            throw new ArgumentException("Supply an HTTPS base URI ending in a slash.", nameof(http));
        }
        this.http = http;
    }

    public Task<AdminResult<PagedResult<ApplicationSummary>>> ListApplicationsAsync(int page = 1, int pageSize = 25,
        CancellationToken cancellationToken = default) => ListAsync<ApplicationSummary>(applications, page, pageSize, cancellationToken);

    public Task<AdminResult<ApplicationDetails>> GetApplicationAsync(Guid id, CancellationToken cancellationToken = default)
        => SendAsync<ApplicationDetails>(HttpMethod.Get, $"{applications}/{id}", null, cancellationToken);

    public Task<AdminResult<ApplicationDetails>> UpdateApplicationAsync(Guid id, UpdateApplication configuration, CancellationToken cancellationToken = default)
        => SendAsync<ApplicationDetails>(HttpMethod.Put, $"{applications}/{id}/configuration", configuration, cancellationToken);

    public Task<AdminResult<RegistrationDetails>> GetRegistrationAsync(Guid id, CancellationToken cancellationToken = default)
        => SendAsync<RegistrationDetails>(HttpMethod.Get, $"{registry}/{id}", null, cancellationToken);

    public Task<AdminResult<ApplicationSummary>> CreateApplicationAsync(CreateApplication application, CancellationToken cancellationToken = default)
        => SendAsync<ApplicationSummary>(HttpMethod.Post, applications, application, cancellationToken);

    public Task<AdminResult<ProtectedResource[]>> ListResourcesAsync(CancellationToken cancellationToken = default)
        => SendAsync<ProtectedResource[]>(HttpMethod.Get, $"{applications}/resources", null, cancellationToken);

    public Task<AdminResult<ProtectedResource>> CreateResourceAsync(ResourceConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<ProtectedResource>(HttpMethod.Post, $"{applications}/resources", configuration, cancellationToken);

    public Task<AdminResult<ProtectedResource>> UpdateResourceAsync(Guid id, ResourceConfiguration configuration, CancellationToken cancellationToken = default)
        => SendAsync<ProtectedResource>(HttpMethod.Put, $"{applications}/resources/{id}", configuration, cancellationToken);

    public Task<AdminResult<ResourceGrant[]>> ListGrantsAsync(Guid applicationId, CancellationToken cancellationToken = default)
        => SendAsync<ResourceGrant[]>(HttpMethod.Get, $"{applications}/{applicationId}/resource-grants", null, cancellationToken);

    public Task<AdminResult<ResourceGrant>> ConfigureGrantAsync(Guid applicationId, Guid resourceId, GrantConfiguration configuration,
        CancellationToken cancellationToken = default)
        => SendAsync<ResourceGrant>(HttpMethod.Put, $"{applications}/{applicationId}/resource-grants/{resourceId}", configuration, cancellationToken);

    public Task<AdminResult<bool>> RevokeGrantAsync(Guid applicationId, Guid resourceId, long expectedRevision, CancellationToken cancellationToken = default)
        => SendAsync<bool>(HttpMethod.Delete, $"{applications}/{applicationId}/resource-grants/{resourceId}?expectedRevision={expectedRevision}", null, cancellationToken);

    public Task<AdminResult<PagedResult<RegisteredApplication>>> ListRegistrationsAsync(int page = 1, int pageSize = 25,
        CancellationToken cancellationToken = default) => ListAsync<RegisteredApplication>(registry, page, pageSize, cancellationToken);

    public Task<AdminResult<RegisteredApplication>> RegisterPermissionsAsync(RegisterPermissions configuration, CancellationToken cancellationToken = default)
        => SendAsync<RegisteredApplication>(HttpMethod.Post, registry, configuration, cancellationToken);

    public Task<AdminResult<PagedResult<Role>>> ListRolesAsync(int page = 1, int pageSize = 25,
        CancellationToken cancellationToken = default) => ListAsync<Role>(roles, page, pageSize, cancellationToken);

    public Task<AdminResult<PagedResult<Role>>> ListRolesIncludingInactiveAsync(int page = 1, int pageSize = 25,
        CancellationToken cancellationToken = default)
        => SendAsync<PagedResult<Role>>(HttpMethod.Get, $"{roles}?page={page}&pageSize={pageSize}&includeInactive=true", null, cancellationToken);

    public Task<AdminResult<GroupConfiguration[]>> ListGroupConfigurationAsync(CancellationToken cancellationToken = default)
        => SendAsync<GroupConfiguration[]>(HttpMethod.Get, "api/admin/groups/configuration", null, cancellationToken);

    public Task<AdminResult<ProviderConfiguration[]>> ListProviderConfigurationAsync(CancellationToken cancellationToken = default)
        => SendAsync<ProviderConfiguration[]>(HttpMethod.Get, "api/admin/providers/configuration", null, cancellationToken);

    public Task<AdminResult<bool>> UpdateGroupDescriptionAsync(Guid id, UpdateGroupDescription configuration, CancellationToken cancellationToken = default)
        => SendAsync<bool>(HttpMethod.Put, $"api/admin/groups/{id}/configuration", configuration, cancellationToken);

    public Task<AdminResult<bool>> UpdateProviderLabelAsync(Guid id, UpdateProviderLabel configuration, CancellationToken cancellationToken = default)
        => SendAsync<bool>(HttpMethod.Put, $"api/admin/providers/{id}/configuration", configuration, cancellationToken);

    public Task<AdminResult<Role>> UpdateRoleAsync(Guid id, UpdateRole configuration, CancellationToken cancellationToken = default)
        => SendAsync<Role>(HttpMethod.Put, $"{roles}/{id}/configuration", configuration, cancellationToken);

    public Task<AdminResult<RoleImpact>> GetRoleImpactAsync(Guid id, string permission, bool adding, CancellationToken cancellationToken = default)
        => SendAsync<RoleImpact>(HttpMethod.Get,
            $"{roles}/{id}/change-impact?change={(adding ? "add" : "remove")}-permission&target={Uri.EscapeDataString(permission)}&page=1", null, cancellationToken);

    public Task<AdminResult<Role>> CreateRoleAsync(CreateRole configuration, CancellationToken cancellationToken = default)
        => SendAsync<Role>(HttpMethod.Post, roles, configuration, cancellationToken);

    private Task<AdminResult<PagedResult<T>>> ListAsync<T>(string route, int page, int pageSize, CancellationToken cancellationToken)
        => SendAsync<PagedResult<T>>(HttpMethod.Get, $"{route}?page={page}&pageSize={pageSize}", null, cancellationToken);

    private async Task<AdminResult<T>> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, route);
        if (body is not null) { request.Content = JsonContent.Create(body, body.GetType()); }
        string correlation = Guid.NewGuid().ToString("N");
        request.Headers.Add("X-Correlation-ID", correlation);
        using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
        if (response.Headers.TryGetValues("X-Correlation-ID", out IEnumerable<string>? values)) { correlation = values.First(); }
        if (response.IsSuccessStatusCode)
        {
            T? value = response.StatusCode == HttpStatusCode.NoContent && typeof(T) == typeof(bool)
                ? (T)(object)true : await response.Content.ReadFromJsonAsync<T>(responseOptions, cancellationToken) ?? throw new JsonException("Missing response body.");
            return new(response.StatusCode, correlation, value, null);
        }

        ProblemResponse? problem;
        try { problem = await response.Content.ReadFromJsonAsync<ProblemResponse>(cancellationToken); }
        catch (JsonException) { problem = null; }
        AdminFailure failure = response.StatusCode switch
        {
            HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity => AdminFailure.Validation,
            HttpStatusCode.Unauthorized => AdminFailure.Unauthorized,
            HttpStatusCode.Forbidden => AdminFailure.Forbidden,
            HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed => AdminFailure.Conflict,
            HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented => AdminFailure.Unsupported,
            _ => AdminFailure.Other
        };
        return new(response.StatusCode, problem?.TraceId ?? correlation, default,
            new(failure, problem?.Code ?? problem?.ErrorCode ?? problem?.Error, problem?.Errors));
    }

    private sealed record ProblemResponse(string? Error, string? Code, string? ErrorCode, string? TraceId, Dictionary<string, string[]>? Errors);
}
