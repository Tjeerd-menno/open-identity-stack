# Identity configuration as code

Use `ois` to validate portable identity configuration in a pull request, compare a target with that configuration, and apply a reviewed plan. Only `apply` changes the installation. The v1 tool uses the 1.x Admin API and its existing audit, authorization and concurrency checks. It requires no database migration or server setting changes.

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

Omitting a top-level collection or setting it to `[]` leaves those objects unmanaged. Each entry must declare its required sets, even when empty. Include referenced objects in the same document. For a managed grant, an empty permission list clears that ceiling. To revoke the association itself, set `revoke: true` with both permission lists empty. Omitting an association leaves it alone. The CLI never deletes a role, application, namespace or resource.

V1 supports Web, SinglePage, Native and MachineToMachine profiles with HTTPS or loopback HTTP callbacks without credentials, queries or fragments. Use protocol scopes and declared resource scopes. Administrative access, wildcard grants, migration profiles, users, memberships, owners, credentials, operational state and approval evidence are outside this format. Keep all labels and URIs free of sensitive information. Provision worker credentials through the separate credential workflow after deployment.

## Authorize a deployment

Select a trusted HTTPS issuer and have a secret manager inject a short-lived access token into a named environment variable such as `OIS_ADMIN_TOKEN`. Pass the variable **name** to `--token-env`. Never place a token in a command, file, log or plan. The tool does not follow redirects or sign in. The token must target the Admin API with the `ois.admin` scope and the appropriate grant ceiling.

| Operation | Required authority |
| --- | --- |
| Validate | None |
| Export, diff, plan and apply preflight | `applications:read`, `application-permissions:read`, `roles:read` |
| Create a namespace | Also `application-permissions:write` and an authorized delegated registry actor |
| Create a role | Also `roles:write` |
| Create an application or change a business resource or grant | Also `applications:write` |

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

## Drift and recovery

Exit code **0** means success, **1** means failure and **2** means managed drift from `diff`. Use `--json` for machine-readable output. Review unmanaged entries separately. A plan with conflicts or protected actions is reviewable but cannot execute.

- If a read fails, check all three read permissions and the issuer. Never infer absence from an incomplete export.
- For a revision conflict, export again, reconcile the source and create a fresh plan. Never force a stale write.
- Changes to existing applications and roles lack a conditional write in 1.x. Make reviewed changes in administration and replan. Profile or audience changes require a separate migration. Review permission changes and assignment impact in the registry. Remove references to a namespace before detaching it from a resource.
- Protected actions stop the entire plan before mutation. Complete any privileged approval separately through the existing administrative workflow with human authentication no older than five minutes. The CLI never supplies approval evidence or refreshes it for an operator.
- Apply stops at the first failure. Check the reported HTTP status and correlation ID. Earlier successful operations remain committed. An unknown outcome means a response was lost or unreadable. Check live state and audit records before replanning. Resolve the cause and apply only a newly reviewed plan. Unchanged entries are skipped.

The [example workflow](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/.github/workflows/identity-configuration.yml) installs the local package on Windows and Linux and checks offline success, rejection and redaction. Its integration job runs the same command handler against two in-process issuers with independent disposable SQLite databases. It checks matching exports, durable denial audit, partial failure and recovery, a no-op repeat, and a deliberate worker permission change that must produce exit 2 before reconciliation. No production issuer, publishing credential or deployment token is configured.
