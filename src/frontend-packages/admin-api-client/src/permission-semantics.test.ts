import { describe, expect, it } from 'vitest';
import { readFileSync } from 'node:fs';
import {
  hasAnyPermission,
  hasEveryPermission,
  hasPermission,
} from './permission-semantics';

type PermissionSemanticsCase = {
  name: string;
  granted: string;
  required: string;
  matches: boolean;
};

const permissionSemanticsCases = JSON.parse(
  readFileSync(new URL('../../../../tests/PermissionSemantics/permission-semantics-cases.json', import.meta.url), 'utf8')
) as PermissionSemanticsCase[];

describe('permission semantics', () => {
  it('checks exact and wildcard permissions', () => {
    expect(hasPermission(['users:read'], 'users:read')).toBe(true);
    expect(hasPermission(['Users:Read'], 'users:read')).toBe(true);
    expect(hasPermission(['*'], 'users:read')).toBe(true);
    expect(hasPermission(['*'], 'application-permissions:read')).toBe(true);
    expect(hasPermission(['users:*'], 'users:update')).toBe(true);
    expect(hasPermission(['application:resource:*'], 'application:resource:read')).toBe(true);
    expect(hasPermission(['users:*'], 'users:settings:update')).toBe(false);
    expect(hasPermission(['application:resource:*'], 'application:other:read')).toBe(false);
  });

  it('checks any and every required permission', () => {
    expect(hasAnyPermission(['users:read'], ['roles:read', 'users:read'])).toBe(true);
    expect(hasAnyPermission(['users:read'], ['roles:read', 'groups:read'])).toBe(false);
    expect(hasEveryPermission(['users:*'], ['users:read', 'users:update'])).toBe(true);
    expect(hasEveryPermission(['application-permissions:*'], ['application-permissions:read', 'application-permissions:write'])).toBe(true);
    expect(hasEveryPermission(['users:read'], ['users:read', 'users:update'])).toBe(false);
  });

  describe.each(permissionSemanticsCases)('shared permission semantics: $name', (testCase) => {
    it('matches the shared result', () => {
      expect(hasPermission([testCase.granted], testCase.required)).toBe(testCase.matches);
      expect(hasPermission(Object.freeze([testCase.granted]), testCase.required)).toBe(testCase.matches);
    });
  });

  it('preserves exact wildcard semantics on frozen arrays', () => {
    const frozenAll = Object.freeze(['*']);
    expect(hasPermission(frozenAll, 'users:read')).toBe(true);
    expect(hasPermission(frozenAll, '*')).toBe(false);
    expect(hasPermission(frozenAll, 'a:b:c')).toBe(false);

    const frozenMulti = Object.freeze(['Users:Read', 'orders:invoices:*']);
    expect(hasAnyPermission(frozenMulti, ['roles:read', 'orders:invoices:refund'])).toBe(true);
    expect(hasEveryPermission(frozenMulti, ['users:read', 'orders:invoices:read'])).toBe(true);
    expect(hasEveryPermission(frozenMulti, ['users:read', 'orders:invoices:line:read'])).toBe(false);
  });
});

