# Directory provisioning

Use one dedicated client for each inbound SCIM 2.0 directory. A second, independently named source can synchronize groups from a validated OIDC ID token. Neither source can remove manual memberships. A directory can deactivate only accounts it created.

## Deploy and configure

1. Back up the database and run the [database migrator](../operations/database-operations.md) through `20261228194704_AddDirectoryProvisioning` before updating the API. Existing users start with both directory flags clear. Existing group memberships remain manual. The migration adds source records, contributions and history. It does not import users or enable synchronization.
2. Configure the canonical HTTPS `OpenIddict:Issuer`. Register the application permission namespace `scim` with four keys, `users:read`, `users:write`, `groups:read` and `groups:write`. Configure a protected resource with scope `ois.scim`, audience `urn:ois:scim` and namespace `scim`. Ensure the OAuth scope is registered.
3. Create a confidential [machine-to-machine client](../integrations/machine-to-machine.md) with only the client credentials grant and the SCIM scope. Give it only the application permissions it needs on this resource. A full synchronization client needs all four keys prefixed by `scim:`. Keep the Admin API grant off this client. Copy the application registration GUID for configuration. The OAuth client ID is a separate value.
4. Configure the API, using your own IDs. The first entry enables SCIM. Its optional provider and issuer enable trusted pre-provisioning. The second entry enables OIDC group reconciliation. Either entry can operate alone. Omitting `Provisioning:Sources` disables inbound provisioning.

```json
{
  "Provisioning": {
    "Sources": [
      {
        "Id": "staff-scim",
        "ApplicationId": "b7d584b3-706b-45ed-8802-06c8b716536a",
        "ProviderId": "3150bf2d-d37b-4828-afdb-14d0bf89844a",
        "Issuer": "https://issuer.example.test"
      },
      {
        "Id": "staff-login",
        "ProviderId": "3150bf2d-d37b-4828-afdb-14d0bf89844a",
        "Issuer": "https://issuer.example.test",
        "GroupClaim": "groups"
      }
    ]
  }
}
```

Source IDs are permanent trust boundaries. Use a unique identifier of up to 64 ASCII letters, digits, hyphens or underscores. Do not reuse a source ID for another tenant or reassign a client across directories. Keep the same configuration on every replica. Disable a compromised client immediately. Its next SCIM request is denied even with an unexpired token. Disabling a client stops ingestion and retains existing assignments. Withdraw mappings explicitly before retiring a source.

**Trusted identity correlation** requires an active provider and a trusted directory able to supply the exact validated OIDC `sub` as the SCIM user's immutable `externalId`. The link is established only on account creation. Compare the issuer exactly. Do not assume an Entra object ID equals the application's OIDC subject. If you cannot establish that equivalence, omit both provider settings from the SCIM source. A pre-provisioned passwordless account then has no automatic sign-in link. A matching email always results in an ownership conflict with an existing account. Resolve the ownership evidence outside the synchronization workflow. Ordinary delete and unlink operations cannot erase retained directory identities. Administrative password resets cannot add an independent local credential to a directory-managed account.

## Connect a test directory

Request a token from `POST /connect/token` using the dedicated client's credentials, `grant_type=client_credentials` and `scope=ois.scim`. Use the returned bearer access token on every SCIM request. Changing the resource grant requires a new token. Keep secrets out of logs, shell history and issue reports.

