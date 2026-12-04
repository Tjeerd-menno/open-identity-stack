# OpenIdentityStack Agent Instructions

Most architecture, layering, naming, package, and style rules are enforced by the compiler (`.editorconfig`, `OIS0001`), `OpenIdentityStack.Architecture.Tests`, and CI. Read the failing test or analyzer message when a check rejects a change.

## Commands

- Backend build: `dotnet restore OpenIdentityStack.slnx` then `dotnet build OpenIdentityStack.slnx --no-restore`
- Backend tests (always scope to a project/module — do not run `dotnet test` over the whole solution at once):
  - `dotnet test --project tests/OpenIdentityStack.Domain.Tests/OpenIdentityStack.Domain.Tests.csproj`
  - `dotnet test --project tests/OpenIdentityStack.Architecture.Tests/OpenIdentityStack.Architecture.Tests.csproj`
  - `dotnet test --test-modules "tests/**/bin/Debug/net11.0/*Api.Tests.dll" --max-parallel-test-modules 1 --no-build --no-restore`
- Frontend (`src/OpenIdentityStack.ManagementWeb` and `src/frontend-packages/admin-api-client`): `npm ci --ignore-scripts`, then `npm run type-check && npm run lint && npm test`
- EF Core migrations (required after entity/`DbContext` changes): `cd src/OpenIdentityStack.Infrastructure; dotnet ef migrations add <Name> --startup-project ../OpenIdentityStack.Api`
- Docs: `mkdocs build --strict`

## Irreducible Judgment Rules

- **Fresh authentication window**: Privileged human administrative approvals require actual human authentication within five minutes (ADR 0005). Do not relax this window or substitute cookie renewal/token refresh/machine credentials.
- **Multi-permission UI screens**: Generated CRUD route policies cover single-permission CRUD screens; screens combining multiple permissions stay explicitly gated.
- **Denial audit durability**: A denied security attempt must commit its audit entry even when the surrounding mutation rolls back.

## Domain Reference

- Product vocabulary and anti-patterns: `CONTEXT.md`
- Architecture decisions: `docs/adr/`
