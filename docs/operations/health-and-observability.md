# Health and observability

OpenIdentityStack exposes simple operational signals that should be wired into your platform checks.

## Identity Health Center

Open **Identity Health Center** in the management console with `system:metrics`. The console refreshes `GET /api/admin/identity-health` every minute. Use **Refresh** after a configuration change. If a refresh fails, check the timestamp before relying on the previous report.

Review critical findings first. The report covers service readiness, HTTPS issuer configuration, token signing and encryption certificates, default sign-in provider availability, application credential expiry and role permission catalog issues. The rotation warning window is 30 days. Links to the relevant administration pages require their own read permissions.

The temporary role count includes unexpired direct grants. Apply the `AddTemporaryRoleExpiry` migration before deploying the updated API. Retire older API instances before enabling temporary grants because those versions ignore expiry. A downgrade deletes all temporary assignments before dropping the expiry column.

## Health endpoints

The bundled deployment uses:

- `/health` for readiness
- `/alive` for liveness

The Kubernetes manifests point readiness and liveness probes at those endpoints for the API deployment.

## What to watch during startup

Look for:

- successful database connectivity
- completion of the database migrator
- clean API startup without certificate loading errors
- successful management web availability

## Logs that matter first

When triaging a fresh problem, start with:

- database connection failures
- OpenIddict certificate loading errors
- forwarded header validation issues
- CORS failures between the management web and API
- login and token endpoint failures

## Operational behaviors worth knowing

- the API applies rate limiting to interactive login and token endpoints
- HSTS and HTTPS redirection are enabled outside development and testing
- data-protection keys are persisted to the database

This means database health is part of both application state and crypto continuity.
