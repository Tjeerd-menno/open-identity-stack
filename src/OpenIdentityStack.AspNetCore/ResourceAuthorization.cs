using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

[assembly: InternalsVisibleTo("OpenIdentityStack.Testing")]

namespace OpenIdentityStack.AspNetCore;

public enum ActorType { User, Workload }

public sealed record ActorRequirement(ActorType Actor) : IAuthorizationRequirement;

public sealed class PermissionRequirement : IAuthorizationRequirement
{
    internal FrozenSet<string> Permissions { get; }
    internal bool RequireAll { get; }

    private PermissionRequirement(bool requireAll, string[] permissions)
    {
        if (permissions is not { Length: > 0 } || permissions.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Supply at least one named permission.", nameof(permissions));
        }
        RequireAll = requireAll;
        Permissions = permissions.ToFrozenSet(StringComparer.Ordinal);
    }

    public static PermissionRequirement One(string permission) => new(true, [permission]);
    public static PermissionRequirement All(params string[] permissions) => new(true, permissions);
    public static PermissionRequirement Any(params string[] permissions) => new(false, permissions);
}

internal sealed class ResourceIdentity : ClaimsIdentity
{
    public string Issuer { get; }
    public string Audience { get; }
    public string Subject { get; }
    public ActorType Kind { get; }
    public FrozenSet<string> Permissions { get; }

    public ResourceIdentity(string issuer, string audience, string subject, ActorType actor, IEnumerable<string> permissions)
        : base(ResourceExtensions.Scheme, "sub", ClaimTypes.Role)
    {
        Issuer = issuer;
        Audience = audience;
        Subject = subject;
        Kind = actor;
        Permissions = permissions.ToFrozenSet(StringComparer.Ordinal);
        AddClaim(new Claim("sub", subject, ClaimValueTypes.String, issuer));
        AddClaim(new Claim("aud", audience, ClaimValueTypes.String, issuer));
        AddClaim(new Claim("ois.actor_type", actor == ActorType.User ? "user" : "application", ClaimValueTypes.String, issuer));
        foreach (string permission in Permissions) { AddClaim(new Claim("permission", permission, ClaimValueTypes.String, issuer)); }
    }

    public static ResourceIdentity? Current(ClaimsPrincipal caller, ResourceOptions options)
        => caller.Identities.OfType<ResourceIdentity>().Where(identity =>
            identity.Issuer == options.Issuer.AbsoluteUri && identity.Audience == options.Audience).Take(2).ToArray()
            is [ResourceIdentity current] ? current : null;
}

internal sealed class AccessHandler(ResourceOptions options) : IAuthorizationHandler
{
    public Task HandleAsync(AuthorizationHandlerContext context)
    {
        if (ResourceIdentity.Current(context.User, options) is not { } identity) { return Task.CompletedTask; }
        foreach (IAuthorizationRequirement requirement in context.PendingRequirements.ToArray())
        {
            if (requirement switch
            {
                ActorRequirement actor => actor.Actor == identity.Kind,
                PermissionRequirement { RequireAll: true } all => all.Permissions.IsSubsetOf(identity.Permissions),
                PermissionRequirement any => any.Permissions.Overlaps(identity.Permissions),
                _ => false
            })
            {
                context.Succeed(requirement);
            }
        }
        return Task.CompletedTask;
    }
}

public sealed record CallerPermissions(string Issuer, string Subject, string Resource, string Actor, string[] Permissions);

public static partial class ResourceExtensions
{
    public static RouteHandlerBuilder MapOpenIdentityStackPermissions(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/me/permissions", static (HttpContext context, ResourceOptions options) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var identity = ResourceIdentity.Current(context.User, options);
            return identity is null ? Results.Forbid() : Results.Ok(new CallerPermissions(identity.Issuer, identity.Subject,
                identity.Audience, identity.Kind == ActorType.User ? "user" : "application", identity.Permissions.Order(StringComparer.Ordinal).ToArray()));
        }).RequireAuthorization(new AuthorizationPolicyBuilder(Scheme).RequireAuthenticatedUser().Build());
}
