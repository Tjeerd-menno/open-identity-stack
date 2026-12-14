# OpenIdentityStack

- Build: `dotnet restore OpenIdentityStack.slnx` then `dotnet build OpenIdentityStack.slnx --no-restore`
- Tests: scope to one project/module (do not run `dotnet test` over the whole solution at once).
- Frontend (in `src/OpenIdentityStack.ManagementWeb`): `npm ci --ignore-scripts`, then `npm run type-check && npm run lint && npm test`
- Migrations: `cd src/OpenIdentityStack.Infrastructure; dotnet ef migrations add <Name> --startup-project ../OpenIdentityStack.Api`
- Judgment rules: (1) 5-minute fresh human authentication window for privileged admin approvals; (2) multi-permission UI screens stay explicitly gated; (3) denied security attempts commit their audit even when the mutation rolls back (application permissions: enforced by `ApplicationPermissionTransactions` and `ApplicationPermissionAuditTests`).
