import { Button, Group, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import type { User } from '@openidentitystack/admin-api-client';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { usersRead, usersWrite, usersResetPassword } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatDateTime } from '@/lib/format';

export function OnboardingActions({ user }: { user: User }) {
  const { permissions } = useAuth();
  const canRead = hasPermission(permissions, usersRead);
  const canInvite = canRead && hasPermission(permissions, usersWrite);
  const canRequire = canRead && hasPermission(permissions, usersResetPassword);
  const cache = useQueryClient();
  const key = ['user', user.id, 'onboarding'];
  const status = useQuery({
    queryKey: key,
    queryFn: () => api.users.getOnboarding(user.id),
    enabled: canRead,
  });
  const action = useMutation({
    mutationFn: (operation: 'resend' | 'cancel' | 'require') => operation === 'require'
      ? api.users.requirePasswordChange(user.id)
      : api.users.updateInvitation(user.id, operation),
    onSuccess: () => {
      notifications.show({ message: 'Sign-in setup updated', color: 'green' });
      void cache.invalidateQueries({ queryKey: key });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });
  if (!canRead) return null;
  if (status.isError) return <Text c="red" role="alert">Could not load sign-in setup.</Text>;
  if (!status.data) return null;
  const { state, expiresAt } = status.data;
  return (
    <Group my="md">
      <Text size="sm">Sign-in setup · {state}{expiresAt && ` · Expires ${formatDateTime(expiresAt)}`}</Text>
      {canInvite && expiresAt && <>
        <Button variant="default" disabled={action.isPending} onClick={() => action.mutate('resend')}>Resend invitation</Button>
        <Button variant="default" disabled={action.isPending} onClick={() => action.mutate('cancel')}>Cancel invitation</Button>
      </>}
      {canRequire && user.status === 'Active' && state !== 'Change required' &&
        <Button variant="default" disabled={action.isPending} onClick={() => action.mutate('require')}>
          End sessions and require password change
        </Button>}
    </Group>
  );
}
