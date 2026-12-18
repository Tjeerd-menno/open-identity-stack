# Environment variables

The table below captures the most important deployment variables surfaced by the current product and deployment manifests.

| Variable | Purpose | Typical use |
| --- | --- | --- |
| `ConnectionStrings__openidentitystack` | PostgreSQL connection string | API and DbMigrator in all environments |
| `OPENIDENTITYSTACK_DISABLE_DATA_VOLUME` | Disable persistent local PostgreSQL volume | Disposable local runs |
| `OPENIDENTITYSTACK_ENABLE_MANAGEMENTWEB` | Disable management web in the local AppHost | Backend-only local runs |
| `ForwardedHeaders__Enabled` | Enable trusted proxy header processing | Reverse proxy or ingress deployments |
| `ForwardedHeaders__KnownProxies__0` | Trust a specific proxy IP | Hardened ingress setup |
| `ForwardedHeaders__KnownNetworks__0` | Trust a specific proxy CIDR | Hardened ingress setup |
| `AllowedCorsOrigins` | Comma-separated browser origins | Production management web access |
| `AccessRequestEmail__Enabled` | Initial delivery state before [console settings](../administration/users-and-roles.md#access-request-email) are saved | Defaults to `false` |
| `AccessRequestEmail__Host` | SMTP server with STARTTLS | `smtp.example.org` |
| `AccessRequestEmail__Port` | SMTP submission port | Defaults to `587` |
| `AccessRequestEmail__Username`, `AccessRequestEmail__Password` | Optional SMTP credentials, supplied together via a secret store | Omit both for relay authentication by network policy |
| `AccessRequestEmail__From` | Sender address authorized by the relay | `identity@example.org` |
| `AccessRequestEmail__Administrators__0` | First reviewer mailbox or distribution list. Add `__1`, `__2` for additional recipients | `access-reviewers@example.org` |
| `AccessRequestEmail__ReviewUrl` | Full HTTPS link to the management queue | `https://admin.example.org/access-requests` |
| `AccessRequestEmail__AccountUrl` | Full HTTPS link to the requester's history | `https://identity.example.org/Account/AccessRequests` |
| `VITE_OIDC_AUTHORITY` | Management web authority URL | Local AppHost or containerized management web |
| `OpenIddict__Issuer` | Public HTTPS issuer used for OIDC discovery and the playground | Use the externally visible URL, also reachable from the API |
| `Passkeys__Origin` | Optional HTTPS origin for WebAuthn, defaults to the issuer origin | Use the exact sign-in host and port |
| `Playground__ClientId` | Dedicated public playground client ID, defaults to `ois-playground` | Must match a registered application |
| `VITE_API_BASE_URL` | Management web API base URL | Local AppHost or containerized management web |
| `Seed__DevelopmentData` | Enables development seed behavior | Local composition |
| `Seed__AdminUser__Enabled` | Enables first-run admin seed | Production bootstrap |
| `Seed__AdminUser__Email` | Seed admin email | Production bootstrap |
| `Seed__AdminUser__Password` | Seed admin password | Production bootstrap |
| `Seed__AdminUser__DisplayName` | Seed admin display name | Production bootstrap |
| `Seed__AdminUser__ResetPasswordOnExistingUser` | Obsolete; existing accounts are preserved | Remove this setting; use authorized password recovery |
| `OpenIddict__Certificates__Signing__CertificatePath` | PEM certificate path for signing | Production token signing |
| `OpenIddict__Certificates__Signing__PrivateKeyPath` | PEM private key path for signing | Production token signing |
| `OpenIddict__Certificates__Encryption__CertificatePath` | PEM certificate path for encryption | Production token encryption |
| `OpenIddict__Certificates__Encryption__PrivateKeyPath` | PEM private key path for encryption | Production token encryption |

For Kubernetes-specific examples, use the manifests and README under `deploy/open-identity-stack`.
