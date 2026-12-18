# Features overview

OpenIdentityStack gives platform teams a self-hosted identity service with administrator tooling and application-facing standards support.

## Identity and login

- OpenID Connect and OAuth 2.0 authority built on OpenIddict
- authorization code with PKCE for interactive applications
- client credentials for service-to-service workloads
- refresh token support for longer-lived signed-in sessions
- local user accounts and external identity provider federation
- [Passkey enrollment and sign-in](../security/passkeys.md) for eligible local accounts
- [OIDC Playground](../integrations/playground.md) for interactive authorization code testing

## Administration

- user lifecycle management
- role-based access control
- just-in-time role grants with expiry, administrator approval and an audited reason
- self-service temporary role requests with a private status history and administrator review queue
- email delivery settings, reviewer recipient management and test emails for access requests
- editable new request, approval and denial emails with sample previews and draft test sends
- per-template version history with side-by-side comparisons and audited restores
- email delivery history with status filters, sanitized errors and administrator-approved retries
- group membership and delegated permission boundaries
- client registration and redirect URI management
- service account creation, secret rotation, and certificate association
- session visibility and revocation

## Operations

- Identity Health Center for readiness, certificate and credential expiry, sign-in configuration and permission diagnostics
- separate database migrator for schema and seed work
- container images for API, management web, and migrator
- Kubernetes deployment manifests with CNPG and cert-manager examples
- Windows service packaging for API-hosted environments
- readiness and liveness endpoints for operational checks

## Security posture

- signing and encryption certificate support for production tokens
- database-backed data-protection keys
- forwarded header validation support
- rate limiting on login and token endpoints
- environment-specific CORS behavior for management web access

## Product boundaries

OpenIdentityStack is meant to be the identity system of record and token issuer for your applications. It does not replace application-specific authorization rules, edge routing, or API gateway policy.