For a Microsoft Entra enterprise application, configure automatic provisioning against `https://identity.example.test/scim/v2`. For a supervised test, supply the issued access token in **Secret Token**, test the connection and restrict the scope to synthetic assigned users and groups. Map only the fields listed below. Use stable, unique external IDs and a unique user name. Scope matching to `userName` for users and a unique display name or external ID for groups. Leave group memberships as direct users. Check the [Microsoft Entra SCIM tutorial](https://learn.microsoft.com/en-us/entra/identity/app-provisioning/use-scim-to-provision-users-and-groups) for connector setup.

The token expires at the advertised lifetime. A static token field does not renew local client credentials. Arrange secure token renewal before unattended synchronization. This profile accepts locally issued tokens only. It has no token endpoint for permanent test secrets and no support for Microsoft-issued bearer tokens. Live Entra interoperability has not been verified.

## Supported profile

Requests with bodies accept JSON and `application/scim+json`. Responses with bodies use `application/scim+json`. Every response includes `X-Correlation-ID`. Include the relevant core schema or the PatchOp message schema in writes.

| Path under `/scim/v2` | Behavior |
| --- | --- |
| `/ServiceProviderConfig`, `/Schemas`, `/ResourceTypes` | Authenticated GET discovery. Bulk, sort, ETags and password writes are unsupported. |
| `/Users`, `/Users/{id}` | POST, list, GET, PUT, PATCH and soft DELETE. The source owns `externalId`, `userName`, `active`, display name, given and family names and one work email. A missing email defaults to the user name, which must then be an email address. |
| `/Groups`, `/Groups/{id}` | POST, list, GET, PUT, PATCH and DELETE. Required immutable `externalId` and mutable `displayName`. Members use same-source user IDs. GET accepts `excludedAttributes=members`. |
| List filters | One quoted `eq` predicate up to 512 characters. Both types support `externalId`. Users also support `userName` and `emails.value`. Groups support `displayName`. Stable ordering by ID, one-based `startIndex`, `count` between 0 and 100 with larger counts capped. |

A POST returns 201 with a stable server ID and Location. On 409, look up the external ID and verify ownership before updating. Do not retry a create indefinitely. PUT replaces source profile fields or the whole group member set. A user PUT that omits `active` keeps the source state. PATCH processes at most 100 operations atomically. Individual values are limited to 256 characters and requests to 1 MiB. Users accept `name.givenName`, `name.familyName`, `emails[type eq "work"].value` and boolean or string active values. Groups accept add, replace or remove on `members`, including `members[value eq "user-guid"]` for removal. Nested groups and unknown member IDs reject the request.

Example user creation followed by group membership addition, sent as separate requests to `POST /Users` and `PATCH /Groups/{id}`. Substitute the returned user ID in the second request.

```json
{
  "schemas": ["urn:ietf:params:scim:schemas:core:2.0:User"],
  "externalId": "synthetic-operator",
  "userName": "alex@example.test",
  "displayName": "Alex",
  "active": true
}
```

```json
{
  "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"],
  "Operations": [
    { "op": "Add", "path": "members", "value": [{ "value": "71e8137d-5e53-4af6-b7b3-0c1df18534cb" }] }
  ]
}
```

## Map and reconcile access

Open **Provisioning** in Management Web. Read access requires all of `users:read`, `groups:read`, `roles:read`, `audit-logs:read` and `application-permissions:read`. Applying additionally requires `groups:write`, `groups:manage-members`, `roles:assign`, unrestricted administrative authority and an acknowledged human authentication no more than five minutes old.

1. Select the source, external identifier and existing local group. Review the immutable identifier even when display names coincide.
2. Choose **Preview impact**. Review contributions and added, removed and retained permissions per user. The preview expands wildcards against the active permission catalog and accounts for access retained through other roles. Changes to group roles or their permissions suspend inherited access until a new approval matches them. Resolve inactive, missing, wildcard or claim mappings first. Groups that own or maintain registered applications cannot be synchronized. Assigning either responsibility to an already mapped group suspends directory access through it. Manual memberships remain effective. Unmapped groups have no effect.
3. Choose **Approve and apply**. Stale input returns 409. Refresh the preview before retrying. To repair missing contributions, preview and apply the existing target. To withdraw a mapping, clear the target and review the removal. Each operation changes only the selected directory group's contributions.
4. For automation of the review, GET `/api/admin/provisioning`. Use the returned directory group ID in `POST /api/admin/provisioning/{id}/preview` with `{"localGroupId":"<guid>"}` or null. Repeat against `/apply` including the returned `revision` and the standard human approval header `X-OIS-Administrative-Approval: acknowledge`.

OIDC uses the configured claim in the validated ID token before session creation. An initial complete snapshot records the external IDs for subsequent mapping. Unknown groups grant nothing. An explicit empty array withdraws only this provider's contributions. Removing a user-confirmed connection also withdraws that provider's observed memberships and access in the same transaction. Missing, malformed, overage or oversized arrays (more than 200 entries) block sign-in and preserve the previous snapshot. Check issuer, subject, claim configuration and provider group limits. An upstream change takes effect on the next successful sign-in with a complete snapshot. Mixed deployments use independent source IDs and the union of approved contributions. A directory disable or local suspension always blocks authentication.

## Diagnose and recover

Use **Synchronization history** or `GET /api/admin/provisioning/history?source=staff-scim&correlation=<id>` to inspect the latest 100 matching events and last successful synchronization. The server stores operation, status, a controlled reason, timestamp and correlation ID. Denials before identification appear under `unknown`. Check the token on 401, client and resource grants on 403, source and retention status on 404 and the SCIM error type on 400 or 409. No raw bearer, email or request body is required for diagnosis.

Deactivation revokes active sessions and advances the account security version. Local validation rejects retained credentials at the next authoritative check. Independent JWT consumers may continue accepting previously issued tokens until expiry. See [credential termination](../security/credential-termination-implementation.md). Reactivation requires a fresh login and leaves local suspensions intact. Resolve unrestricted assignments before requesting reactivation. DELETE hides a user and removes this directory's group memberships. It retains the ID, ownership, federation link and audit evidence. Restore via PUT to the original ID with a complete profile and explicit `active`. Reprovision memberships separately. Group DELETE drops that external group and its mapping. A recreated group requires a new approval.

The 1.x Admin API gains additive provisioning routes. Existing manual membership administration continues to manage manual grants. To stop synchronization, withdraw mappings, disable the provisioning clients and remove the source settings. Keep the schema and credential epochs in place. Do not roll back to an older binary while relying on the directory hold to prevent administrative reactivation.

## Repeatable verification

Use an isolated checkout with the repository .NET SDK and disposable SQLite test fixture. From the repository root run

```powershell
dotnet restore OpenIdentityStack.slnx
dotnet build OpenIdentityStack.slnx --no-restore
dotnet tests/OpenIdentityStack.Api.Tests/bin/Debug/net11.0/OpenIdentityStack.Api.Tests.dll -class OpenIdentityStack.Api.Tests.Provisioning.ScimLifecycleTests
```

The synthetic fixture exercises discovery, lookup, create and retry, group changes, human approval, drift repair, signed test-provider login, disable and reactivation. It checks access after each source is removed, manual membership survival, and rejection of retained cookies, access and refresh tokens. It uses no live tenant. Record any future live-provider run separately with the connector configuration, synchronization timestamps, redacted correlation IDs, observed propagation and recovery results.
