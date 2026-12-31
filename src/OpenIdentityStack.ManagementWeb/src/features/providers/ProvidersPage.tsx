import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { Box, Button, Group, PasswordInput, Stack, Switch, Text, TextInput, ThemeIcon } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useDirectory } from '@/lib/useDirectory';
import type { Provider } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, DataTable, type Column } from '@/components/DataTable';
import { RowMenu } from '@/components/RowMenu';
import { ErrorState, PageHeader, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { providersWrite } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { copyIdentifier } from '@/lib/copy-identifier';
import { ConfirmModal } from '@/components/ConfirmModal';
import { useProviderStatus } from './use-provider-status';

export function ProvidersPage() {
  const auth = useAuth();
  const { rowLink, focusRowKey } = useDirectory();
  const canWrite = hasPermission(auth.permissions, providersWrite);
  const [createOpened, createControls] = useDisclosure(false);

  const query = useQuery({ queryKey: ['providers'], queryFn: () => api.providers.getProviders(true) });

  const toggle = useProviderStatus();

  const columns: Column<Provider>[] = [
    {
      key: 'provider',
      header: 'Provider',
      placeholder: <IdentityPlaceholder size={36} />,
      render: (provider) => (
        <Group className="mw-directory-identity" gap="sm" wrap="nowrap">
          <ThemeIcon color="blue" radius="md" size={36} variant="light">
            <Icon name="globe" size={18} />
          </ThemeIcon>
          <Box style={{ minWidth: 0 }}>
            <Text fw={600} size="sm">
              {provider.displayName || provider.name}
            </Text>
            <Text c="dimmed" className="mw-mono mw-directory-contact" size="xs">
              {provider.authority}
            </Text>
          </Box>
        </Group>
      ),
    },
    {
      key: 'jit',
      header: 'Create accounts at first sign-in',
      render: (provider) => (
        <Text c="dimmed" size="sm">
          {provider.jitProvisioningEnabled ? 'Enabled' : 'Disabled'}
        </Text>
      ),
    },
    { key: 'status', header: 'Status', render: (provider) => <StatusBadge status={provider.status} /> },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (provider) => (
        <RowMenu
          label={`Row actions for ${provider.displayName || provider.name}`}
          items={[
            {
              label: 'Copy provider ID',
              icon: 'copy',
              onClick: () => void copyIdentifier('Provider ID', provider.id),
            },
            { separator: 'status' },
            {
              label: provider.status === 'Disabled' ? 'Enable provider' : 'Disable provider',
              icon: 'power',
              disabled: !canWrite || toggle.isPending,
              onClick: () => toggle.request(provider),
            },
          ]}
        />
      ),
    },
  ];

  return (
    <div>
      <PageHeader
        title="Identity providers"
        actions={
          canWrite ? (
            <Button leftSection={<Icon name="plus" size={16} />} onClick={createControls.open}>
              Add provider
            </Button>
          ) : undefined
        }
      />

      {query.isError ? (
        <ErrorState message={getApiErrorMessage(query.error)} />
      ) : (
        <DataTable
          columns={columns}
          rows={query.data ?? []}
          getRowKey={(provider) => provider.id}
          rowLabel={(provider) => `Open ${provider.displayName || provider.name}`}
          rowLink={rowLink}
          focusRowKey={focusRowKey}
          isLoading={query.isLoading}
          emptyIcon="globe"
          emptyTitle="No identity providers"
        />
      )}

      {createOpened && <CreateProviderModal onClose={createControls.close} />}
      {canWrite && <ConfirmModal {...toggle.confirmDisable} />}
    </div>
  );
}

function CreateProviderModal({ onClose }: { onClose: () => void }) {
  const queryClient = useQueryClient();
  const form = useForm({
    initialValues: { name: '', displayName: '', authority: '', clientId: '', clientSecret: '', scopes: 'openid, email, profile', jit: true },
    validate: {
      name: (value) => (value.trim() ? null : 'Required'),
      authority: (value) => (/^https?:\/\//.test(value) ? null : 'Enter a valid issuer URL'),
      clientId: (value) => (value.trim() ? null : 'Required'),
    },
  });

  const mutation = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.providers.createProvider({
        name: values.name,
        displayName: values.displayName || undefined,
        authority: values.authority,
        clientId: values.clientId,
        clientSecret: values.clientSecret || undefined,
        scopes: values.scopes.split(',').map((scope) => scope.trim()).filter(Boolean),
        jitProvisioningEnabled: values.jit,
      }),
    onSuccess: (provider) => {
      notifications.show({ message: `Added ${provider.displayName || provider.name}`, color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['providers'] });
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard provider draft?');
  return (
    <Modal opened {...draft.modal} title="Add identity provider" centered size="lg">
      <form onSubmit={form.onSubmit((values) => mutation.mutate(values))}>
        <Stack gap="md">
          <TextInput data-autofocus label="Name" placeholder="google-workspace" required {...form.getInputProps('name')} />
          <TextInput label="Display name" placeholder="Google Workspace" {...form.getInputProps('displayName')} />
          <TextInput label="Issuer / authority" placeholder="https://accounts.google.com" required {...form.getInputProps('authority')} />
          <TextInput label="Client ID" required {...form.getInputProps('clientId')} />
          <PasswordInput label="Client secret" {...form.getInputProps('clientSecret')} />
          <TextInput label="Scopes" description="Comma-separated" {...form.getInputProps('scopes')} />
          <Switch label="Create accounts at first sign-in"
            description="Just-in-time (JIT) provisioning creates a local account when someone first signs in with this provider."
            {...form.getInputProps('jit', { type: 'checkbox' })} />
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={mutation.isPending}>
              Add provider
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}
