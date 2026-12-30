import { useQuery } from '@tanstack/react-query';
import type { PrincipalType } from '@openidentitystack/admin-api-client';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { groupsRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

export const validOwnerId = (id: string) => /^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(id)
  && id !== '00000000-0000-0000-0000-000000000000';

export function useCanReadOwner(type: PrincipalType) {
  const { permissions } = useAuth();
  return hasPermission(permissions, type === 'User' ? usersRead : groupsRead);
}

export function useOwner(type: PrincipalType, id: string, enabled = true) {
  const canRead = useCanReadOwner(type);
  const lookup = useQuery({
    queryKey: ['permission-owner', type, id],
    enabled: enabled && canRead && validOwnerId(id),
    retry: false,
    queryFn: async () => {
      const owner = type === 'User' ? await api.users.getUser(id) : await api.groups.getGroup(id);
      if (owner.id.toLowerCase() !== id.toLowerCase()) throw new Error('The returned owner ID does not match the requested ID.');
      return 'name' in owner ? owner.name : owner.displayName || owner.email;
    },
  });
  return { canRead, lookup };
}
