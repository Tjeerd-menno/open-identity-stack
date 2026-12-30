import type { Session } from '@openidentitystack/admin-api-client';
import type { IconName } from '@/components/Icon';
import { useQuery } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { hasPermission } from '@/lib/permissions';
import { usersRead } from '@/lib/generated-permissions';

export function useSessionOwner(userId?: string) {
  const canRead = hasPermission(useAuth().permissions, usersRead);
  const user = useQuery({
    queryKey: ['user', userId],
    queryFn: () => api.users.getUser(userId!),
    enabled: canRead && !!userId,
    retry: false,
  });
  return canRead && user.isSuccess && user.data.id === userId
    ? `${user.data.displayName} (${user.data.email}) · ${userId}`
    : `user ${userId}`;
}

export function deriveDevice(userAgent: string): { label: string; icon: IconName } {
  if (/iPhone|Android|iPad|Mobile/i.test(userAgent)) {
    return { label: /iPhone|Android|iPad/i.exec(userAgent)?.[0] ?? 'Mobile', icon: 'smartphone' };
  }
  if (/client_credentials|Worker|Service/i.test(userAgent)) return { label: 'Service', icon: 'server' };
  if (/Edg\//i.test(userAgent)) return { label: 'Edge', icon: 'monitor' };
  if (/Mozilla|Chrome|Safari|Firefox/i.test(userAgent)) {
    return { label: /Chrome|Safari|Firefox/i.exec(userAgent)?.[0] ?? 'Browser', icon: 'monitor' };
  }
  return { label: 'Client', icon: 'globe' };
}

export function revokeMessage(session: Session, owner: string) {
  return `Sign out ${owner} from this session only? ${deriveDevice(session.userAgent).label} at ${session.ipAddress} · Session ${session.id}. The user must sign in again.`;
}
