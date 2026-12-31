import { notifications } from '@mantine/notifications';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import type { Provider } from '@openidentitystack/admin-api-client';
import { api, getApiErrorMessage } from '@/lib/api';

export function useProviderStatus() {
  const cache = useQueryClient();
  const [target, setTarget] = useState<Provider | null>(null);
  const toggle = useMutation({
    mutationFn: (provider: Provider) => provider.status === 'Disabled'
      ? api.providers.enableProvider(provider.id)
      : api.providers.disableProvider(provider.id),
    onSuccess: (_, provider) => {
      setTarget(null);
      notifications.show({ message: 'Provider updated', color: 'green' });
      void cache.invalidateQueries({ queryKey: ['provider', provider.id] });
      void cache.invalidateQueries({ queryKey: ['providers'] });
      void cache.invalidateQueries({ queryKey: ['authentication-settings'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });
  return {
    isPending: toggle.isPending,
    request: (provider: Provider) => provider.status === 'Disabled' ? toggle.mutate(provider) : setTarget(provider),
    confirmDisable: {
      opened: !!target,
      title: 'Disable provider',
      message: target ? `Disable ${target.displayName || target.name} (${target.authority})? Users will no longer be able to sign in through this provider until you enable it again.` : '',
      confirmLabel: 'Disable provider',
      loading: toggle.isPending,
      onConfirm: () => target && toggle.mutate(target),
      onClose: () => setTarget(null),
    },
  };
}
