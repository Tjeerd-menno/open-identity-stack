# Runtime settings

These settings matter most when moving from local experiments to a durable deployment.

## Database

`ConnectionStrings__openidentitystack`

Provides the PostgreSQL connection string used by the API and database migrator.

## Forwarded headers

`ForwardedHeaders__Enabled`

Enables forwarded header handling when the API is behind a reverse proxy or ingress.

`ForwardedHeaders__KnownProxies__*`

Use these values to trust specific proxy IPs.

`ForwardedHeaders__KnownNetworks__*`

Use these values to trust specific proxy networks in CIDR format.

## Browser origins

`AllowedCorsOrigins`

Comma-separated list of allowed browser origins for the management web in production. In local development and testing, the API allows dynamic origins for Aspire and test-hosted flows.

## Temporary access

`AccessRequests:RoleDescriptions:<role GUID>`

Set this optional API setting to a short explanation of what the role allows. Anyone eligible to request the role can read this text. Use the role ID in hyphenated GUID format. For example, set `AccessRequests__RoleDescriptions__01791c86-1ff3-4099-9abc-369387163136` to `Review incident reports and coordinate the on-call response.`

When no explanation is configured, the form directs the requester to their administrator. Internal role descriptions stay private. This setting does not affect eligibility or permissions.

## Health notifications

Health mail is opt-in. Use the existing email settings to configure an enabled TLS relay, a sender, approved administrator addresses and the HTTPS review URL. Its origin supplies the Identity Health Center link. Use a disposable mailbox to verify delivery before selecting recipients in **Identity Health Center → Notification preferences**.

The notification endpoint `/api/admin/identity-health/alerts/notifications` accepts a revision, categories, severities, selected administrator addresses and a recovery flag. Start from the GET response, review changes and use the normal privileged approval flow for PUT. A conflicting revision requires a reload. Empty recipient, category or severity selections disable new warnings. Notices contain the signal category, transition and occurrence reference. Sign in to inspect protected details. See [Persistent health alerts](../operations/health-and-observability.md#persistent-health-alerts) for thresholds and recovery.

## Certificates and keys

The API and migrator consume certificate and private key file paths for:

- OpenIddict signing
- OpenIddict encryption

For Kubernetes deployments, a common convention is to project PEM material into `/var/run/openiddict-certs`.

## Local composition toggles

`OPENIDENTITYSTACK_DISABLE_DATA_VOLUME`

Disables the persistent PostgreSQL volume in the Aspire local composition.

`OPENIDENTITYSTACK_ENABLE_MANAGEMENTWEB`

Lets you skip the management web app in local composition when you only want the backend runtime.
