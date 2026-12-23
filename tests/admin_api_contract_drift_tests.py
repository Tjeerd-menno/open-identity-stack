"""Exercise check-admin-api-contract-drift.py request body checks against fixture documents."""

import contextlib
import importlib.util
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest import mock

import yaml


SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "ci" / "check-admin-api-contract-drift.py"
_spec = importlib.util.spec_from_file_location("check_admin_api_contract_drift", SCRIPT)
drift = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(drift)

CREATED = {"201": {"description": "Created"}}
OK = {"200": {"description": "OK"}}


def body(ref):
    return {"required": True, "content": {"application/json": {"schema": {"$ref": ref}}}}


def string(**extra):
    return {"type": "string", **extra}


# Request bodies as the server generates them (OpenAPI 3.0 output of Microsoft.AspNetCore.OpenApi).
GENERATED = {
    "openapi": "3.0.4",
    "paths": {
        "/api/admin/groups/{id}/mappings": {
            "post": {"requestBody": body("#/components/schemas/AddMappingRequest"), "responses": CREATED},
        },
        "/api/admin/users/{id}/disable": {
            "post": {"requestBody": body("#/components/schemas/DisableUserRequest"), "responses": OK},
        },
    },
    "components": {"schemas": {
        "AddMappingRequest": {
            "required": ["type", "value"], "type": "object",
            "properties": {"type": string(), "value": string()},
        },
        "DisableUserRequest": {
            "required": ["reason"], "type": "object", "properties": {"reason": string()},
        },
    }},
}

STALE_MAPPING = {
    "type": "object",
    "required": ["mappingType", "tokenTarget"],
    "properties": {
        "mappingType": string(enum=["Role", "Claim"]),
        "targetRoleId": string(format="uuid"),
        "claimType": string(),
        "claimValue": string(),
        "tokenTarget": string(enum=["AccessToken", "IdToken", "Both"]),
        "priority": {"type": "integer"},
    },
}

CURRENT_MAPPING = {
    "type": "object",
    "required": ["type", "value"],
    "properties": {"type": string(description="Role or Claim."), "value": string()},
}

DISABLE = {"type": "object", "required": ["reason"], "properties": {"reason": string()}}


def contract(mapping, document_disable_body=True):
    disable = {"responses": OK}
    if document_disable_body:
        disable["requestBody"] = {"$ref": "#/components/requestBodies/DisableUser"}
    return {
        "openapi": "3.1.0",
        "servers": [{"url": "/api/admin"}],
        "paths": {
            "/groups/{groupId}/mappings": {
                "post": {"requestBody": body("#/components/schemas/CreateGroupMappingRequest"), "responses": CREATED},
            },
            "/users/{userId}/disable": {"post": disable},
        },
        "components": {
            "schemas": {"CreateGroupMappingRequest": mapping, "DisableUserRequest": DISABLE},
            "requestBodies": {"DisableUser": body("#/components/schemas/DisableUserRequest")},
        },
    }


class AdminApiRequestBodyDriftTests(unittest.TestCase):
    def run_check(self, spec):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            yaml_path = root / drift.YAML_PATH
            yaml_path.parent.mkdir(parents=True)
            yaml_path.write_text(yaml.safe_dump(spec), encoding="utf-8")
            generated = root / "admin-api.json"
            generated.write_text(json.dumps(GENERATED), encoding="utf-8")
            argv = ["check-admin-api-contract-drift.py", str(generated), "--repo", str(root), "--skip-client"]
            out = io.StringIO()
            with mock.patch.object(sys, "argv", argv), contextlib.redirect_stdout(out):
                code = drift.main()
        return code, out.getvalue()

    def test_matching_request_bodies_pass(self):
        code, out = self.run_check(contract(CURRENT_MAPPING))
        self.assertEqual(code, 0, out)
        self.assertIn("0 drift problem(s).", out)

    def test_drifted_request_body_properties_are_reported(self):
        code, out = self.run_check(contract(STALE_MAPPING))
        self.assertEqual(code, 1, out)
        self.assertIn("POST /groups/{groupId}/mappings request body schema differs from the server.", out)
        self.assertIn('"claimType"', out)
        self.assertIn('server: {"properties": {"type": {"type": "string"}, "value": {"type": "string"}}, "type": "object"}', out)
        self.assertIn("1 drift problem(s).", out)

    def test_missing_request_body_is_reported(self):
        code, out = self.run_check(contract(CURRENT_MAPPING, document_disable_body=False))
        self.assertEqual(code, 1, out)
        self.assertIn("POST /users/{userId}/disable request body schema differs from the server.", out)
        self.assertIn("yaml:   null", out)
        self.assertIn('server: {"properties": {"reason": {"type": "string"}}, "type": "object"}', out)


if __name__ == "__main__":
    unittest.main()
