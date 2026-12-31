using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using OpenIdentityStack.Application.Abstractions;
using OpenIdentityStack.Application.Roles.Queries;
using OpenIdentityStack.Application.Users.Queries;
using OpenIdentityStack.Domain.Users;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OpenIdentityStack.Api.Authentication;

public sealed record PersonalRole(string Name, RoleSource Source, DateTimeOffset? Until);
public sealed record ConsentSummary(string Application, string Name, string ClientId, string[] Scopes);
public sealed record AccessPage(PersonalRole[] Roles, List<ConsentSummary> Consents);

public sealed partial class MyAccountController
{
    [HttpGet("Access")]
    public async Task<IActionResult> Access([FromServices] IGetUserEffectiveRolesQueryHandler roles,
        [FromServices] IOpenIddictAuthorizationManager grants, [FromServices] IOpenIddictApplicationManager apps, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null) { return this.Challenge("Cookies"); }
        var sources = new List<RoleSource>();
        Result<IReadOnlyList<RoleDto>> result = await roles.HandleWithSourcesAsync(user.Id, sources, ct);
        if (result.IsFailure) { return await this.DeniedAsync(user, "Account.Access"); }
        PersonalRole[] effective = (from role in result.Value join source in sources on role.Name equals source.Role
                                    select new PersonalRole(role.DisplayName, source, role.AssignedUntil)).ToArray();
        var byApp = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        await foreach (object grant in ConsentsAsync(grants, user, null, ct))
        {
            if (await grants.GetApplicationIdAsync(grant, ct) is not string id) { continue; }
            if (!byApp.TryGetValue(id, out SortedSet<string>? scopes))
            {
                scopes = new SortedSet<string>(StringComparer.Ordinal);
                byApp.Add(id, scopes);
            }
            scopes.UnionWith(await grants.GetScopesAsync(grant, ct));
        }
        var consents = new List<ConsentSummary>();
        foreach ((string id, SortedSet<string> scopes) in byApp)
        {
            object? app = await apps.FindByIdAsync(id, ct);
            if (app is null) { continue; }
            string clientId = await apps.GetClientIdAsync(app, ct) ?? id;
            string name = await apps.GetDisplayNameAsync(app, ct) ?? "Application";
            consents.Add(new ConsentSummary(id, name, clientId, scopes.ToArray()));
        }
        this.ViewData["ZoneInfo"] = user.ZoneInfo;
        return this.View(new AccessPage(effective, consents));
    }

    private static async IAsyncEnumerable<object> ConsentsAsync(IOpenIddictAuthorizationManager grants, User user,
        string? application, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (object grant in grants.FindAsync(user.Id.Value.ToString(), application, Statuses.Valid,
            AuthorizationTypes.Permanent, null, ct))
        {
            if ((await grants.GetPropertiesAsync(grant, ct)).ContainsKey(AuthorizationController.ConsentedClaimsProperty))
            {
                yield return grant;
            }
        }
    }

    [HttpPost("Withdraw"), EnableRateLimiting("InteractiveLogin")]
    public async Task<IActionResult> Withdraw([FromForm] string? application, [FromForm] bool confirm,
        [FromServices] IOpenIddictAuthorizationManager grants, [FromServices] IOpenIddictTokenManager tokens,
        [FromServices] IConsentApprovalTransactionRunner transaction, CancellationToken ct)
    {
        User? user = await this.CurrentAsync(ct);
        if (user is null || string.IsNullOrWhiteSpace(application) || !confirm)
        {
            return await this.DeniedAsync(user, "Account.ConsentWithdrawal");
        }
        try
        {
            bool withdrawn = await transaction.ExecuteAsync(async token =>
            {
                List<object> matching = await ConsentsAsync(grants, user, application, token).ToListAsync(token);
                if (matching.Count == 0) { return false; }
                foreach (object grant in matching)
                {
                    if (await grants.GetIdAsync(grant, token) is not string id || !await grants.TryRevokeAsync(grant, token))
                    {
                        throw new DbUpdateConcurrencyException("Consent changed.");
                    }
                    await tokens.RevokeByAuthorizationIdAsync(id, token);
                }
                await this.RecordAsync(user, "Account.ConsentWithdrawn", token);
                return true;
            }, ct);
            if (withdrawn) { return this.RedirectToAction(nameof(Access)); }
        }
        catch (DbUpdateException) { /* Audit only after the transaction rolls back. */ }
        return await this.DeniedAsync(user, "Account.ConsentWithdrawal", "Consent was unavailable. Refresh and retry.");
    }
}
