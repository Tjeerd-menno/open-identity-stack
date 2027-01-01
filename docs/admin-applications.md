# Admin applications

Administrators manage OAuth/OIDC software registrations as **Applications**.

## Terminology

| Term | Meaning |
|------|---------|
| Application | An administrator-managed software registration that can sign users in or request tokens. |
| Machine-to-machine application | An Application that uses the `client_credentials` grant for non-interactive workloads. |
| Client ID | The OAuth `client_id` protocol identifier for an Application. Keep it stable for integrations. |
| Service Account | Removed product wording. Existing service-account data migrates to machine-to-machine Applications where supported. |

Use "Application" in user-facing instructions. Use `client_id` only when describing OAuth protocol fields, token requests, or integration payloads.

## Application profile choices

The Applications create form is policy-driven. The API is authoritative, and Management Web uses `/api/admin/applications/policies/profiles` to show only sensible choices for each application profile.

| Application profile | Fixed client profile | Default grants | Administrator experience |
|------|---------|---------|---------|
| Web | Confidential | `authorization_code` | Redirect URIs, post-logout redirect URIs, PKCE, consent, and optional refresh tokens stay visible. Credentials are managed after creation. |
| Single Page | Public | `authorization_code` | PKCE is always on. Shared-secret and certificate management stays hidden. Redirect and browser-origin guidance stays visible. |
| Native | Public | `authorization_code` | PKCE is always on. Shared-secret and certificate management stays hidden. The form highlights claimed HTTPS, private-scheme, and loopback redirect guidance. |
| Machine-to-machine | Confidential | `client_credentials` | Redirects, post-logout redirects, PKCE, and consent stay hidden. The form railroads to non-interactive token use and points administrators to credentials management. |
| Device | Public | `urn:ietf:params:oauth:grant-type:device_code` | Reserved. The type is shown as unavailable until the device authorization flow is implemented and tested. |

Advanced protocol capabilities such as `private_key_jwt`, mTLS, JWKS, DPoP, and token lifetime overrides remain metadata-only in this release. Do not document them as working administrator options yet.

## Common administrator flows

### Resource access

The **Resource access** tab separates three identities: the OAuth client (`client_id`), the protected API (an immutable HTTPS or URN audience and resource scope), and registered permission namespaces. Namespaces are mapped explicitly; a client identifier never determines the namespace of permissions in its token.

Create the permission namespace in the permission registry, then add a protected resource and select its namespaces. Add the resource scope to each client’s OAuth scopes and configure that client’s **delegated permission ceiling** and **application permissions** separately. Each field accepts concrete registered permissions or terminal resource wildcards such as `orders:invoice:*`. Empty lists grant no permissions. A missing resource grant rejects resource access entirely.

Delegated access tokens contain the user’s current effective permissions intersected with the client ceiling and requested resource namespaces. Machine tokens contain only explicit application permissions. Neither role names nor the generic `api` scope confer access. Role names may be included in an ID token requested with `roles`; they are not emitted as access-token authority.

Clients request the configured resource scope. An optional RFC 8707 `resource` parameter must exactly match the audiences implied by all requested resource scopes. Unknown, disabled, inconsistent, or mixed administrative/business resources are rejected. Code redemption and refresh recompute current permissions and cap them by the original token permissions and audiences. Introspection also uses current mappings/grants, requires a resource grant for the caller, and never widens the token’s original authority.

Audience and resource scope are immutable; create a new resource to change them. Edits require `applications:write`, include the observed `expectedRevision`, and produce resource/grant audit records. Stale writes return HTTP 409 and must be reloaded. The reserved Admin resource (`urn:openidentitystack:admin-api`, scope `ois.admin`, namespace `openidentitystack`) is read-only here and requires the dedicated administrative approval workflow.

