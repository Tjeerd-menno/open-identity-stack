"""Exercise the endpoint parsing in generate-crud-route-policies.py."""

import importlib.util
from pathlib import Path
import sys
import unittest
from unittest.mock import patch


SCRIPT = Path(__file__).resolve().parents[1] / "generate-crud-route-policies.py"
SPEC = importlib.util.spec_from_file_location("generate_crud_route_policies", SCRIPT)
GENERATOR = importlib.util.module_from_spec(SPEC)
with patch.object(sys, "path", [str(SCRIPT.parent), *sys.path]):
    SPEC.loader.exec_module(GENERATOR)

EXPORTS = {
    "Permissions.Users.Read": "usersRead",
    "Permissions.System.ManageSettings": "systemManageSettings",
    "Permissions.System.ViewMetrics": "systemViewMetrics",
}

ENDPOINT_POLICY = """
RouteGroupBuilder group = app.MapGroup("api/admin/users")
    .WithTags(nameof(UsersApi));
group.MapGet(string.Empty, ListAsync).RequireAuthorization(Permissions.Users.Read);
group.MapPost(string.Empty, CreateAsync).RequireAuthorization(Permissions.Users.Write);
"""

GROUP_POLICY = """
RouteGroupBuilder group = endpoints.MapGroup("/api/admin/email-settings")
    .WithTags("Email notifications").RequireAuthorization(Permissions.System.ManageSettings);
group.MapGet("", ReadAsync).WithName("GetEmailSettings");
group.MapGet("/templates", TemplatesAsync).WithName("ListEmailTemplates");
group.MapGet("/templates/{kind}/versions", VersionsAsync);
group.MapGet("/deliveries", HistoryAsync).RequireAuthorization(Permissions.Users.Read);
"""

STANDALONE = """
endpoints.MapGet("/api/admin/identity-health", ReadAsync)
    .RequireAuthorization(Permissions.System.ViewMetrics)
    .WithName("GetIdentityHealth");
"""


def policy(source: str, group: str, template: str) -> str:
    return GENERATOR.source_policy(source, "Api.cs", group, template, EXPORTS)


class EndpointPolicyTests(unittest.TestCase):
    def test_permission_exports_reject_empty_input_and_name_collisions(self):
        with self.assertRaisesRegex(SystemExit, "No permission constants"):
            GENERATOR.parse_constants("")
        with self.assertRaisesRegex(SystemExit, "not unique"):
            GENERATOR.parse_constants("""
                public static class Permissions {
                    public const string UsersRead = "first";
                    public static class Users {
                        public const string Read = "second";
                    }
                }
            """)

    def test_endpoint_policy_without_leading_slash(self):
        self.assertEqual(policy(ENDPOINT_POLICY, "api/admin/users", ""), "usersRead")

    def test_group_policy_applies_to_endpoints_without_their_own(self):
        self.assertEqual(policy(GROUP_POLICY, "api/admin/email-settings", ""), "systemManageSettings")
        self.assertEqual(policy(GROUP_POLICY, "api/admin/email-settings", "templates"), "systemManageSettings")

    def test_group_and_endpoint_policies_together_are_not_single_permission(self):
        with self.assertRaisesRegex(SystemExit, "not a single-permission endpoint"):
            policy(GROUP_POLICY, "api/admin/email-settings", "deliveries")

    def test_standalone_endpoint_with_full_route(self):
        self.assertEqual(policy(STANDALONE, "", "api/admin/identity-health"), "systemViewMetrics")

    def test_missing_group_fails(self):
        with self.assertRaisesRegex(SystemExit, "does not map"):
            policy(STANDALONE, "api/admin/identity-health", "")

    def test_missing_get_fails(self):
        with self.assertRaisesRegex(SystemExit, "no MapGet"):
            policy(GROUP_POLICY, "api/admin/email-settings", "test")


if __name__ == "__main__":
    unittest.main()
