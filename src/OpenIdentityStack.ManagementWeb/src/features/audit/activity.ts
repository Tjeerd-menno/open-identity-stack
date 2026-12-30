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

function subjectLookup(type: string, id: string) {
  switch (type) {
    case 'User': return { permission: usersRead, load: async () => (await api.users.getUser(id)).displayName };
    case 'Role': return { permission: rolesRead, load: async () => (await api.roles.getRole(id)).displayName };
    case 'Group': return { permission: groupsRead, load: async () => (await api.groups.getGroup(id)).name };
    case 'Application': return { permission: applicationsRead, load: async () => (await api.applications.getApplication(id)).displayName };
  }
}

export function useActivitySubject({ entityId: id, entityType: type }: Pick<AuditEntry, 'entityId' | 'entityType'>, visible = true) {
  const { permissions } = useAuth();
  const lookup = subjectLookup(type, id);
  const canRead = lookup && hasPermission(permissions, lookup.permission) && id && /^[a-zA-Z0-9_-]+$/.test(id);
  const subject = useQuery({
    queryKey: ['activity-subject', type, id],
    queryFn: canRead ? lookup.load : skipToken,
    enabled: visible,
    retry: false,
    staleTime: 60_000,
  });
  return canRead ? subject.data : undefined;
}
