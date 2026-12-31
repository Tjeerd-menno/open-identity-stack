import { FieldPlaceholder, RowPlaceholders } from '@/components/Loading';
import { Group, Select, Stack, Switch, Text } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { ConfirmModal } from '@/components/ConfirmModal';
import { ErrorState, FieldRow, PageHeader, SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { formatDateTime } from '@/lib/format';

export function AuthenticationSettingsPage() {
  const queryClient = useQueryClient();
  const [proposal, setProposal] = useState<string | boolean | null>(null);
  const settingsQuery = useQuery({
    queryKey: ['authentication-settings'],
    queryFn: () => api.settings.getAuthenticationSettings(),
  });
  const providersQuery = useQuery({
    queryKey: ['authentication-settings', 'providers'],
    queryFn: () => api.settings.getAuthenticationProviders(),
  });

  const update = useMutation({
    mutationFn: (change: string | boolean) => typeof change === 'string'
      ? api.settings.setDefaultProvider({ providerId: change })
      : api.settings.setLocalFallback({ enabled: change }),
    onSuccess: async (_, change) => {
      setProposal(null);
      notifications.show({ message: typeof change === 'string' ? 'Default provider updated' : 'Local fallback updated', color: 'green' });
      await queryClient.invalidateQueries({ queryKey: ['authentication-settings'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (settingsQuery.isLoading) {
    return <div aria-busy>
      <PageHeader title="Authentication settings" />
      <Stack gap="lg">
        <SectionCard title="Default sign-in"><Stack><FieldPlaceholder /><RowPlaceholders rows={1} columns={2} height={40} /></Stack></SectionCard>
        <SectionCard title="Current configuration"><RowPlaceholders rows={3} columns={2} height={36} /></SectionCard>
      </Stack>
    </div>;
  }
  if (settingsQuery.isError || !settingsQuery.data) {
    return <div>
      <PageHeader title="Authentication settings" />
      <ErrorState title="Could not load authentication settings" message={getApiErrorMessage(settingsQuery.error)}
        onRetry={() => void settingsQuery.refetch()} />
    </div>;
  }

  const settings = settingsQuery.data;
  const providers = providerOptions(providersQuery.data, settings);
  const current = providers.find((provider) => provider.value === settings.defaultProviderId)?.label;
  const proposed = providers.find((provider) => provider.value === proposal)?.label;
  const fallback = settings.localFallbackEnabled ? 'enabled' : 'disabled';

  return (
    <div>
      <PageHeader
        title="Authentication settings"
      />

      <Stack gap="lg">
        <SectionCard title="Default sign-in">
          <Stack gap="md">
            <Select
              label="Default provider"
              data={providers}
              allowDeselect={false}
              value={settings.defaultProviderId}
              onChange={(value) => value && setProposal(value)}
              disabled={update.isPending || !providersQuery.isSuccess}
            />
            {providersQuery.isError && <ErrorState title="Could not load providers"
              message={getApiErrorMessage(providersQuery.error)} onRetry={() => void providersQuery.refetch()} />}
            <Group justify="space-between" wrap="nowrap">
              <div>
                <Text fw={600} size="sm">
                  Local password fallback
                </Text>
                <Text c="dimmed" size="xs">
                  Allow operators to sign in with a local account if upstream sign-in is unavailable.
                </Text>
              </div>
              <Switch
                aria-label="Local password fallback"
                checked={settings.localFallbackEnabled}
                onChange={(event) => setProposal(event.currentTarget.checked)}
                disabled={update.isPending}
              />
            </Group>
          </Stack>
        </SectionCard>

        <SectionCard title="Current configuration">
          <FieldRow label="Local is default" value={settings.isLocalDefault ? 'Yes' : 'No'} />
          <FieldRow label="Local fallback" value={settings.localFallbackEnabled ? 'Enabled' : 'Disabled'} />
          <FieldRow label="Last updated" value={formatDateTime(settings.updatedAt)} last />
        </SectionCard>
      </Stack>
      <ConfirmModal opened={proposal !== null} title="Review sign-in settings" danger={proposal === false}
        message={typeof proposal === 'string'
          ? `New sign-ins will default to ${proposed ?? proposal} instead of ${current}. Local password fallback will stay ${fallback}.`
          : `The default provider will remain ${current}. If upstream sign-in fails, operators ${proposal ? 'will' : 'will no longer'} be able to use local password fallback.`}
        confirmLabel="Apply sign-in change" loading={update.isPending}
        disabled={typeof proposal === 'string' && (!proposed || !providersQuery.isSuccess)}
        onConfirm={() => proposal !== null && update.mutate(proposal)} onClose={() => setProposal(null)} />
    </div>
  );
}
function providerOptions(
  available: Awaited<ReturnType<typeof api.settings.getAuthenticationProviders>> | undefined,
  settings: Awaited<ReturnType<typeof api.settings.getAuthenticationSettings>>,
) {
  const providers = (available ?? []).map((provider) => ({ value: provider.id, label: provider.displayName }));
  if (!providers.some((provider) => provider.value === settings.defaultProviderId)) {
    providers.push({ value: settings.defaultProviderId, label: settings.isLocalDefault ? 'Local Accounts' : settings.defaultProviderId });
  }
  return providers;
}
