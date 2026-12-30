import { skipToken, useQuery } from '@tanstack/react-query';
import type { AuditEntry } from '@openidentitystack/admin-api-client';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { applicationsRead, groupsRead, rolesRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

export function activityLabel(action: string) {
  const words = action.replace(/([a-z0-9])([A-Z])/g, '$1 $2').split(/[._ -]+/);
  return words.map((word, i) => i && word !== word.toUpperCase() ? word.toLowerCase() : word).join(' ');
}

export function useActivitySubject({ entityId: id, entityType: type }: Pick<AuditEntry, 'entityId' | 'entityType'>, visible = true) {
  const { permissions } = useAuth();
  const lookup = type === 'User' && hasPermission(permissions, usersRead) ? async () => (await api.users.getUser(id)).displayName
    : type === 'Role' && hasPermission(permissions, rolesRead) ? async () => (await api.roles.getRole(id)).displayName
    : type === 'Group' && hasPermission(permissions, groupsRead) ? async () => (await api.groups.getGroup(id)).name
    : type === 'Application' && hasPermission(permissions, applicationsRead) ? async () => (await api.applications.getApplication(id)).displayName
    : undefined;
  const subject = useQuery({
    queryKey: ['activity-subject', type, id],
    queryFn: lookup && id && /^[a-zA-Z0-9_-]+$/.test(id) ? lookup : skipToken,
    enabled: visible,
    retry: false,
    staleTime: 60_000,
  });
  return lookup && subject.data;
}
