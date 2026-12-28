# Protect an API with encrypted access tokens

Use `OpenIdentityStack.AspNetCore` 1.x on ASP.NET Core 11. The API authenticates to the issuer's introspection endpoint on each request. The issuer decrypts the token and checks current session state and grants. Only the issuer holds the access-token decryption key.

## Run the reference application

From a clean checkout, install .NET SDK 11.0.100 or a newer 11.x SDK, Node 24 LTS or later, npm 11+ and PowerShell 7.4+. Leave loopback ports 7440 through 7443 free. On Linux, install Chromium's OS dependencies. Run these commands from the repository root.

```powershell
pwsh -NoProfile -File ./tests/integrations/run.ps1 -InstallBrowser
```

This builds the server and isolated test issuer bootstrap, packs four NuGet libraries and two npm packages, restores a clean consumer, then runs the worker and a headless Chromium session. The consumer uses only packaged dependencies. The separate issuer bootstrap needs the repository's server projects. The sample starts a real issuer with SQLite, separate signing and encryption keys, and access-token encryption enabled. It creates a new ordinary user, a public SPA, two confidential introspection clients and an independent worker. It generates short-lived HTTPS certificates and trusts the exact local certificate or public key in the test processes. It does not change the system trust store.

| Caller | Orders, port 7441 | Reports, port 7442 |
| --- | --- | --- |
| Browser after one sign-in | Read and edit | Read |
| Worker before and after logout | Read | Read and edit |

Expect HTTP 200 on permitted calls. The browser test sends the Orders token to Reports and expects 401, then calls the hidden Reports edit route directly and expects 403. Withdrawing the SPA's Orders grant denies its next call. Signing out invalidates the Reports token, while the worker still succeeds. The test removes only its own session directory and processes. Re-running creates a new disposable database. Package files remain under `artifacts/integrations`.

Run smaller checks independently. Omit `-InstallBrowser` after installing Chromium. With prepopulated third-party package caches and an installed browser, use `-Offline` on either script.

```powershell
pwsh -NoProfile -File ./tests/integrations/pack.ps1
pwsh -NoProfile -File ./tests/integrations/run.ps1 -NoBuild
dotnet run --project tests/OpenIdentityStack.Infrastructure.Tests -- -class OpenIdentityStack.Infrastructure.Tests.Identity.IntrospectionPermissionsHandlerTests
```

The sample source lives in `tests/integrations/Consumer` and `tests/integrations/spa`. The client checks run from the repository root with `dotnet tests/integrations/Consumer/bin/Debug/net11.0/Consumer.dll check`. The browser source demonstrates callback routing, sign-in, silent renewal, sign-out and explicit permission gates.

## Register a business API

1. Register a permission namespace and concrete keys, for example `orders:item:read` and `orders:item:edit`. Create a protected resource with scope `orders`, audience `urn:sample:orders` and namespace `orders`.
2. Create a confidential client whose ID equals the audience, with its own secret, the scope and an explicit resource grant. Both grant lists can be empty for an introspection-only caller. This gives it no worker permissions.
3. Give the public SPA a delegated ceiling and its user a matching role. Give the background client its own application ceiling. Each requested resource needs a distinct business scope. Request one resource per access token. A combined audience would make the permission list ambiguous.
4. Configure the API with the issuer's exact HTTPS base URI ending in a slash, the audience and its own introspection secret. Store the secret outside source control.

Install the local package after running the pack script.

```powershell
dotnet add package OpenIdentityStack.AspNetCore --version 1.0.0 --source ./artifacts/integrations
```

A complete minimal API can use this `Program.cs`.

```csharp
using OpenIdentityStack.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenIdentityStack(new ResourceOptions
{
    Issuer = new Uri("https://identity.example.com/"),
    Audience = "urn:sample:orders",
    ClientId = "urn:sample:orders",
    ClientSecret = builder.Configuration["IntrospectionSecret"]
        ?? throw new InvalidOperationException("Missing introspection secret.")
});
var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenIdentityStackPermissions();
app.MapGet("/orders", () => Results.Ok()).RequireAuthorization(policy =>
    policy.AddRequirements(PermissionRequirement.One("orders:item:read")));
app.MapPost("/orders", () => Results.NoContent()).RequireAuthorization(policy =>
    policy.AddRequirements(new ActorRequirement(ActorType.User),
        PermissionRequirement.All("orders:item:read", "orders:item:edit")));
app.Run();
```

