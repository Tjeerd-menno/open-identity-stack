import { notifications } from '@mantine/notifications';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import type { UserListItem } from '@openidentitystack/admin-api-client';
import { ConfirmModal } from '@/components/ConfirmModal';
import { api, getApiErrorMessage } from '@/lib/api';

export function DisableUserModal({ user, onClose }: { user: UserListItem; onClose: () => void }) {
  const cache = useQueryClient();
  const disable = useMutation({
    mutationFn: () => api.users.disableUser(user.id, { reason: 'Disabled from Management Web' }),
    onSuccess: () => {
      notifications.show({ message: `User status updated · ${user.email} disabled`, color: 'green' });
      for (const queryKey of [['users'], ['user', user.id], ['sessions'], ['session'], ['overview']]) {
        void cache.invalidateQueries({ queryKey });
      }
      onClose();
    },
    onError: error => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });
  return <ConfirmModal opened title="Disable user?" confirmLabel="Disable user"
    message={`Disabling ${user.displayName} (${user.email}) revokes all active sessions and blocks sign-in until the account is enabled again.`}
    loading={disable.isPending} onConfirm={() => disable.mutate()} onClose={onClose} />;
}
