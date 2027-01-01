# Health and observability

OpenIdentityStack exposes simple operational signals that should be wired into your platform checks.

## Identity Health Center

Open **Identity Health Center** in the management console with `system:metrics`. The console refreshes `GET /api/admin/identity-health` every minute. Use **Refresh** after a configuration change. If a refresh fails, check the timestamp before relying on the previous report.

Review critical findings first. The report covers service readiness, HTTPS issuer configuration, token signing and encryption certificates, default sign-in provider availability, application credential expiry and role permission catalog issues. The rotation warning window is 30 days. Links to the relevant administration pages require their own read permissions.

The temporary role count includes unexpired direct grants. Apply the `AddTemporaryRoleExpiry` migration before deploying the updated API. Retire older API instances before enabling temporary grants because those versions ignore expiry. A downgrade deletes all temporary assignments before dropping the expiry column.

## Persistent health alerts

Back up the database, run the migrator through `20270101125925_AddHealthFindings` and upgrade every API and mail worker before enabling notifications. Older workers cannot interpret health delivery records. New installations and upgrades start with no health subscriptions. Before rolling back, pause delivery, drain outstanding notices and export the history. Removing the migration discards finding history and routing preferences.

The API evaluates signals at startup and every five minutes. Browser refresh only reads results. Each category is collected under a PostgreSQL transaction lock. A category and target identify one open finding. Its occurrence ID and first observation survive restarts. Acknowledgement records the operator and time without changing health. A new threshold can require attention again. A successful evaluation that no longer finds the problem closes the occurrence. A recurrence gets a new ID. Failed collection preserves the previous observation and marks the check unknown. If the database itself is unavailable, check the last successful timestamp after reconnecting.

Use the status and severity filters in **Health alerts**. The report at `GET /api/admin/identity-health/alerts` requires `system:metrics`. Credential, provider, registry, directory and review details also require the corresponding read permissions. Review findings require coordinator access. Use `system:settings` with a human session to acknowledge visible findings and configure mail. A metrics-only session cannot change alerts or see delivery history.

| Signal | Trigger and operator action |
| --- | --- |
| Issuer | Check HTTPS configuration and each signing or encryption certificate. Install a replacement before expiry and retire obsolete certificates. Missing or currently invalid keys require immediate attention. |
| Credentials | Active clients with unrevoked secrets or certificates enter the 30, 14, 7 day and expired thresholds at the exact UTC boundary. The first observation reports only the most urgent threshold. Seven days and expiry are critical. Rotate, test the replacement and revoke the old credential. Each credential has its own occurrence. |
| Owners | Active application permission registries need an active owner who can sign in without a pending password change, or a group with such a direct member. Transfer ownership or restore membership. |
| Directory | Set `Provisioning__Sources__0__ExpectedIntervalMinutes` to a positive number up to 525600 for a scheduled source. Missing successful provisioning activity in that window triggers a warning. A source with no successes is overdue on the first check. Leave the interval unset for idle, login-driven sources. Check source history and verify the next successful sync. |
| Providers | A missing or disabled default upstream provider is critical. Restore it or select another sign-in method. No synthetic sign-in is performed. |
| Access reviews | Open reviews at or past their deadline remain visible until closed or cancelled. Reviewer reminders continue independently. |
| Mail | Three failed attempts on one outstanding delivery trigger a critical console finding. Repair the relay, retry the same delivery and verify its status. The finding clears when no outstanding delivery meets the threshold. This check never sends mail. |
| Readiness and permissions | Check failed dependencies and reconcile role grants against the active permission catalog. |

### Configure notices and verify recovery

1. Configure the [mail relay and administrator addresses](../configuration/runtime-settings.md#health-notifications). Open **Identity Health Center → Notification preferences**. Select categories, severities and recipients. Enable recovery notices if needed. Saving requires approval with human authentication within five minutes.
2. In a disposable installation, create an application credential expiring in twelve days. After evaluation, open its warning, check the delivery outcome and acknowledge it. Acknowledging a warning suppresses a pending notice for that threshold. The next escalation remains eligible.
3. Use the credential link to rotate it. Retire the original, then choose **Resolved** after the next evaluation. Verify the original ID, the acknowledgement timestamp and the recovery delivery. Recovery goes only to subscribed recipients who received a notice for that occurrence.
4. If the relay is down, use **Settings → Email → Delivery history**. Check membership in both recipient lists before retrying. Removed recipients and superseded notices are skipped at dispatch. Recovery and retries use the existing mail queue. The confirmation shown after a successful relay handoff does not guarantee inbox delivery.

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
