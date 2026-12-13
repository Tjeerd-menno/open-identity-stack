# Production deployment

Use this guide for production planning and rollout. The repository provides container images for the API, management web, and database migrator.

## Deployment model

Production deployments should treat these as separate concerns:

- API runtime
- management web runtime
- database migrator job
- PostgreSQL
- signing and encryption certificate delivery
- ingress, DNS, and browser origin policy

## Rehearse a release candidate

Run **Rehearse release candidate** from GitHub Actions on a trusted workflow branch. Enter the published tag (for example `v1.0.0-rc.3`), the `sha256:` index digests from the API, DbMigrator and Management Web builds (not individual platform digests), and the 64-character hash from the Windows ZIP's `.sha256` file. The workflow checks the pins against the tagged GHCR indexes and GitHub prerelease before starting clean container, Kubernetes and Windows installs. The clean container install also tests signing and encryption key rotation.

Select `include_recovery` to test [backup and recovery](../security/backup-and-recovery.md) on two disposable hosts. The first host populates the candidate and encrypts the database backup and matching deployment material for the second host. The second restores them using the same verified image digests. It checks the issuer, signing keys, Data Protection keys, client registrations, grants, sign-in, refresh and session revocation. This is a same-version restore, not an [upgrade](../operations/upgrades.md) from a pre-1.0 release.

## Kubernetes deployment

For Kubernetes deployments, you'll need to create manifests that include:

- an `open-identity-stack` namespace
- a PostgreSQL cluster (e.g., using CNPG or another operator)
- a database migrator job
- API and management web deployments
- certificate resources for OpenIddict signing and encryption (e.g., using cert-manager)

### Required secrets

At minimum, create:

- `open-identity-stack-db-app` - PostgreSQL connection string
- `open-identity-stack-app` - Application secrets

You may also want an `open-identity-stack-admin-seed` secret for first-run admin bootstrapping.

### Example deployment flow

```text
kubectl apply -k <your-kustomize-directory>
kubectl wait --for=condition=Ready <your-postgres-resource> -n open-identity-stack --timeout=10m
kubectl wait --for=condition=complete job/open-identity-stack-db-migrator -n open-identity-stack --timeout=10m
kubectl rollout status deployment/open-identity-stack-api -n open-identity-stack --timeout=10m
kubectl rollout status deployment/open-identity-stack-managementweb -n open-identity-stack --timeout=10m
```

For a disposable Kubernetes rehearsal, the repository includes a kind cluster fixture in `scripts/rehearsal/kube-clean.sh`. Supply the published image references with their SHA-256 digests in `RC_API`, `RC_MIGRATOR` and `RC_WEB`. It creates a new cluster, runs the Production migrator, checks the API and Management Web, and exercises a certificate-backed administrator sign-in and an authorized user lookup over loopback. Use your deployment's ingress, certificate custody and external identity provider for operator sign-off.

## Container responsibilities

### API

The API deployment expects:

- `ConnectionStrings__openidentitystack`
- `AllowedCorsOrigins`
- mounted certificate and private key files for signing and encryption

### Management Web

The management web deployment reads its browser-facing configuration from the shared config map. It should point at the public authority and API paths that your users will actually reach.

### Database migrator

The migrator runs schema updates and can seed:

- management web client redirect URIs
- an initial admin account through the optional seed secret

## Production readiness checklist

Before first login, confirm:

1. certificate and key rotation ownership is defined
2. backup and restore for PostgreSQL is in place
3. admin bootstrap credentials are protected
4. browser origins are explicitly configured
5. health endpoints and logs are wired into operations tooling

## Related guides

- [Container installation notes](containers.md)
- [Configuration overview](../configuration/index.md)
- [Operations overview](../operations/index.md)
- [Hardening checklist](../security/hardening-checklist.md)


