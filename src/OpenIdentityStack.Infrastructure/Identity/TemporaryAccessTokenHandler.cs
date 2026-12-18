using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIdentityStack.Application.Authentication;

namespace OpenIdentityStack.Infrastructure.Identity;

// Cap both the persisted token entry and the signed exp claim. Refreshes resolve roles again.
internal sealed class TemporaryAccessTokenHandler(TemporaryAccessDeadline deadline)
    : IOpenIddictServerHandler<OpenIddictServerEvents.GenerateTokenContext>
{
    public ValueTask HandleAsync(OpenIddictServerEvents.GenerateTokenContext context)
    {
        if (deadline.ExpiresAt is { } end &&
            context.TokenType is OpenIddictConstants.TokenTypeIdentifiers.AccessToken or OpenIddictConstants.TokenTypeIdentifiers.IdentityToken &&
            (context.Principal.GetExpirationDate() is not { } expiration || expiration > end))
        {
            context.Principal.SetExpirationDate(end);
        }

        return ValueTask.CompletedTask;
    }
}
