# Testing strategy

Choose the smallest test that can observe the behavior at risk. Add another layer when it can catch a different failure.

## Contract or API test?

A contract test reads a published artifact such as `contracts/openapi/001-openiddict-iam/admin-api.yaml`. An API integration test sends requests to a running test server and checks observable effects.

For example, consider enabling an application.

- **Contract.** In `ApplicationsEndpointContractTests`, locate `POST /applications/{id}/enable` and check that its own responses include a 409 referencing `ConflictError`. A 409 on a neighboring operation should never satisfy this check.
- **Application.** Force a stale authority revision when saving a lifecycle change. Assert the conflict result and verify no success audit was written.
- **API.** In `ApplicationsEndpointWorkflowTests`, disable and re-enable a real application using the authenticated client. Check the returned state after each transition. Exercise denied requests separately.

Keep the contract project independent of the database, AppHost and user credentials. If a test creates users or queries persistence, put those steps in the API or infrastructure suite. Keep any independent schema assertions in the contract suite.

For breaking changes, consult the [compatibility policy](compatibility.md). The pull request comparison checks the published OpenAPI files against the base commit.

## Where to add a regression

Project names below omit the `OpenIdentityStack.` prefix.

| Suite | Example of a failure it should catch |
| --- | --- |
| `Domain.Tests` | Adding the same member twice creates a duplicate in a group. |
| `Application.Tests` | A failed application save leaves the newly created protocol projection behind. |
| `Infrastructure.Tests` | A stale provider policy write overwrites a concurrent change. |
| `Api.UnitTests` | A permission requirement grants access without the required permission. |
| `Contract.Tests` | A documented response disappears from an OpenAPI operation. |
| `Api.Tests` | Listing credentials returns the initial secret again. |
| `Architecture.Tests` | An application permission use case bypasses the transaction boundary for auditing. |
| Management Web component tests | A user missing one required permission sees a privileged action. |
| `ManagementWeb.E2ETests` | The browser loses the authenticated session while navigating between pages. |

For a denied security operation, assert both the absence of the mutation and the presence of the committed denial audit. For privileged approvals, exercise the five-minute human authentication window on both sides of the boundary.

## Run a focused check

From the repository root, restore and build once.

```sh
dotnet restore OpenIdentityStack.slnx
dotnet build OpenIdentityStack.slnx --no-restore
```

Run each affected project separately. These examples check the contract suite and a single application test class.

```sh
dotnet test --project tests/OpenIdentityStack.Contract.Tests/OpenIdentityStack.Contract.Tests.csproj --no-build
dotnet test --project tests/OpenIdentityStack.Application.Tests/OpenIdentityStack.Application.Tests.csproj --no-build -- --filter-class '*ApplicationLifecycleUseCaseTests'
```

For frontend changes, run the following in `src/OpenIdentityStack.ManagementWeb`.

```sh
npm ci --ignore-scripts
npm run type-check
npm run lint
npm test
```

See the [code coverage guide](CODE_COVERAGE_GUIDE.md) to inspect which production lines the tests exercised.
