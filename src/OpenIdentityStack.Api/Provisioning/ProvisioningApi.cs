using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;
using OpenIdentityStack.Api.Authentication;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Applications;
using OpenIdentityStack.Infrastructure.Audit;
using OpenIdentityStack.Infrastructure.Persistence;
using static OpenIdentityStack.Api.Provisioning.ScimProtocol;

namespace OpenIdentityStack.Api.Provisioning;

internal sealed record DirectorySource(string Id, Guid? ApplicationId = null, Guid? ProviderId = null, string? Issuer = null,
    string? GroupClaim = null, int? ExpectedIntervalMinutes = null)
{
    internal static DirectorySource[] Read(IConfiguration configuration)
    {
        DirectorySource[] sources = configuration.GetSection("Provisioning:Sources").Get<DirectorySource[]>() ?? [];
        foreach (DirectorySource source in sources)
        {
            if (string.IsNullOrWhiteSpace(source.Id) || source.Id.Length > 64 || source.Id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_'))
                || sources.Count(x => x.Id == source.Id) != 1
                || source.ExpectedIntervalMinutes is <= 0 or > 525600
                || source.ApplicationId is not null && (source.GroupClaim is not null || sources.Count(x => x.ApplicationId == source.ApplicationId) != 1)
                || source.ApplicationId is null && (source.ProviderId is null || string.IsNullOrWhiteSpace(source.GroupClaim)
                    || sources.Count(x => x.ApplicationId is null && x.ProviderId == source.ProviderId) != 1)
                || (source.ProviderId is null) != (source.Issuer is null)
                || source.ProviderId is not null && (!Uri.TryCreate(source.Issuer, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new InvalidOperationException("Invalid or ambiguous provisioning source.");
            }
        }
        return sources;
    }
}

internal sealed record ScimResponse(int Status, object? Body = null, string? Location = null);

internal sealed partial class ProvisioningApi(OpenIdentityStackDbContext db, IConfiguration configuration, IDateTimeProvider clock,
    IResourcePermissionService resources, Application.Users.Queries.IGetUserEffectiveRolesQueryHandler effectiveRoles)
{
    internal static void Map(WebApplication app)
    {
        _ = DirectorySource.Read(app.Configuration);
        app.MapMethods("/scim/v2/{resource}/{id?}", ["GET", "POST", "PUT", "PATCH", "DELETE"],
            (HttpContext http, string resource, string? id, ProvisioningApi api) => api.HandleAsync(http, resource, id))
            .AllowAnonymous().ExcludeFromDescription();
    }

    private async Task<IResult> HandleAsync(HttpContext http, string resource, string? id)
    {
        HttpRequest request = http.Request;
        CancellationToken ct = http.RequestAborted;
        string correlation = Guid.NewGuid().ToString("N");
        http.Response.Headers["X-Correlation-ID"] = correlation;
        http.Response.Headers.CacheControl = "no-store";
        bool write = !HttpMethods.IsGet(request.Method);
        string operation = request.Method + " " + (resource is "Users" or "Groups" ? resource : "Discovery");
        string source = "unknown";
        string actor = "anonymous";
        ScimResponse result;
        ProvisioningFailure failure;
        try
        {
            AuthenticateResult auth = await http.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
            if (!auth.Succeeded || auth.Principal is not { } principal) { throw new ProvisioningFailure(401, "Supply a valid bearer token."); }
            if (!CredentialSubjectClassification.IsApplication(principal)) { throw Denied(); }
            string clientId = principal.FindFirstValue("client_id")!;
            actor = "client:" + clientId;
            // Do not hold the credential lock while a client streams the request body.
            // Revalidate the live grant and source inside the transaction before processing it.
            JsonObject? body = null;
            if (resource is "Users" or "Groups" && request.Method is "POST" or "PUT" or "PATCH"
                && principal.HasClaim("permission", "scim:" + resource.ToLowerInvariant() + ":write"))
            {
                body = await BodyAsync(request, request.Method == "PATCH" ? Message + "PatchOp" : Core + resource[..^1], ct);
            }
            await using Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
            if (write) { await db.LockProvisioningAsync(ct); }
            Domain.Applications.Application? client = await db.Applications.AsNoTracking().SingleOrDefaultAsync(x => x.ClientId == clientId, ct);
            DirectorySource directory = DirectorySource.Read(configuration).SingleOrDefault(x => x.ApplicationId == client?.Id.Value && x.ApplicationId.HasValue)
                ?? throw Denied();
            source = directory.Id;
            if (client is null || client.Status != ApplicationStatus.Active || client.AllowedGrantTypes is not ["client_credentials"] || client.AllowedScopes is not ["ois.scim"]
                || principal.GetAudiences() is not ["urn:ois:scim"] || !principal.HasScope("ois.scim")) { throw Denied(); }

            Result<ResourceTokenProjection> projection = await resources.ProjectAsync(new(clientId, ["ois.scim"], ["urn:ois:scim"], null), ct);
            if (projection.IsFailure || projection.Value.GrantRevisions.Count != 1) { throw Denied(); }
            KeyValuePair<Guid, long> grant = projection.Value.GrantRevisions.Single();
            if (!principal.HasClaim("ois.grant_revision", $"{grant.Key:D}:{grant.Value}")) { throw Denied(); }
            bool Has(string permission) => principal.HasClaim("permission", permission) && projection.Value.Permissions.Contains(permission, StringComparer.Ordinal);
            if (resource is "Users" or "Groups")
            {
                string key = "scim:" + resource.ToLowerInvariant();
                if (!Has(key + (write ? ":write" : ":read"))) { throw Denied(); }
                Guid? keyId = id is null ? null : Guid.TryParse(id, out Guid parsed) ? parsed : throw Missing();
                if ((keyId is null && request.Method is not ("GET" or "POST")) || (keyId.HasValue && request.Method == "POST"))
                {
                    throw new ProvisioningFailure(405, "Check the method and resource path.");
                }
                string root = (configuration["OpenIddict:Issuer"] ?? $"{request.Scheme}://{request.Host}{request.PathBase}").TrimEnd('/') + "/scim/v2/" + resource + "/";
                result = resource == "Users"
                    ? await UsersAsync(directory, request, keyId, body, root, ct)
                    : await GroupsAsync(source, request, keyId, body, root, ct);
            }
            else
            {
                if (!Has("scim:users:read") && !Has("scim:groups:read") && !Has("scim:users:write") && !Has("scim:groups:write")) { throw Denied(); }
                if (write || id is not null) { throw Missing(); }
                result = new(200, Discovery(resource));
            }
            if (write)
            {
                string? identifier = result.Location?.Split('/')[^1] ?? id;
                Record(source, actor, operation, result.Status,
                    Guid.TryParse(identifier, out Guid affected) ? $"Completed for {affected}" : "Completed", correlation);
                await db.SaveChangesAsync(ct);
            }
            await tx.CommitAsync(ct);
            if (result.Location is not null) { http.Response.Headers.Location = result.Location; }
            return result.Body is null ? Results.NoContent() : Results.Json(result.Body, Json, Media, result.Status);
        }
        catch (ProvisioningFailure error) { failure = error; }
        catch (JsonException) { failure = new(400, "Check JSON syntax.", "invalidSyntax"); }
        catch (ArgumentException) { failure = Invalid(); }
        catch (DbUpdateConcurrencyException) { failure = new(409, "Resource changed. Read it again before retrying."); }
        catch (DbUpdateException error) when (error.InnerException is Npgsql.PostgresException { SqlState: "23505" }
            or Microsoft.Data.Sqlite.SqliteException { SqliteExtendedErrorCode: 2067 or 1555 }) { failure = Conflict(); }

        // Transaction disposal has rolled back every pending change before the independent denial save.
        db.ChangeTracker.Clear();
        Record(source, actor, operation, failure.Status, failure.Message, correlation);
        await db.SaveChangesAsync(CancellationToken.None);
        if (failure.Status == 401) { http.Response.Headers.WWWAuthenticate = "Bearer"; }
        return Results.Json(new
        {
            schemas = new[] { Message + "Error" }, status = failure.Status.ToString(CultureInfo.InvariantCulture),
            detail = failure.Message, scimType = failure.Type, correlationId = correlation
        }, Json, Media, failure.Status);
    }

    internal void Record(string source, string actor, string operation, int status, string reason, string correlation)
    {
        db.ProvisioningEvents.Add(new()
        {
            Source = source, Operation = operation, Status = status, Reason = reason, CorrelationId = correlation, Timestamp = clock.UtcNow
        });
        db.AuditLogEntries.Add(new AuditLogEntry
        {
            UserId = actor, Action = status >= 400 ? "Provisioning.Denied" : "Provisioning.Completed",
            EntityType = "DirectorySource", EntityId = source, Timestamp = clock.UtcNow,
            Details = $"{operation} {status} {reason} Correlation {correlation}"
        });
    }
}
