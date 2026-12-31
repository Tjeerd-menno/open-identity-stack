using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using OpenIdentityStack.Api.Authorization;
using OpenIdentityStack.Domain.Common;
using OpenIdentityStack.Domain.Federation;
using OpenIdentityStack.Domain.Users;
using OpenIdentityStack.Infrastructure.Persistence;

namespace OpenIdentityStack.Api.Authentication;

public sealed record ConnectedIdentity(Guid Provider, string Name, bool Removable, bool Quarantined);
public sealed record ConnectionPage(ConnectedIdentity[] Items, bool Fresh);
public sealed record LinkConfirmation(Guid Intent, string Name, string Issuer, string Subject,
    string AccountEmail, string? ProviderEmail = null);

public sealed partial class MyAccountController
{
    private sealed record LinkProof(Guid Session, Guid Provider, Guid Version, string Authority, string? Issuer, string? Subject);

    [HttpGet("Connections")]
    public async Task<IActionResult> Connections(CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null) { return this.Challenge("Cookies"); }
        return this.View(new ConnectionPage(user.UpstreamIdentities.Select(i => new ConnectedIdentity(i.ProviderId.Value,
            i.ProviderName, !i.IsQuarantined && i.AssociationEvidence == IdentityAssociationEvidence.UserConfirmed,
            i.IsQuarantined)).ToArray(), this.Fresh(user)));
    }

    [HttpPost("Connections/Start"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> StartLink([FromForm] string? name, [FromServices] IDynamicAuthenticationSchemeService schemes,
        [FromServices] AdministrativeMfaPolicy policy, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        UpstreamProvider? provider = await this.db.UpstreamProviders.SingleOrDefaultAsync(p => p.Name == name, ct);
        if (user is null || !this.Fresh(user) || user.Id.Value == policy.EmergencyUserId || provider is null ||
            !provider.IsActive || user.GetUpstreamIdentity(provider.Id) is not null)
        {
            return await this.DeniedAsync(user, "Account.Link");
        }
        AccountAction? intent = await this.db.AccountActions.SingleOrDefaultAsync(a => a.UserId == user.Id && a.Purpose == AccountPurpose.Link, ct);
        if (intent is null)
        {
            intent = new AccountAction { UserId = user.Id, Purpose = AccountPurpose.Link, Destination = provider.Name };
            this.db.AccountActions.Add(intent);
        }
        intent.Destination = provider.Name;
        intent.RequestedAt = this.clock.UtcNow.ToUnixTimeSeconds();
        intent.ExpiresAt = intent.RequestedAt + 300;
        intent.Revision = Guid.NewGuid();
        intent.SecurityVersion = user.SecurityVersion;
        intent.Proof = JsonSerializer.Serialize(new LinkProof(this.CurrentSession.Value, provider.Id.Value,
            provider.IdentityVersion, provider.Authority, null, null));
        try { await this.RecordAsync(user, "Account.LinkStarted", ct); }
        catch (DbUpdateException) { return await this.DeniedAsync(user, "Account.Link"); }

        await schemes.RegisterSchemeAsync(provider, ct);
        await this.HttpContext.SignOutAsync("ExternalCookie");
        var challenge = new OpenIdConnectChallengeProperties
        {
            RedirectUri = this.Url.Action(nameof(LinkCallback)), MaxAge = TimeSpan.Zero,
            Items = { ["prompt"] = "login", [ExternalIdentityProperties.LinkIntent] = intent.Revision.ToString() }
        };
        return this.Challenge(challenge, provider.Name);
    }

    private async Task<(AccountAction? Intent, LinkProof? Proof, UpstreamProvider? Provider)> LinkAsync(
        User? user, Guid revision, CancellationToken ct)
    {
        if (user is null || !this.Fresh(user)) { return default; }
        long now = this.clock.UtcNow.ToUnixTimeSeconds();
        AccountAction? intent = await this.db.AccountActions.SingleOrDefaultAsync(a => a.UserId == user.Id &&
            a.Purpose == AccountPurpose.Link && a.Revision == revision && a.ExpiresAt > now &&
            a.SecurityVersion == user.SecurityVersion, ct);
        if (intent?.Proof is null || JsonSerializer.Deserialize<LinkProof>(intent.Proof) is not { } proof ||
            proof.Session != this.CurrentSession.Value) { return default; }
        var id = new UpstreamProviderId(proof.Provider);
        UpstreamProvider? provider = await this.db.UpstreamProviders.SingleOrDefaultAsync(p => p.Id == id, ct);
        if (provider is null || !provider.IsActive || provider.IdentityVersion != proof.Version ||
            provider.Authority != proof.Authority || provider.Name != intent.Destination) { return default; }
        return (intent, proof, provider);
    }

    [HttpGet("Connections/Callback")]
    public async Task<IActionResult> LinkCallback(CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        AuthenticateResult ticket = await this.HttpContext.AuthenticateAsync("ExternalCookie");
        await this.HttpContext.SignOutAsync("ExternalCookie");
        AuthenticationProperties? properties = ticket.Properties;
        if (user is null || !ticket.Succeeded || properties is null ||
            !Guid.TryParse(properties.GetString(ExternalIdentityProperties.LinkIntent), out Guid revision))
        {
            return await this.DeniedAsync(user, "Account.LinkProof");
        }
        (AccountAction? intent, LinkProof? proof, UpstreamProvider? provider) = await this.LinkAsync(user, revision, ct);
        string? issuer = properties.GetString(ExternalIdentityProperties.ValidatedIssuer);
        string? subject = properties.GetString(ExternalIdentityProperties.ValidatedSubject);
        if (intent is null || proof is null || provider is null || proof.Subject is not null ||
            properties.GetString(ExternalIdentityProperties.ProviderId) != provider.Id.Value.ToString() ||
            properties.GetString(ExternalIdentityProperties.Authority) != provider.Authority ||
            properties.GetString(ExternalIdentityProperties.ProviderName) != provider.Name ||
            string.IsNullOrWhiteSpace(issuer) || issuer != (provider.BoundIssuer ?? provider.Authority) ||
            string.IsNullOrWhiteSpace(subject) || subject.Length > 512 ||
            !long.TryParse(properties.GetString(ExternalIdentityProperties.AuthenticationTime), NumberStyles.None,
                CultureInfo.InvariantCulture, out long authenticated) ||
            authenticated < intent.RequestedAt || authenticated > this.clock.UtcNow.ToUnixTimeSeconds())
        {
            return await this.DeniedAsync(user, "Account.LinkProof");
        }
        intent.Proof = JsonSerializer.Serialize(proof with { Issuer = issuer, Subject = subject });
        intent.Revision = Guid.NewGuid();
        try { await this.db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return await this.DeniedAsync(user, "Account.LinkProof"); }
        return this.View("ConfirmLink", new LinkConfirmation(intent.Revision, provider.DisplayName, issuer, subject,
            user.Email, properties.GetString(ExternalIdentityProperties.VerifiedEmail)));
    }

    [HttpPost("Connections/Confirm"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> ConfirmLink([FromForm] Guid revision, [FromForm] string? decision, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        (AccountAction? intent, LinkProof? proof, UpstreamProvider? provider) = await this.LinkAsync(user, revision, ct);
        if (user is null || intent is null || provider is null || proof?.Subject is null || proof.Issuer is null)
        {
            return await this.DeniedAsync(user, "Account.Link");
        }
        this.db.AccountActions.Remove(intent);
        try
        {
            if (decision == "cancel") { await this.RecordAsync(user, "Account.LinkCancelled", ct); }
            else
            {
                await using IDbContextTransaction transaction = await this.db.Database.BeginTransactionAsync(ct);
                bool conflict = await this.db.HasIdentityConflictAsync(provider.Id, proof.Issuer, proof.Subject, ct);
                if (decision != "confirm" || conflict)
                {
                    await this.RecordAsync(user, "Account.LinkDenied", CancellationToken.None);
                    await transaction.CommitAsync(CancellationToken.None);
                    this.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return this.View("Notice", "This identity cannot be connected.");
                }
                if (provider.BindIssuer(proof.Issuer, proof.Authority).IsFailure ||
                    user.ConfirmIdentity(provider, proof.Subject, proof.Issuer).IsFailure)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    return await this.DeniedAsync(user, "Account.Link");
                }
                // Compare the active registration and issuer even if already bound.
                this.db.Entry(provider).Property(p => p.IdentityConfigurationLocked).IsModified = true;
                await this.RecordAsync(user, "Account.IdentityLinked", ct);
                await transaction.CommitAsync(ct);
            }
        }
        catch (DbUpdateException) { return await this.DeniedAsync(user, "Account.Link", "This identity cannot be connected."); }
        return this.RedirectToAction(nameof(Connections));
    }

    [HttpPost("Connections/Remove"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> Disconnect([FromForm] Guid provider, [FromForm] bool confirm, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        var id = new UpstreamProviderId(provider);
        if (user is null || !this.Fresh(user) || !confirm || !await this.HasIndependentLoginAsync(user, id, ct) ||
            user.DisconnectIdentity(id, this.clock).IsFailure)
        {
            return await this.DeniedAsync(user, "Account.Unlink", "Use another working sign-in method first. Managed and quarantined connections cannot be removed.");
        }
        return await this.FinishChangeAsync(user, "Account.IdentityRemoved", ct);
    }

    private async Task<bool> HasIndependentLoginAsync(User user, UpstreamProviderId target, CancellationToken ct)
    {
        // Require the current, freshly proven route itself to survive removal.
        string? name = this.User.FindFirstValue("provider");
        if (name is null)
        {
            if ((await this.db.AuthenticationSettings.SingleOrDefaultAsync(ct))?.IsLocalDefault == false) { return false; }
            if (this.User.FindFirstValue(LocalAuthenticationPolicy.Evidence) != LocalAuthenticationPolicy.Passkey)
            {
                return user.HasPassword();
            }
            string? rp = AccountPasskeys.Origin(this.HttpContext.RequestServices.GetRequiredService<IConfiguration>())?.IdnHost;
            return rp is not null && await this.db.Passkeys.AnyAsync(key => key.UserId == user.Id &&
                key.SecurityVersion == user.SecurityVersion && key.RelyingParty == rp, ct);
        }
        UpstreamIdentity? independent = user.UpstreamIdentities.FirstOrDefault(i =>
            i.ProviderId != target && i.ProviderName == name && !i.IsQuarantined);
        if (independent is null) { return false; }
        return await this.db.UpstreamProviders.AnyAsync(p => p.Id == independent.ProviderId &&
            p.Status == ProviderStatus.Active && p.BoundIssuer == independent.Issuer, ct);
    }
}
