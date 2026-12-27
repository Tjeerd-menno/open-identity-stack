"""Read C# permission names, TypeScript exports and values from Permissions.cs."""

import re

CLASS_PATTERN = re.compile(r"\bpublic static class (\w+)")
CONST_PATTERN = re.compile(r'\bpublic const string (\w+) = "([^"]*)";')


def export_name(owner: str | None, member: str) -> str:
    if owner is None or owner == "Permissions":
        return member[:1].lower() + member[1:]
    return owner[:1].lower() + owner[1:] + member


def dotted_name(owner: str | None, member: str) -> str:
    if owner is None or owner == "Permissions":
        return f"Permissions.{member}"
    return f"Permissions.{owner}.{member}"


def parse_constants(source: str) -> list[tuple[str, str, str]]:
    constants: list[tuple[str, str, str]] = []
    class_stack: list[str] = []
    depth = 0
    pending_class: str | None = None
    for line in source.splitlines():
        class_match = CLASS_PATTERN.search(line)
        const_match = CONST_PATTERN.search(line)
        if const_match is not None and pending_class is None:
            owner = class_stack[-1] if class_stack else None
            member, value = const_match.groups()
            constants.append((dotted_name(owner, member), export_name(owner, member), value))
        if class_match is not None:
            pending_class = class_match.group(1)
        opens = line.count("{")
        closes = line.count("}")
        if pending_class is not None and opens:
            class_stack.append(pending_class)
            pending_class = None
        depth += opens - closes
        while len(class_stack) > depth:
            class_stack.pop()
    names = [name for _, name, _ in constants]
    if len(names) != len(set(names)):
        raise SystemExit("Permission constant export names are not unique.")
    if not constants:
        raise SystemExit("No permission constants found in Permissions.cs.")
    return constants
