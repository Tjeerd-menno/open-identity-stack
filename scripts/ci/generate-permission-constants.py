#!/usr/bin/env python3
"""Generate Management Web permission constants from Permissions.cs."""

import argparse
import sys
from pathlib import Path

from permission_constants import parse_constants

REPO = Path(__file__).resolve().parents[2]
SOURCE = REPO / "src/OpenIdentityStack.Application/Authorization/Permissions.cs"
OUTPUT = REPO / "src/OpenIdentityStack.ManagementWeb/src/lib/generated-permissions.ts"


def render(constants: list[tuple[str, str, str]]) -> str:
    lines = [
        "// Generated from src/OpenIdentityStack.Application/Authorization/Permissions.cs. Do not edit.",
    ]
    lines.extend(f'export const {name} = "{value}" as const;' for _, name, value in constants)
    return "\n".join(lines) + "\n"


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--check", action="store_true", help="Fail when the generated module is stale.")
    args = parser.parse_args()
    expected = render(parse_constants(SOURCE.read_text(encoding="utf-8")))
    if args.check:
        actual = OUTPUT.read_text(encoding="utf-8") if OUTPUT.exists() else ""
        if actual != expected:
            print(f"{OUTPUT.relative_to(REPO)} is stale. Run scripts/ci/generate-permission-constants.py.", file=sys.stderr)
            return 1
        return 0
    OUTPUT.write_text(expected, encoding="utf-8")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
