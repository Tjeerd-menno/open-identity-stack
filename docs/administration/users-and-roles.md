# Users and roles

OpenIdentityStack separates identity records from administrative permissions so teams can manage user lifecycle and platform access cleanly.

## Common tasks

- create or disable a user
- reset a password
- assign roles
- review effective permissions

## Role design guidance

Start with a small set of platform roles such as:

- full platform administrator
- user administrator
- client administrator
- service account administrator
- read-only auditor

Keep day-to-day operator roles narrower than `super-admin`.

## Role management permissions

- `roles:read` opens the role list and details in Management Web.
- `roles:write` allows creating and editing roles, not deleting them.
- `roles:delete` allows deleting a custom role by ID. To delete from Management Web, also grant `roles:read`.

Both `roles:*` and `*` include these permissions. System roles cannot be deleted.

## Permissions you can model

The product currently defines permission families for:

- users
- roles
- groups
- service accounts
- service permissions
- sessions
- providers
- clients
- audit logs
- system settings and metrics

Document which roles your organization uses for each operational duty before broadening access.
