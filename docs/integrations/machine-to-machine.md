# Worker and administrative automation

Build and exercise the [packaged reference application](api-protection.md) first. In a .NET 11 project, install `OpenIdentityStack.Client` 1.0.0 from the local feed under `artifacts/integrations`. Keep nuget.org enabled for the Microsoft dependencies. The reference consumer shows package source mapping in `tests/integrations/NuGet.config`.

## Call a business API

Register a confidential client for client credentials. Give it the business scope and a resource grant with the exact application permissions it needs. Each name identifies one destination, scope set and resource. Use one resource-bearing scope per client name. Register a second name for the other API. The following example runs in a .NET 11 app with the ASP.NET Core shared framework.

```csharp
using Microsoft.Extensions.DependencyInjection;
using OpenIdentityStack.Client;

var services = new ServiceCollection();
services.AddOpenIdentityStackClient(
    "orders", new Uri("https://orders.example.com/"),
    new Uri("https://identity.example.com/"), "sample-worker",
    "urn:sample:orders", ["orders"],
    cancellationToken =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        string secret = Environment.GetEnvironmentVariable("WORKER_SECRET")
            ?? throw new InvalidOperationException("Missing worker secret.");
        string version = Environment.GetEnvironmentVariable("WORKER_SECRET_VERSION")
            ?? throw new InvalidOperationException("Missing credential version.");
        return ValueTask.FromResult(new ClientCredential(secret, version));
    });
await using ServiceProvider provider = services.BuildServiceProvider();
using HttpClient orders = provider.GetRequiredService<IHttpClientFactory>().CreateClient("orders");
using HttpResponseMessage response = await orders.GetAsync("read");
Console.WriteLine((int)response.StatusCode);
```

Use a credential provider that reads a consistent secret and version together. Increment the version on rotation. Token acquisition is serialized per issuer, client, resource, requested scope set and indicator mode. The cached token is reused only for the current credential version and renewed before expiry. The SDK discovers the token endpoint from the trusted issuer, rejects redirects and restricts bearer attachment to the destination base path. Preserve redirect blocking when supplying your own primary handler. Keep an access token opaque and never log it.

A `TokenAcquisitionException` distinguishes rejected credentials, rejected grants, unavailable endpoints and invalid responses. Check credentials and rotation first, then the scope and application grant. Retry temporary outages with bounded backoff at the application boundary only when the operation is safe to repeat. The SDK does not replay a failed business request. Pass the caller's cancellation token to HTTP methods.

## Admin API client

Use the separate `OpenIdentityStack.Admin.Client` 1.x only for authorized administration. Supply an HTTPS `HttpClient` with authentication managed by the caller, a base address ending in a slash, disabled automatic redirects and an appropriate timeout. Never distribute an administrative token to the SPA or a business worker. A machine identity needs an approved administrative grant. Privileged actions that require explicit human confirmation must use the delegated administrative workflow with authentication within five minutes. This SDK cannot create such approval and never retries a denied operation with an acknowledgement header.

The typed client covers application listing, details and creation, permission registry listing, details and registration, role listing and creation, resource listing, creation and updates, and resource grant listing, configuration and withdrawal. Methods accept cancellation and return `AdminResult<T>`. The packaged consumer in `tests/integrations/Consumer/Checks.cs` shows listing multiple pages, creating an ordinary application and submitting a revised grant.

For an existing grant, read its current `Revision` with `ListGrantsAsync`, then supply that revision in `GrantConfiguration.ExpectedRevision`. Omit it for a new grant. On `Conflict`, reload the current data and review the change before submitting again. Validation failures expose field names under `Problem.Errors`. Retain `CorrelationId` and `Problem.Code` for diagnosis without logging requests or credentials. A forbidden approval request remains forbidden. HTTP 405 and 501 map to `Unsupported`. Operations outside the documented subset have no public client method. Network failures, cancellation and incompatible successful response bodies propagate as exceptions.

The package check compares response fields against the versioned 1.0.0 Admin API baseline, exercises an additive field and verifies that losing the grant revision fails compatibility. The existing Admin API routes, authorization checks and audit rules are unchanged.
