import { notifications } from '@mantine/notifications';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import type { ApplicationListItem } from '@openidentitystack/admin-api-client';
import { api, getApiErrorMessage } from '@/lib/api';

export function useApplicationStatus() {
  const cache = useQueryClient();
  const [target, setTarget] = useState<ApplicationListItem | null>(null);
  const toggle = useMutation({
    mutationFn: (app: ApplicationListItem) => app.status === 'Disabled'
      ? api.applications.enableApplication(app.id)
      : api.applications.disableApplication(app.id),
    onSuccess: (_, app) => {
      setTarget(null);
      notifications.show({ message: 'Application updated', color: 'green' });
      void cache.invalidateQueries({ queryKey: ['application', app.id], exact: true });
      void cache.invalidateQueries({ queryKey: ['applications'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });
  return {
    isPending: toggle.isPending,
    request: (app: ApplicationListItem) => app.status === 'Disabled' ? toggle.mutate(app) : setTarget(app),
    confirmDisable: {
      opened: !!target,
      title: 'Disable application',
      message: target ? `Disable ${target.displayName} (${target.clientId})? New sign-ins and token requests for this client will fail until you enable it again.` : '',
      confirmLabel: 'Disable application',
      loading: toggle.isPending,
      onConfirm: () => target && toggle.mutate(target),
      onClose: () => setTarget(null),
    },
  };
}
