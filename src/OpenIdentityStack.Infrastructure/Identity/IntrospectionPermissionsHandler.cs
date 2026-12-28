using OpenIdentityStack.Application.Authorization;
using System.Collections.Immutable;
using System.Security.Claims;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIdentityStack.Application.Applications;
using OpenIdentityStack.Application.Resources;
using OpenIdentityStack.Domain.Resources;

namespace OpenIdentityStack.Infrastructure.Identity;

internal sealed class IntrospectionPermissionsHandler : IOpenIddictServerHandler<OpenIddictServerEvents.HandleIntrospectionRequestContext>
{
    private readonly IResourcePermissionService projection;
    private readonly IResourceAccessRepository resources;
    private readonly IApplicationRepository applications;

    internal IntrospectionPermissionsHandler(
        IResourcePermissionService projection,
        IResourceAccessRepository resources,
        IApplicationRepository applications)
    {
        this.projection = projection;
        this.resources = resources;
        this.applications = applications;
    }

    public async ValueTask HandleAsync(OpenIddictServerEvents.HandleIntrospectionRequestContext context)
    {
        ClaimsPrincipal? principal = context.GenericTokenPrincipal;
        string? clientId = principal?.GetClaim(OpenIddictConstants.Claims.ClientId);
        Domain.Applications.Application? caller = await applications.GetByClientIdAsync(context.Request.ClientId ?? string.Empty, context.CancellationToken);
        if (principal is null || string.IsNullOrEmpty(clientId) || caller is null || caller.Status != Domain.Applications.ApplicationStatus.Active)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidToken);
            return;
        }

        ImmutableArray<string> audiences = principal.GetAudiences();
        if (audiences.IsEmpty) { audiences = principal.GetResources(); }
        if (audiences.IsEmpty)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidToken);
            return;
        }

        foreach (string audience in audiences)
        {
            ProtectedResource? resource = await resources.FindByAudienceAsync(audience, context.CancellationToken);
            if (resource is null || await resources.GetGrantAsync(caller.Id, resource.Id, context.CancellationToken) is null)
            {
                context.Reject(OpenIddictConstants.Errors.InvalidToken);
                return;
            }
        }

        string? subject = principal.GetClaim(OpenIddictConstants.Claims.Subject);
        string? actorType = principal.GetClaim(ResourceTokenActorTypes.ClaimType);
        UserId? userId;
        if (actorType == ResourceTokenActorTypes.User)
        {
            if (!Guid.TryParse(subject, out Guid value))
            {
                context.Reject(OpenIddictConstants.Errors.InvalidToken);
                return;
            }
            userId = new UserId(value);
        }
        else if (actorType == ResourceTokenActorTypes.Application)
        {
            userId = null;
        }
        else if (actorType is not null)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidToken);
            return;
        }
        else
        {
            // Legacy tokens predate the explicit actor marker. Retain their prior
            // subject evidence rules, but reject the ambiguous equal-ID shape.
            bool applicationSubject = principal.HasClaim(TokenSubjectClaims.Kind, TokenSubjectClaims.Application);
            if (subject == clientId && !applicationSubject && !principal.HasClaim(UserCredentialClaims.Revision))
            {
                context.Reject(OpenIddictConstants.Errors.InvalidToken);
                return;
            }
            userId = !applicationSubject && Guid.TryParse(subject, out Guid legacyUserId) ? new UserId(legacyUserId) : null;
        }
        Result<ResourceTokenProjection> result = await projection.ProjectAsync(new ResourceTokenRequest(clientId, principal.GetScopes(), audiences, userId,
            principal.FindAll("permission").Select(static claim => claim.Value).ToArray(), audiences), context.CancellationToken);
        if (result.IsFailure)
        {
            context.Reject(OpenIddictConstants.Errors.InvalidToken);
            return;
        }

        context.Claims.Remove("permission");
        context.Claims[ResourceTokenActorTypes.ClaimType] = userId is null
            ? ResourceTokenActorTypes.Application : ResourceTokenActorTypes.User;
        context.Claims["permissions"] = new OpenIddictParameter(result.Value.Permissions.Select(static permission => (string?)permission).ToImmutableArray());
    }
}
