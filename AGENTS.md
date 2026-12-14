# OpenIdentityStack

Follow the user’s current request over skill defaults. Preserve safety, permission limits and project requirements.

Merge a pull request, enable auto-merge or enter a merge queue only with the user’s explicit permission for that PR and action. Opening a PR or passing checks grants no merge permission.

## Verification

Choose checks for the affected areas and report what ran, what passed and what remains unverified.

- For a solution build, run `dotnet restore OpenIdentityStack.slnx` before `dotnet build OpenIdentityStack.slnx --no-restore`.
- Run .NET tests one project or module at a time. Do not run `dotnet test` over the whole solution.
- For frontend validation in `src/OpenIdentityStack.ManagementWeb`, use `npm ci --ignore-scripts` for a clean install, then `npm run type-check && npm run lint && npm test`.
- When a migration is needed, run `dotnet ef migrations add <Name> --startup-project ../OpenIdentityStack.Api` from `src/OpenIdentityStack.Infrastructure`.

## Security requirements

- Privileged admin approvals require fresh human authentication within five minutes.
- Keep explicit permission gates on screens that involve multiple permissions.
- Commit the audit of a denied security attempt even when its mutation rolls back. For application permissions, see `ApplicationPermissionTransactions` and `ApplicationPermissionAuditTests`.