The resource API contract is recorded in `contracts/openapi/identity-resource-access.yaml`. See [the migration procedure](applications-migration.md#resource-access-boundary-migration) before deploying this breaking change.

1. Create an Application with the appropriate application profile.
2. Accept the fixed client profile and default grants applied by the selected type.
3. Configure only the options the form keeps visible for that type, such as redirects, scopes, PKCE, consent, or optional refresh tokens.
4. Add credentials only for confidential Applications.
5. Copy client secrets once when they are displayed.
6. Disable or delete Applications that are no longer used.

### Effective access

Use **Applications → an application → Effective access** to find who could receive one permission in a new token. To start from a resource, select it under **Resource access** and choose **View effective access across applications**. Both views require all five permissions `applications:read`, `users:read`, `roles:read`, `groups:read` and `application-permissions:read`. The existing Admin API authorization rules apply on every request.

1. Select the protected resource. Choose the current application or all applications. Enter a concrete registered permission such as `orders:invoice:read` and choose **Find access**. Wildcards in assignments and client grants are expanded against active permissions.
2. Filter by user or machine, assignment source and expiry. Each result represents one principal through one application. A user needs an active role path and an authorization code client whose delegated ceiling includes the permission. Machine results require a client credentials grant with explicit application permissions. Both flows require an active application, the resource scope and an enabled resource.
3. Choose **View paths** to inspect all contributing assignments, including alternatives outside the source and expiry filters. A temporary direct role can expire while a group still grants the same permission. A directory group ID and source distinguish contributions from different directories.
4. Choose **Preview removal** to recheck the result and see which paths would remain for this permission. Removing one membership in the preview excludes every role mapping from that membership. The preview changes nothing. Manage direct roles, manual memberships and application grants locally. Change synchronized membership at its named source.
5. **Export CSV** checks the selection again and downloads all matching pages, with one row per contributing path. The file includes evaluation time, stable identifiers, source and expiry. Several rows can describe one principal. Treat the file as sensitive identity data and limit distribution. Spreadsheet formula prefixes are escaped. The server audits exports and authorization denials.

The evaluation does not issue a token, check credentials or sign-in, establish consent, inspect existing tokens or account for rules enforced by the destination API. If there is no active grant, check application status, scope and resource grants. An empty result with a valid grant means no principal matched the permission and filters. Refresh after changing a role, grant or directory mapping.

![Synthetic Admin API inventory showing two users eligible for users:read through the management client](security/images/identity-boundaries/effective-access.png)

#### Inventory API

Use `GET /api/admin/applications/resources/{resourceId}/effective-access?permission=orders:invoice:read`. Add `applicationId` to restrict the result to one registration. Optional filters are `principalType` (user or machine), `source` (direct, manual, scim, oidc or application) and `expiry` (temporary or permanent). The first page is 1 and the default page size is 25, with a maximum of 100. Include the first response's `revision` on later pages.

For a complete JSON report, send `POST` to the same path with `/export` appended before the query string. Supply the original filters and `revision`. Management Web converts this response to CSV. A changed selection returns HTTP 409. Discard partial results, repeat the first query and review the new selection before retrying. On HTTP 403, check all five read permissions. An unsuccessful read must never be treated as evidence of absent access.

These endpoints are additive in 1.2. Deploy the API before Management Web. No migration or additional settings are required. See the [resource access contract](https://github.com/Tjeerd-menno/open-identity-stack/blob/main/contracts/openapi/identity-resource-access.yaml).

### Access Explorer

Open **Applications → an application → Access Explorer**. Search for a user, select the account and choose a protected resource. The tab and API require all five read permissions `applications:read`, `users:read`, `roles:read`, `groups:read` and `application-permissions:read`.

The explorer evaluates a new authorization code flow for the selected resource alone. It uses the token permission service without issuing a token or changing grants. If the request is blocked, review the first reported reason. Otherwise, filter by permission key to compare matching active roles with the application's delegated ceiling. A permission requires both. Machine permissions never count toward this decision.

Choose **View paths** under a matching role to see how the user gets that permission. A direct assignment goes from the user to the role. An inherited assignment passes through the group that maps to the role. If several groups grant the same role, each path appears separately. Paths remain visible when the application ceiling excludes the permission. A row with no matching active role has no assignment path.

Only active catalog entries for the resource appear. For a missing key, check its namespace and registration. Use **Check again** after a configuration change. Results do not establish that sign-in or consent will succeed, describe an existing token, or predict additional rules enforced by the target API.

#### What-if analysis

Select **What-if analysis** to preview one direct role assignment or group membership change. Choose add or remove, then search for the role or group and select it. The preview recalculates permissions for the same user, application and resource. It never saves an assignment or issues a token.

**Current** and **Proposed** show what the user's active roles grant. **Delegated token** shows how the application ceiling affects the result. For example, adding Finance may grant both read and write while the application permits only read. Select **Show unchanged** to see permissions retained through other paths. Removing a direct assignment leaves group mappings intact. Removing a membership leaves other memberships and direct roles intact.

Close the preview to discard it. Each preview starts from current assignments. It does not check whether a real change would be approved or permitted.

## Machine-to-machine applications

Machine-to-machine Applications replace Service Accounts. They are confidential Applications with the `client_credentials` grant and no redirect URIs. Manage their client secrets and certificates from the Application detail credentials area.

## Public application credentials

Single Page and Native Applications are public clients. Management Web hides shared-secret and certificate actions for those profiles, and the API rejects credential combinations that require confidential client behavior.

## Screenshot checklist

Capture updated Management Web screenshots whenever the Applications UI changes:

- Applications list with type/status filters visible
- Create Application form for web and machine-to-machine profiles
- Application detail overview tab
- Credentials tab with secret and certificate actions
- One-time secret display after adding or rotating a secret
- 404 page for removed legacy `/clients` and `/service-accounts` routes, if documenting breaking changes

Do not include real secrets, production client IDs, or customer data in screenshots.
