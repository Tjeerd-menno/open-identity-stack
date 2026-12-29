export const allPermissions = '*';

type CompiledPermissions = {
  hasGlobalWildcard: boolean;
  exact: Set<string>;
  wildcardPrefixes: Set<string>;
};

const compiledCache = new WeakMap<readonly string[], CompiledPermissions>();

function compilePermissions(grantedPermissions: readonly string[]): CompiledPermissions {
  const exact = new Set<string>();
  const wildcardPrefixes = new Set<string>();
  let hasGlobalWildcard = false;

  for (let i = 0; i < grantedPermissions.length; i++) {
    const normalized = grantedPermissions[i].trim();
    if (!normalized) continue;

    if (normalized === allPermissions) {
      hasGlobalWildcard = true;
      continue;
    }

    const lower = normalized.toLowerCase();
    exact.add(lower);
    if (isTerminalWildcard(normalized)) {
      wildcardPrefixes.add(lower.slice(0, -2));
    }
  }

  return { hasGlobalWildcard, exact, wildcardPrefixes };
}

function getCompiled(grantedPermissions: readonly string[]): CompiledPermissions | null {
  if (!Object.isFrozen(grantedPermissions)) {
    return null;
  }
  let compiled = compiledCache.get(grantedPermissions);
  if (!compiled) {
    compiled = compilePermissions(grantedPermissions);
    compiledCache.set(grantedPermissions, compiled);
  }
  return compiled;
}

function matchesCompiled(compiled: CompiledPermissions, requiredPermission: string): boolean {
  const normalizedRequired = requiredPermission.trim();
  if (!normalizedRequired) {
    return false;
  }

  const requiredLower = normalizedRequired.toLowerCase();
  if (compiled.exact.has(requiredLower)) {
    return true;
  }

  const lastColon = requiredLower.lastIndexOf(':');
  if (lastColon === -1) {
    return false;
  }

  if (compiled.hasGlobalWildcard && requiredLower.indexOf(':') === lastColon) {
    return true;
  }

  if (compiled.wildcardPrefixes.size > 0) {
    return compiled.wildcardPrefixes.has(requiredLower.slice(0, lastColon));
  }

  return false;
}

export function matchesPermission(grantedPermission: string, requiredPermission: string): boolean {
  const normalizedGranted = grantedPermission.trim();
  const normalizedRequired = requiredPermission.trim();
  if (!normalizedGranted || !normalizedRequired) {
    return false;
  }

  if (normalizedGranted === allPermissions) {
    const firstColon = normalizedRequired.indexOf(':');
    return firstColon !== -1 && normalizedRequired.indexOf(':', firstColon + 1) === -1;
  }

  const grantedLower = normalizedGranted.toLowerCase();
  const requiredLower = normalizedRequired.toLowerCase();
  if (grantedLower === requiredLower) {
    return true;
  }

  if (!isTerminalWildcard(normalizedGranted)) {
    return false;
  }

  const prefixLen = grantedLower.length - 2;
  return (
    requiredLower.length > prefixLen &&
    requiredLower.charCodeAt(prefixLen) === 58 &&
    requiredLower.indexOf(':', prefixLen + 1) === -1 &&
    requiredLower.startsWith(grantedLower.slice(0, prefixLen))
  );
}

export function hasPermission(grantedPermissions: readonly string[], requiredPermission: string): boolean {
  const compiled = getCompiled(grantedPermissions);
  if (compiled) {
    return matchesCompiled(compiled, requiredPermission);
  }

  for (let i = 0; i < grantedPermissions.length; i++) {
    if (matchesPermission(grantedPermissions[i], requiredPermission)) {
      return true;
    }
  }
  return false;
}

export function hasAnyPermission(grantedPermissions: readonly string[], requiredPermissions: readonly string[]): boolean {
  const compiled = getCompiled(grantedPermissions);
  if (compiled) {
    for (let i = 0; i < requiredPermissions.length; i++) {
      if (matchesCompiled(compiled, requiredPermissions[i])) {
        return true;
      }
    }
    return false;
  }

  for (let i = 0; i < requiredPermissions.length; i++) {
    if (hasPermission(grantedPermissions, requiredPermissions[i])) {
      return true;
    }
  }
  return false;
}

export function hasEveryPermission(grantedPermissions: readonly string[], requiredPermissions: readonly string[]): boolean {
  const compiled = getCompiled(grantedPermissions);
  if (compiled) {
    for (let i = 0; i < requiredPermissions.length; i++) {
      if (!matchesCompiled(compiled, requiredPermissions[i])) {
        return false;
      }
    }
    return true;
  }

  for (let i = 0; i < requiredPermissions.length; i++) {
    if (!hasPermission(grantedPermissions, requiredPermissions[i])) {
      return false;
    }
  }
  return true;
}

function isTerminalWildcard(permission: string): boolean {
  return permission.endsWith(':*') && permission.indexOf('*') === permission.length - 1;
}
