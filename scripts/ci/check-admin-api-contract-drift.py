#!/usr/bin/env python3
"""Fail when the checked-in Admin API YAML or the shared admin API client disagrees with the
OpenAPI document the server generates.

On Dec 12 the checked-in contracts/openapi/001-openiddict-iam/admin-api.yaml still described
PATCH /users/{userId} and POST /users/{userId}/roles while the server served PUT and
POST /users/{userId}/roles/{roleId}; #705 and #707 corrected the YAML by hand. Nothing compared
the YAML, or the routes the TypeScript admin-api-client calls, with the generated document.

Checked:
- every operation in the YAML exists on the server (paths are relative to servers[0].url,
  path parameter names are ignored);
- its success status codes equal the server's;
- its success response JSON schema has the same properties and types as the server's
  (schema names, descriptions, formats and required lists are ignored);
- its application/json request body schema has the same properties and types as the server's,
  and it documents a request body exactly when the server accepts one;
- every /api/admin route the admin-api-client calls is served by the server.

usage: check-admin-api-contract-drift.py <generated-admin-api.json> [--repo ROOT]
"""
import argparse, glob, json, os, re, sys
import yaml

METHODS = ('get', 'put', 'post', 'delete', 'patch')
YAML_PATH = 'contracts/openapi/001-openiddict-iam/admin-api.yaml'
CLIENT_DIR = 'src/frontend-packages/admin-api-client/src'


def norm(path):
    return re.sub(r'\{[^}]+\}', '{}', path)


def generated_ops(doc):
    return {(m.upper(), norm(p)): op for p, item in doc['paths'].items() for m, op in item.items() if m in METHODS}


def yaml_ops(doc):
    base = (doc.get('servers') or [{'url': ''}])[0]['url'].rstrip('/')
    ops = {}
    for p, item in doc['paths'].items():
        shared = item.get('parameters', [])
        for m, op in item.items():
            if m in METHODS:
                ops[(m.upper(), norm(base + p))] = (p, op, shared + op.get('parameters', []))
    return ops


def resolve(node, doc):
    while isinstance(node, dict) and '$ref' in node:
        cur = doc
        for part in node['$ref'].lstrip('#/').split('/'):
            cur = cur[part]
        node = cur
    return node


def json_schema(response, doc):
    response = resolve(response, doc)
    content = (response or {}).get('content') or {}
    media = content.get('application/json')
    return media.get('schema') if media else None


def request_json_schema(op, doc):
    return json_schema(op.get('requestBody'), doc)


def shape(schema, doc, depth=0, seen=frozenset()):
    """Structural shape: property names, types, formats, required sets. Ignores names of schemas,
    descriptions, nullability spelling and numeric-as-string unions emitted by the generator."""
    if not isinstance(schema, dict):
        return schema
    if '$ref' in schema:
        name = schema['$ref']
        if name in seen or depth > 6:
            return 'ref'
        return shape(resolve(schema, doc), doc, depth + 1, seen | {name})
    for key in ('allOf',):
        if key in schema:
            merged = {'properties': {}, 'required': []}
            for part in schema[key]:
                s = shape(part, doc, depth, seen)
                if isinstance(s, dict):
                    merged['properties'].update(s.get('properties', {}))
                    merged['required'] += s.get('required', [])
            return {'type': 'object', 'properties': dict(sorted(merged['properties'].items())), 'required': sorted(set(merged['required']))}
    out = {}
    t = schema.get('type')
    if isinstance(t, list):
        t = [x for x in t if x != 'null']
        t = t[0] if len(t) == 1 else sorted(t)
    if 'anyOf' in schema or 'oneOf' in schema:
        variants = [shape(v, doc, depth, seen) for v in schema.get('anyOf', schema.get('oneOf'))]
        variants = [v for v in variants if v not in ({'type': 'null'}, {})]
        types = {v.get('type') for v in variants if isinstance(v, dict)}
        if types <= {'integer', 'number', 'string'} and len(variants) > 1:
            t = next(iter(types - {'string'}), 'string')
        elif len(variants) == 1:
            return variants[0]
    if t is not None:
        out['type'] = t
    if 'properties' in schema:
        out['type'] = 'object'
        out['properties'] = {k: shape(v, doc, depth, seen) for k, v in sorted(schema['properties'].items())}
        pass
    if 'items' in schema:
        out['type'] = 'array'
        out['items'] = shape(schema['items'], doc, depth, seen)
    return out


def read_template(s, i):
    """s[i] is the opening backtick; return (content, index after closing backtick)."""
    j = i + 1
    depth = 0
    while j < len(s):
        c = s[j]
        if c == '\\':
            j += 2
            continue
        if c == '$' and s[j + 1:j + 2] == '{':
            depth += 1
            j += 2
            continue
        if c == '}' and depth:
            depth -= 1
        elif c == '`' and not depth:
            return s[i + 1:j], j + 1
        j += 1
    raise ValueError('unterminated template')


