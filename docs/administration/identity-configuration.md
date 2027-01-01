# Identity configuration as code

Use `ois` to validate portable identity configuration in a pull request, compare an installation with that configuration, and apply a reviewed plan. Only `apply` changes the installation.

## Upgrade to conditional writes

Back up the database and run the existing migrator through `20270101095752_AddConfigurationRevisions`. The migration initializes a revision on each application, role, group and upstream provider. It leaves credentials, assignments and settings intact. Upgrade all API instances before enabling conditional deployments. An older API instance cannot advance these revisions. Regenerate plans after upgrading or restoring a backup.

Existing clients can continue to use their original 1.x requests. The application detail and list responses and the role responses now include a numeric `revision`. Send that value as `expectedRevision` to the new `PUT /api/admin/applications/{id}/configuration` or `PUT /api/admin/roles/{id}/configuration` operation. Use the registration ID returned by this issuer. A concurrent change returns HTTP 409. Reread the object before trying again. A missing revision blocks a managed update on an older issuer. The CLI never falls back to unconditional updates.

## Install from a trusted local build

Use the .NET 11 SDK on Windows or Linux. The source checkout must include the [Admin client](https://github.com/Tjeerd-menno/open-identity-stack/issues/762). From the repository root, build and install the versioned tool.

```sh
dotnet pack src/OpenIdentityStack.Configuration.Cli -c Release -o artifacts/tools
dotnet tool install --global OpenIdentityStack.Configuration.Cli --source ./artifacts/tools --version 1.0.0
ois config --help
```

For an upgrade, build or obtain the new package, review its version and run `dotnet tool update --global OpenIdentityStack.Configuration.Cli --source ./artifacts/tools --version <new-version>`. Pin the approved version in CI. The tool package contains its dependencies. The example workflow does not publish packages.

## Validate offline

The [YAML sample](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/contracts/configuration/examples/identity.yaml) and [equivalent JSON](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/contracts/configuration/examples/identity.json) describe an orders API, two permissions, a reader role, a single-page application and a confidential worker. The SPA gets a delegated read ceiling. The worker gets an application-level processing permission.

```sh
ois config validate contracts/configuration/examples/identity.yaml
ois config validate contracts/configuration/examples/identity.json --json
```

Validation uses no issuer or credentials. The [JSON Schema](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/contracts/configuration/identity-v1.schema.json) checks structure and profile constraints. The CLI additionally checks stable keys, duplicate fields, references, permission syntax and server profile policies. Use UTF-8, one document and simple mappings and sequences. Quote numeric strings. Use lowercase booleans. YAML anchors, aliases, tags, remote references, nulls and unknown fields are unsupported. Keep the document under 4 MiB.

Use `apiVersion: openidentitystack.io/v1`. Future optional fields may be introduced in newer tools. Upgrade and validate all deployment tools before using them, since older readers reject unknown fields. Incompatible changes require a new version.

| Collection | Stable key | Managed fields |
| --- | --- | --- |
| `namespaces` | `id` | Display name, manifest version and concrete permission keys such as `order:read` with display names |
| `resources` | `scope` | Unique immutable audience, display name, namespace set and `enabled` (defaults to true) |
| `roles` | Lowercase `name` | Display name and concrete fully qualified permissions such as `orders:order:read` |
| `applications` | `clientId` | Display name, profile, client type, grants, scopes, redirects, PKCE and consent |
| `grants` | `clientId` and `scope` | Separate delegated and application permission ceilings, plus optional `revoke` (defaults to false) |
| `groups` | Exact local `name` | Description only, with an empty string to clear it |
| `providers` | Provider `name` | Display name only |

Omitting a top-level collection or setting it to `[]` leaves those objects unmanaged. Each entry must declare its required sets, even when empty. Include referenced objects in the same document. For a managed grant, an empty permission list clears that ceiling. To revoke the association itself, set `revoke: true` with both permission lists empty. Omitting an association leaves it alone. The CLI never deletes a role, application, namespace or resource.

V1 supports Web, SinglePage, Native and MachineToMachine profiles with HTTPS or loopback HTTP callbacks without credentials, queries or fragments. Use protocol scopes and declared resource scopes. Administrative access, wildcard grants, migration profiles, users, memberships, owners, credentials, operational state and approval evidence are outside this format. Keep all labels and URIs free of sensitive information. Provision worker credentials through the separate credential workflow after deployment.

## Test permissions offline

Run these examples from the repository root with the packaged tool. They require no issuer, user account, token or deployment credentials.

```sh
ois config test contracts/configuration/examples/identity.yaml --tests contracts/configuration/examples/authorization.yaml
ois config test contracts/configuration/examples/identity.yaml --tests contracts/configuration/examples/authorization.json --overlay contracts/configuration/examples/widened.yaml --json
ois config test contracts/configuration/examples/identity.yaml --tests contracts/configuration/examples/identity.json
```

The first command passes four assertions (exit 0). The second deliberately widens the reader role and delegated ceiling and adds read access to the worker. Both denials fail (exit 2). The third passes a manifest as a test suite and fails validation (exit 1). Input or evaluation errors go to standard error. A completed `--json` run writes only the `openidentitystack.io/authorization-results/v1` report to standard output, including sorted cases, configured permissions, assertion reasons and totals.

Use the [authorization suite schema](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/contracts/configuration/authorization-tests-v1.schema.json) with `apiVersion` set to `openidentitystack.io/authorization-tests/v1`. Each entry in `cases` needs a unique identifier in `name`, an application `clientId`, a resource `scope`, a `principal`, and explicit `roles`, `allow` and `deny` arrays. Include at least one assertion. Both expectation lists must use distinct, concrete keys from declared catalogs. A typo in either list is an error. Case indices in diagnostics start at zero.

- A `delegated` case uses an authorization-code client. Assign one or more synthetic role names from the manifest. The union of their permissions is limited by the matching grant's `delegatedPermissions`.
- A `machine` case uses a MachineToMachine client with client credentials and an empty roles list. Only `applicationPermissions` on the matching grant contribute.
- The test uses the same base and optional overlay resolution as planning. Only catalog permissions mapped to the requested resource qualify. Testing also accepts terminal patterns such as `orders:order:*` in roles and ceilings for offline simulation. Deployment still requires concrete permissions.

Review the case, client, scope and reason for each mismatch. Verify the resource mapping, role and corresponding ceiling before changing an expectation. Missing references, disabled targets, revoked or absent grants and incompatible flows require a corrected input. An explicit empty ceiling yields no permissions. The simulation assumes active catalogs and tests configured permissions only. It makes no prediction about actual sign-in, account status, consent, token issuance or downstream API policy.

The Identity configuration workflow runs these examples on Windows and Linux and shows the intentional failures in its job summary. The isolated `ConfigurationDeploymentTests` fixture compares the complete permission sets with tokens from a disposable issuer. To reproduce it with a local container runtime, run `dotnet test --project tests/OpenIdentityStack.Api.Tests/OpenIdentityStack.Api.Tests.csproj -- --filter-class '*ConfigurationDeploymentTests'`.

## Resolve environment overlays

Use one explicit `--overlay` with `validate`, `diff`, `plan` or `apply`. The base and overlay can each be JSON or YAML. The base supplies the API version. If supplied, the overlay version must match. These two examples share roles and select different redirect URIs.

```sh
ois config validate contracts/configuration/examples/identity.yaml --overlay contracts/configuration/examples/staging.yaml --json
ois config validate contracts/configuration/examples/identity.json --overlay contracts/configuration/examples/production.json --json
```

Collections merge by the stable keys above. Fields supplied for a matching object replace the base values. A list replaces the entire previous list. For example, `permissions: []` removes every managed role permission and requires explicit reduction confirmation. A new key requires a complete entry. Duplicate keys, forbidden fields and unresolved references fail before contacting the issuer. Omitting a collection from the overlay or supplying an empty top-level array preserves the base objects. Anything omitted from both files remains unmanaged. The CLI never rewrites either file.

Use the same inputs for each operation. Review the resolved values and their impact before the last command.

```sh
ois config plan contracts/configuration/examples/identity.yaml --overlay contracts/configuration/examples/staging.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN --out staging-plan.json
ois config apply contracts/configuration/examples/identity.yaml --overlay contracts/configuration/examples/staging.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN --plan staging-plan.json
ois config diff contracts/configuration/examples/identity.yaml --overlay contracts/configuration/examples/staging.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN
```

## Manage existing registrations and metadata

The application operation updates the display name and OAuth settings together. Client ID, profile and client type must match. It preserves description, credentials, certificates and other unmanaged fields. It rejects inactive registrations and those needing migration review. The business role operation validates the complete set of concrete application permissions and updates it with the display name. Assignments survive. System roles, platform grants and wildcards require separate administration.

Use `ois config export --include-metadata --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN` to include groups and providers. The default export keeps the original read permissions. See `contracts/configuration/examples/metadata.yaml`. Provision the named groups and providers first. Resolve missing or case-ambiguous names on the target. An unsupported metadata read stops the deployment before writes.

The narrow reads are `GET /api/admin/groups/configuration` and `GET /api/admin/providers/configuration`. Use `PUT /api/admin/groups/{id}/configuration` with `name`, `description` and `expectedRevision`, or `PUT /api/admin/providers/{id}/configuration` with `name`, `displayName` and `expectedRevision`. Both return HTTP 204 on success. A stale revision or name returns HTTP 409. Directory-linked groups and groups with registry management authority are protected. Keep names and descriptions free of confidential information. Memberships, mappings, issuer URLs, credentials, trust and provisioning settings never belong in the manifest.

## Authorize a deployment

Select a trusted HTTPS issuer and have a secret manager inject a short-lived access token into a named environment variable such as `OIS_ADMIN_TOKEN`. Pass the variable **name** to `--token-env`. Never place a token in a command, file, log or plan. The tool does not follow redirects or sign in. The token must target the Admin API with the `ois.admin` scope and the appropriate grant ceiling.

| Operation | Required authority |
| --- | --- |
| Validate | None |
| Export, diff, plan and apply preflight | `applications:read`, `application-permissions:read`, `roles:read` |
| Create a namespace | Also `application-permissions:write` and an authorized delegated registry actor |
| Create a role | Also `roles:write` |
| Create or update an application or change a business resource or grant | Also `applications:write` |
| Replace a business role's display name and permissions | Also `roles:write` and `roles:assign` |
| Read per-permission impact | Also `users:read` and `groups:read` |
| Read or update group metadata | Also `groups:read` and, for changes, `groups:write` |
| Read or update provider metadata | Also `providers:read` and, for changes, `providers:write` |

For a new namespace, supply a real target-local owning group GUID with `--owner-group` on both plan and apply. Verify that group separately. The group is recorded in the plan and omitted from export. A machine token alone cannot supply the delegated registry actor. For unattended deployments, arrange for an authorized human to provision namespaces first, then replan and grant the deployment identity only the remaining rights.

## Review and apply

Replace the example issuer and group with the disposable target's values. Use a fresh plan filename each time. The CLI refuses to overwrite a file.

```sh
ois config export --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN > before.json
ois config diff contracts/configuration/examples/identity.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN
ois config plan contracts/configuration/examples/identity.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN --owner-group 11111111-1111-1111-1111-111111111111 --out review.json
```

Check the export exit status before using the file. Export writes canonical JSON to standard output. Exclusion notices go to standard error. A denied or inconsistent page fails the command. Validate the export before committing. For a second installation, compare its export with the first using a file comparison. Generated installation IDs and credentials are excluded.

Review `review.json` in a trusted workspace. Check the target, owner, actions, before and after values, additions and removals. Store the reviewed file and manifest in protected CI storage. The plan binds normalized content, the issuer, observed identities and revisions. It is not a signature. Protect the review process against simultaneous replacement of the plan and manifest.

```sh
ois config apply contracts/configuration/examples/identity.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN --owner-group 11111111-1111-1111-1111-111111111111 --plan review.json
ois config plan contracts/configuration/examples/identity.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN --out repeat.json
ois config apply contracts/configuration/examples/identity.yaml --issuer https://issuer.example.test/ --token-env OIS_ADMIN_TOKEN --plan repeat.json
```

The first apply creates seven objects or associations on a clean installation. The next plan reports unchanged entries and the next apply skips every write. Apply always rereads live state and recomputes the plan. A changed issuer, edited plan, stale revision, replaced object or changed manifest requires a new review. Add `--confirm-reductions` only after explicitly reviewing reduced access, disabled resources or grant revocations.

For each business role permission change, inspect the observed delegated client ceilings and the estimated number of principals affected. These are individual previews against the current installation. Counts can overlap. A retained count shows how many people keep the permission through another path. Missing evidence is reported as unknown or JSON null. Inspect protected or excluded clients separately. A display-only edit has no permission delta.

## Drift and recovery

Exit code **0** means success, **1** means an error and **2** means managed drift from `diff` or failed assertions from `test`. Use `--json` for machine-readable output. Review unmanaged entries separately. A plan with conflicts or protected actions is reviewable but cannot execute.

- If a read fails, check all three read permissions and the issuer. Never infer absence from an incomplete export.
- For a revision conflict, export again, reconcile the source and create a fresh plan. Never force a stale write.
- Profile or audience changes require a separate migration. Review permission changes and assignment impact in the registry. Remove references to a namespace before detaching it from a resource.
- Protected actions stop the entire plan before mutation. Complete any privileged approval separately through the existing administrative workflow with human authentication no older than five minutes. The CLI never supplies approval evidence or refreshes it for an operator.
- Apply stops at the first failure. Check the reported HTTP status and correlation ID. Earlier successful operations remain committed. An unknown outcome means a response was lost or unreadable. Check live state and audit records before replanning. Resolve the cause and apply only a newly reviewed plan. Unchanged entries are skipped.

For an apply that reaches execution, `--json` emits `openidentitystack.io/deployment/v1` with one result per stable key. The statuses are `completed` (console `applied`), `skipped`, `failed`, `unknown` and `unattempted` (console `pending`). HTTP statuses and safe correlation identifiers are included when available. Preflight errors exit before execution.

After an interruption, save the report. Compare `export` and `diff` with the same target and resolved input, including any overlay. Correlate unknown outcomes with the audit trail before retrying. Address conflicts, produce a new plan under a fresh filename and check that previously completed entries are skipped. Apply that reviewed plan and verify that `diff` exits with 0.

The [example workflow](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/.github/workflows/identity-configuration.yml) installs the package on Windows and Linux and validates the environment overlays and metadata sample. Its integration job exercises the same command handler against two disposable issuers. It checks matching exports, denial audit, concurrent edits, partial failure and recovery. No production issuer, publishing credential or deployment token is configured.
