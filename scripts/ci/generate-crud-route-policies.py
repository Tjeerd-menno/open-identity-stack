#!/usr/bin/env python3
"""Generate the single-permission CRUD route policy map from RequireAuthorization."""

import argparse
import re
import sys
from pathlib import Path

from permission_constants import parse_constants

REPO = Path(__file__).resolve().parents[2]
PERMISSIONS = REPO / "src/OpenIdentityStack.Application/Authorization/Permissions.cs"
OUTPUT = REPO / "src/OpenIdentityStack.ManagementWeb/src/lib/generated-crud-route-policies.ts"
MAP_CALL = re.compile(r"\bMap(?:Get|Post|Put|Delete|Patch|Group|Methods)\(")
MAP_GET = re.compile(r'\bMapGet\(\s*(string\.Empty|"/?([^"]*)")')
MAP_GROUP = re.compile(r'\bMapGroup\(\s*"/?([^"]*)"\s*\)')
AUTH = re.compile(r"RequireAuthorization\(\s*(Permissions(?:\.\w+)+)")

# Screens whose route has one permission. Combined-permission screens stay explicit.
SCREENS = [
    ("users", "src/OpenIdentityStack.Api/Users/UsersApi.cs", "api/admin/users", ""),
    ("userDetail", "src/OpenIdentityStack.Api/Users/UsersApi.cs", "api/admin/users", "{id:guid}"),
    ("groups", "src/OpenIdentityStack.Api/Groups/GroupsApi.cs", "api/admin/groups", ""),
    ("groupDetail", "src/OpenIdentityStack.Api/Groups/GroupsApi.cs", "api/admin/groups", "{id:guid}"),
    ("roles", "src/OpenIdentityStack.Api/Admin/RolesApi.cs", "api/admin/roles", ""),
    ("roleDetail", "src/OpenIdentityStack.Api/Admin/RolesApi.cs", "api/admin/roles", "{id:guid}"),
    ("applicationPermissions", "src/OpenIdentityStack.Api/Admin/ApplicationPermissionsApi.cs", "api/admin/application-permissions", "applications"),
    ("applicationPermissionDetail", "src/OpenIdentityStack.Api/Admin/ApplicationPermissionsApi.cs", "api/admin/application-permissions", "applications/{id:guid}"),
    ("applications", "src/OpenIdentityStack.Api/Applications/ApplicationsApi.cs", "api/admin/applications", ""),
    ("applicationDetail", "src/OpenIdentityStack.Api/Applications/ApplicationsApi.cs", "api/admin/applications", "{id:guid}"),
    ("sessions", "src/OpenIdentityStack.Api/Sessions/SessionsApi.cs", "api/admin/sessions", ""),
    ("sessionDetail", "src/OpenIdentityStack.Api/Sessions/SessionsApi.cs", "api/admin/sessions", "{id:guid}"),
    ("providers", "src/OpenIdentityStack.Api/Federation/ProvidersApi.cs", "api/admin/providers", ""),
    ("providerDetail", "src/OpenIdentityStack.Api/Federation/ProvidersApi.cs", "api/admin/providers", "{id:guid}"),
    ("authenticationSettings", "src/OpenIdentityStack.Api/Settings/AuthenticationSettingsApi.cs", "api/admin/authentication-settings", ""),
    ("auditEntries", "src/OpenIdentityStack.Api/Audit/AuditEntriesApi.cs", "api/admin/audit-entries", ""),
    ("emailSettings", "src/OpenIdentityStack.Api/Settings/EmailSettingsApi.cs", "api/admin/email-settings", ""),
    ("emailTemplates", "src/OpenIdentityStack.Api/Settings/EmailSettingsApi.cs", "api/admin/email-settings", "templates"),
    ("emailHistory", "src/OpenIdentityStack.Api/Settings/EmailSettingsApi.cs", "api/admin/email-settings", "deliveries"),
    # An empty group is a standalone endpoint mapped with its full route.
    ("identityHealth", "src/OpenIdentityStack.Api/Admin/IdentityHealthApi.cs", "", "api/admin/identity-health"),
]


def chain_policies(source: str, match: re.Match[str]) -> list[str]:
    next_call = MAP_CALL.search(source, match.end())
    chain_end = next_call.start() if next_call is not None else len(source)
    return AUTH.findall(source, match.start(), chain_end)


def endpoint_policy(api_file: str, group: str, template: str, exports: dict[str, str]) -> str:
    return source_policy((REPO / api_file).read_text(encoding="utf-8"), api_file, group, template, exports)


def source_policy(source: str, api_file: str, group: str, template: str, exports: dict[str, str]) -> str:
    """Return the export for GET group/template. Group and endpoint policies both apply."""
    group_policies: list[str] = []
    if group:
        group_match = next((m for m in MAP_GROUP.finditer(source) if m.group(1) == group), None)
        if group_match is None:
            raise SystemExit(f"{api_file} does not map {group}.")
        group_policies = chain_policies(source, group_match)
    operation = f"{group}/{template}".strip("/")
    found: list[str] | None = None
    for match in MAP_GET.finditer(source):
        argument = "" if match.group(1) == "string.Empty" else match.group(2)
        if argument != template:
            continue
        found = group_policies + chain_policies(source, match)
        break
    if found is None:
        raise SystemExit(f"{api_file} has no MapGet for {operation}.")
    if len(found) != 1:
        raise SystemExit(f"{api_file} GET {operation} is not a single-permission endpoint.")
    export = exports.get(found[0])
    if export is None:
        raise SystemExit(f"{found[0]} is not a Permissions.cs constant.")
    return export


def render(entries: list[tuple[str, str, str]]) -> str:
    imports = sorted({export for _, export in entries})
    lines = [
        "// Generated from endpoint RequireAuthorization for single-permission CRUD screens. Do not edit.",
        "// Screens that combine several permissions stay explicit.",
        "import {",
        *[f"  {name}," for name in imports],
        '} from "./generated-permissions";',
        "",
        "export const crudRoutePolicies = {",
        *[f"  {key}: {export}," for key, export in entries],
        "} as const;",
        "",
    ]
    return "\n".join(lines)


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="Fail when the generated map is stale.")
    args = parser.parse_args()
    exports = {key: name for key, name, _ in parse_constants(PERMISSIONS.read_text(encoding="utf-8"))}
    entries = [
        (key, endpoint_policy(api_file, group, template, exports))
        for key, api_file, group, template in SCREENS
    ]
    entries.sort(key=lambda item: item[0])
    expected = render(entries)
    if args.check:
        actual = OUTPUT.read_text(encoding="utf-8") if OUTPUT.exists() else ""
        if actual != expected:
            print(
                f"{OUTPUT.relative_to(REPO)} is stale. Run scripts/ci/generate-crud-route-policies.py.",
                file=sys.stderr,
            )
            return 1
        return 0
    OUTPUT.write_text(expected, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
