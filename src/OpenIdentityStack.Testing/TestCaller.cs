using System.Security.Claims;
using OpenIdentityStack.AspNetCore;

namespace OpenIdentityStack.Testing;

public static class TestCaller
{
    public static ClaimsPrincipal Create(Uri issuer, string resource, string subject, ActorType actor, params string[] permissions)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        return new ClaimsPrincipal(new ResourceIdentity(issuer.AbsoluteUri, resource, subject, actor, permissions));
    }
}