Use `PermissionRequirement.Any` for explicitly alternative permissions. `ActorType.Workload` requires a machine caller. Policies use the matching authoritative identity and exact permission keys. Roles and ordinary claims cannot substitute. `OpenIdentityStack.Testing` supplies `TestCaller.Create` for unit tests. Include a real issuer check before deployment.

`GET /me/permissions` is opt-in and returns `issuer`, `subject`, `resource`, `actor` and a list of `permissions` for the calling token. Responses specify `Cache-Control: no-store`. This business endpoint is separate from the administrative `/api/me`. For cross-origin browser clients configure CORS with the exact SPA origin, allowed methods and Authorization header.

## Install the browser packages

After packing, use the two tarballs with React 19. The SPA build in this repository uses TypeScript 6 and an ES2022-capable browser.

```powershell
npm install ./artifacts/integrations/openidentitystack-client-1.0.0.tgz ./artifacts/integrations/openidentitystack-react-1.0.0.tgz
```

Use one `IdentityClient` per issuer and SPA. Register the exact interactive callback, silent callback and post-logout URLs. Use a public authorization-code client with PKCE. The first configured resource drives sign-in. Further resources use silent authorization against the existing SSO session. The SDK keeps opaque access tokens in memory. A reload requires a new sign-in. Do not supply a client secret or an Admin API grant.

Wrap the tree in `IdentityProvider`. `useSession` distinguishes signed-out, signing-in, authenticated, expired and failed callback states. `useAccessToken(audience)` returns a token acquisition function. Prefer `client.request` to constrain the destination. `usePermissions(audience)` refreshes the API's current permissions on mount and window focus. Explicitly refresh after changes. Gate views with `permits` or `PermissionGateView` using an explicit `all` or `any` mode. Pending, denied, unavailable and signed-out states hide actions. Every API enforces the decision independently.

## Troubleshooting and revocation

| Symptom | Recovery |
| --- | --- |
| 401 | Check the exact issuer, scope, audience, session and introspection credentials. Reauthenticate after revocation. |
| 403 | Compare the resource ceiling with the user's active roles, or inspect the worker's application permissions. |
| `invalid_target` | Check scope mapping. The default uses the business scope to select the audience. Enable `sendResourceIndicator` only when the server also accepts explicit OAuth resource indicators. |
| Silent renewal expires | Check redirect URIs, iframe restrictions and issuer cookies. Restart interactive sign-in. |
| Endpoint unavailable | Inspect the internal `ois-introspection` health check and the `ois.introspection.duration` histogram on meter `OpenIdentityStack.AspNetCore`. Check TLS trust, connectivity and the timeout before retrying. |

The default timeout is five seconds. Cancellation flows from the incoming request. Failures never authorize. The health check reports the last observed outcome without probing or disclosing tokens. Keep it internal. `CacheLifetime` defaults to zero. A positive duration permits stale authorization until the earlier of token expiry and that interval, capped at five minutes. Each API registration owns its cache. Restart with fresh options when rotating credentials. Leave caching disabled for next-request revocation.

## Compatibility and release

Use matching 1.x versions of each package pair. The .NET libraries target .NET 11. The browser packages expose ESM and TypeScript declarations. Within 1.x preserve the public signatures, explicit permission semantics and current-caller fields. Additive response properties are supported. Changing or removing required fields, changing defaults that weaken authorization or dropping a supported runtime requires a major release.

Upgrade the issuer first to include the explicit `ois.actor_type` and current `permissions` fields in active introspection responses. Existing deployments need the described resource and grant configuration. No database migration or Admin API change is required. The development-only encryption switch is `OpenIddict:EncryptDevelopmentAccessTokens`. Production encryption remains mandatory.

For release, update package and consumer versions together, review the public contract and run the packaged workflow. Record test evidence and artifact versions. Publish approved artifacts separately through the release process. The verification workflow has read-only repository access and never publishes to a registry.

See [worker and administrative automation](machine-to-machine.md) for the other .NET packages.