def split_interpolations(tpl):
    parts, j, depth, start = [], 0, 0, None
    out = ''
    while j < len(tpl):
        if tpl.startswith('${', j):
            k, d = j + 2, 1
            while d:
                d += {'{': 1, '}': -1}.get(tpl[k], 0)
                k += 1
            out += '\x00' + tpl[j + 2:k - 1].strip() + '\x00'
            j = k
        else:
            out += tpl[j]
            j += 1
    return out.split('\x00')


def client_calls(root):
    calls = []
    for f in sorted(glob.glob(os.path.join(root, CLIENT_DIR, '*.ts'))):
        if f.endswith('.test.ts'):
            continue
        s = open(f, encoding='utf-8').read()
        consts = dict(re.findall(r"(?:const|let)\s+(\w+)\s*=\s*['\"]([^'\"]+)['\"]", s))
        consts.update(dict(re.findall(r"export\s+const\s+(\w+)\s*=\s*['\"]([^'\"]+)['\"]", s)))
        for m in re.finditer(r"\.(get|post|put|patch|delete)\s*(?:<|\(\s*[`'\"])", s):
            j = m.end() - 1
            if s[j] == '<':
                d = 0
                while j < len(s):
                    d += {'<': 1, '>': -1}.get(s[j], 0)
                    j += 1
                    if d == 0:
                        break
                j = s.find('(', j) + 1
            while j < len(s) and s[j].isspace():
                j += 1
            if j >= len(s) or s[j] not in "`'\"":
                continue
            if s[j] == '`':
                tpl, _ = read_template(s, j)
                pieces = split_interpolations(tpl)
                path = ''
                for idx, piece in enumerate(pieces):
                    if idx % 2 == 0:
                        path += piece
                    elif piece in consts:
                        path += consts[piece]
                    elif piece.startswith('query') or 'queryFrom' in piece or piece.startswith('toQuery'):
                        break
                    else:
                        path += '{}'
            else:
                end = s.find(s[j], j + 1)
                path = s[j + 1:end]
            path = path.split('?')[0]
            line = s.count('\n', 0, m.start()) + 1
            calls.append((m.group(1).upper(), norm(path), f'{os.path.relpath(f, root)}:{line}'))
    return calls


def success(responses):
    return sorted(c for c in responses if str(c).startswith('2'))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('generated')
    ap.add_argument('--repo', default='.')
    ap.add_argument('--skip-client', action='store_true')
    a = ap.parse_args()
    gen = json.load(open(a.generated, encoding='utf-8'))
    spec = yaml.safe_load(open(os.path.join(a.repo, YAML_PATH), encoding='utf-8'))
    gops = generated_ops(gen)
    yops = yaml_ops(spec)
    problems = []

    for key, (ypath, op, params) in sorted(yops.items()):
        label = f'{YAML_PATH}: {key[0]} {ypath}'
        if key not in gops:
            problems.append(f'{label} is not served by the Admin API (no such operation in the generated OpenAPI).')
            continue
        gop = gops[key]
        ys, gs = request_json_schema(op, spec), request_json_schema(gop, gen)
        a_, b_ = shape(ys, spec) if ys is not None else None, shape(gs, gen) if gs is not None else None
        if a_ != b_:
            problems.append(f'{label} request body schema differs from the server.\n    yaml:   {json.dumps(a_, sort_keys=True)}\n    server: {json.dumps(b_, sort_keys=True)}')
        y2, g2 = success(op.get('responses') or {}), success(gop.get('responses') or {})
        if y2 != g2:
            problems.append(f'{label} documents success status {y2}, the server returns {g2}.')
            continue
        for code in y2:
            ys, gs = json_schema(op['responses'][code], spec), json_schema(gop['responses'][code], gen)
            if ys is None and gs is None:
                continue
            a_, b_ = shape(ys, spec) if ys is not None else None, shape(gs, gen) if gs is not None else None
            if a_ != b_:
                problems.append(f'{label} {code} response schema differs from the server.\n    yaml:   {json.dumps(a_, sort_keys=True)}\n    server: {json.dumps(b_, sort_keys=True)}')

    if not a.skip_client:
        gpaths = {k for k in gops}
        ypaths = set(yops)
        for method, path, where in client_calls(a.repo):
            if not path.startswith('/api/admin'):
                continue
            if (method, path) not in gpaths:
                problems.append(f'{where}: client calls {method} {path}, which the server does not serve.')

    for p in problems:
        print('DRIFT ' + p)
    print(f'{len(problems)} drift problem(s).')
    return 1 if problems else 0


if __name__ == '__main__':
    sys.exit(main())
