import { useQuery } from '@tanstack/react-query';
import { api } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { rolesRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

export function usePermissionCatalog(enabled = true) {
  const { permissions } = useAuth();
  return useQuery({
    queryKey: ['permission-catalog'],
    queryFn: () => api.roles.getPlatformPermissionCatalog(),
    enabled: enabled && hasPermission(permissions, rolesRead),
    staleTime: 5 * 60_000,
  });
}
