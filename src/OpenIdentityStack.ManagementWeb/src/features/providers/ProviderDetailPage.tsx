import { DetailPlaceholder } from '@/components/Loading';
import { ProviderIdentityInventory } from './ProviderIdentityInventory';
import { Button, CopyButton, Group, PasswordInput, Stack, Switch, Tabs, Text, TextInput } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { Navigate, useParams } from 'react-router';
import type { Provider } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { ConfirmModal } from '@/components/ConfirmModal';
import { BackLink, DetailError, DetailHeader, FieldRow, MetaStrip, SectionCard, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { providersDelete, providersWrite, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { getOidcAuthority } from '@/lib/runtime-config';
import { formatDateTime } from '@/lib/format';
import { useSyncedForm } from '@/lib/use-synced-form';
import { FormConflict } from '@/components/FormConflict';
import { UnsavedChanges } from '@/components/UnsavedChanges';
import { useProviderStatus } from './use-provider-status';

export function ProviderDetailPage() {
  const { providerId = '' } = useParams();
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, providersWrite);
  // Deletion is authorized with providers:delete, independent of providers:write.
  const canDelete = hasPermission(auth.permissions, providersDelete);
  const [confirmDeleteOpened, confirmDeleteControls] = useDisclosure(false);
  const [confirmEmailTrustWithdrawalOpened, confirmEmailTrustWithdrawalControls] = useDisclosure(false);

  const providerQuery = useQuery({ queryKey: ['provider', providerId], queryFn: () => api.providers.getProvider(providerId) });

  const invalidate = () => {
    void queryClient.invalidateQueries({ queryKey: ['provider', providerId] });
    void queryClient.invalidateQueries({ queryKey: ['providers'] });
  };

  const toggle = useProviderStatus();

  const setJit = useMutation({
    mutationFn: (enabled: boolean) => api.providers.updateProvider(providerId, { jitProvisioningEnabled: enabled }),
    onSuccess: () => {
      notifications.show({ message: 'Provider updated', color: 'green' });
      invalidate();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const remove = useMutation({
    mutationFn: () => api.providers.deleteProvider(providerId),
    onSuccess: () => {
      notifications.show({ message: 'Provider deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['providers'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const setEmailTrust = useMutation({
    mutationFn: (trusted: boolean) => api.providers.setEmailVerificationTrust(providerId, trusted),
    onSuccess: () => {
      notifications.show({ message: 'Email verification trust updated', color: 'green' });
      confirmEmailTrustWithdrawalControls.close();
      invalidate();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (remove.isSuccess) return <Navigate to="/providers" replace />;
  if (providerQuery.isLoading) {
    return <DetailPlaceholder title="Connection" meta={2} tabs={2} rows={4} />;
  }
  if (providerQuery.isError || !providerQuery.data) {
    return <DetailError title="Provider details" back="Back to identity providers" to="/providers"
      message={getApiErrorMessage(providerQuery.error)} onRetry={() => void providerQuery.refetch()} />;
  }

  const provider = providerQuery.data;

  return (
    <div>
      <ProviderDetailContent
        provider={provider}
        providerId={providerId}
        canWrite={canWrite}
        canDelete={canDelete}
        canReadUsers={hasPermission(auth.permissions, usersRead)}
        togglePending={toggle.isPending}
        onToggle={() => toggle.request(provider)}
        onSave={invalidate}
        trustPending={setEmailTrust.isPending}
        trustedEmailChange={(trusted) => setEmailTrust.mutate(trusted)}
        onOpenTrustWithdrawal={confirmEmailTrustWithdrawalControls.open}
        jitPending={setJit.isPending}
        onJitChange={(enabled) => setJit.mutate(enabled)}
        onDelete={confirmDeleteControls.open}
      />

      {canWrite && <ConfirmModal {...toggle.confirmDisable} />}
      <ProviderConfirmationModals
        providerName={provider.displayName || provider.name}
        trustWithdrawalOpened={confirmEmailTrustWithdrawalOpened}
        deleteOpened={confirmDeleteOpened}
        trustPending={setEmailTrust.isPending}
        deletePending={remove.isPending}
        onWithdrawTrust={() => setEmailTrust.mutate(false)}
        onCloseTrustWithdrawal={confirmEmailTrustWithdrawalControls.close}
        onDelete={() => remove.mutate()}
        onCloseDelete={confirmDeleteControls.close}
      />
    </div>
  );
}

function ProviderDetailContent({
  provider,
  providerId,
  canWrite,
  canDelete,
  canReadUsers,
  togglePending,
  onToggle,
  onSave,
  trustPending,
  trustedEmailChange,
  onOpenTrustWithdrawal,
  jitPending,
  onJitChange,
  onDelete,
}: {
  provider: Provider;
  providerId: string;
  canWrite: boolean;
  canDelete: boolean;
  canReadUsers: boolean;
  togglePending: boolean;
  onToggle: () => void;
  onSave: () => void;
  trustPending: boolean;
  trustedEmailChange: (trusted: boolean) => void;
  onOpenTrustWithdrawal: () => void;
  jitPending: boolean;
  onJitChange: (enabled: boolean) => void;
  onDelete: () => void;
}) {
  return (
    <>
      <BackLink label="Back to identity providers" to="/providers" />
      <DetailHeader
        icon="globe"
        title={provider.displayName || provider.name}
        tabLabel={`${provider.displayName || provider.name} · Provider`}
        description={provider.authority}
        badge={<StatusBadge status={provider.status} />}
        actions={canWrite ? <Button variant="default" loading={togglePending} leftSection={<Icon name={provider.status === 'Disabled' ? 'power' : 'ban'} size={16} />} onClick={onToggle}>{provider.status === 'Disabled' ? 'Enable provider' : 'Disable provider'}</Button> : undefined}
      />
      <MetaStrip
        items={[
          { label: 'Create accounts at first sign-in', value: provider.jitProvisioningEnabled ? 'On' : 'Off' },
          { label: 'Scopes', value: provider.scopes.length },
        ]}
      />
      <Tabs key={providerId} defaultValue="connection" color="blue" keepMounted={false} keepMountedMode="display-none">
        <Tabs.List mb="lg">
          <Tabs.Tab value="connection">Connection</Tabs.Tab>
          <Tabs.Tab value="settings">Settings</Tabs.Tab>
        </Tabs.List>
        <Tabs.Panel value="connection">
          <ProviderConnectionPanel provider={provider} providerId={providerId} canReadUsers={canReadUsers} />
        </Tabs.Panel>
        <Tabs.Panel value="settings" keepMounted>
          <ProviderSettingsPanel
            provider={provider}
            canWrite={canWrite}
            canDelete={canDelete}
            trustPending={trustPending}
            onTrustedEmailChange={trustedEmailChange}
            onOpenTrustWithdrawal={onOpenTrustWithdrawal}
            jitPending={jitPending}
            onJitChange={onJitChange}
            onSave={onSave}
            onDelete={onDelete}
          />
        </Tabs.Panel>
      </Tabs>
    </>
  );
}

function ProviderConnectionPanel({ provider, providerId, canReadUsers }: { provider: Provider; providerId: string; canReadUsers: boolean }) {
  const link = `${getOidcAuthority().replace(/\/$/, '')}/Account/Connections?${new URLSearchParams({ provider: provider.name })}`;
  return (
    <Stack gap="lg">
      <SectionCard title="Connection" description="Authority cannot be replaced. Register a new provider and explicitly migrate identities when changing issuer.">
        <FieldRow label="Name" value={provider.name} mono />
        <FieldRow label="Discovery authority" value={provider.authority} mono />
        <FieldRow label="Client ID" value={provider.clientId} mono />
        <FieldRow label="Created" value={formatDateTime(provider.createdAt)} last />
        {provider.status === 'Active' && <Stack mt="md" gap="xs">
          <TextInput label="Account connection link" value={link} readOnly onFocus={event => event.currentTarget.select()}
            description="Share with your organization to prefill the provider name. Users still sign in and confirm the connection." />
          <CopyButton value={link}>
            {({ copied, copy }) => <Button variant="default" w="fit-content" onClick={copy}>
              {copied ? 'Link copied' : 'Copy connection link'}
            </Button>}
          </CopyButton>
        </Stack>}
      </SectionCard>
      {canReadUsers && <ProviderIdentityInventory key={providerId} providerId={providerId} />}
      <SectionCard title="Scopes">
        <Group gap="xs">
          {provider.scopes.length === 0 ? (
            <Text c="dimmed" size="sm">No scopes configured.</Text>
          ) : (
            provider.scopes.map((scope) => <Text key={scope} className="mw-mono" size="sm">{scope}</Text>)
          )}
        </Group>
      </SectionCard>
    </Stack>
  );
}

function ProviderSettingsPanel({
  provider,
  canWrite,
  canDelete,
  trustPending,
  onTrustedEmailChange,
  onOpenTrustWithdrawal,
  jitPending,
  onJitChange,
  onSave,
  onDelete,
}: {
  provider: Provider;
  canWrite: boolean;
  canDelete: boolean;
  trustPending: boolean;
  onTrustedEmailChange: (trusted: boolean) => void;
  onOpenTrustWithdrawal: () => void;
  jitPending: boolean;
  onJitChange: (enabled: boolean) => void;
  onSave: () => void;
  onDelete: () => void;
}) {
  return (
    <Stack gap="lg">
      <ProviderConfigForm provider={provider} canWrite={canWrite} onSaved={onSave} />
      <ProviderEmailTrustCard
        provider={provider}
        canWrite={canWrite}
        isPending={trustPending}
        onChange={onTrustedEmailChange}
        onOpenWithdrawal={onOpenTrustWithdrawal}
      />
      <ProviderProvisioningCard provider={provider} canWrite={canWrite} isPending={jitPending} onChange={onJitChange} />
      {canDelete && <ProviderDangerZone onDelete={onDelete} />}
    </Stack>
  );
}

function ProviderEmailTrustCard({
  provider,
  canWrite,
  isPending,
  onChange,
  onOpenWithdrawal,
}: {
  provider: Provider;
  canWrite: boolean;
  isPending: boolean;
  onChange: (trusted: boolean) => void;
  onOpenWithdrawal: () => void;
}) {
  return (
    <SectionCard title="Email verification" description="Trust this provider's verified-email evidence. This does not permit linking existing accounts or reactivate disabled users.">
      <Switch
        label="Trust email verification"
        checked={provider.trustEmailVerification ?? false}
        disabled={!canWrite || isPending}
        onChange={(event) => event.currentTarget.checked ? onChange(true) : onOpenWithdrawal()}
      />
      <Stack gap="sm" mt="sm" maw="70ch">
        <Text size="sm">Withdrawing trust removes this provider’s email verification. Users who lose verification must sign in again to OpenIdentityStack. Their affected credentials are revoked. Independent verification stays valid.</Text>
        <Text size="sm"><strong>Existing app sessions</strong> can stay active until the app ends them or requires a new sign-in.</Text>
        <Text size="sm"><strong>Already issued tokens</strong> may still work. Offline APIs may accept existing JWTs until expiry. Check revocation or introspection policies with the API owners before withdrawing trust.</Text>
      </Stack>
    </SectionCard>
  );
}

function ProviderProvisioningCard({ provider, canWrite, isPending, onChange }: { provider: Provider; canWrite: boolean; isPending: boolean; onChange: (enabled: boolean) => void }) {
  return (
    <SectionCard title="Provisioning">
      <Group justify="space-between" wrap="nowrap">
        <div>
          <Text fw={600} size="sm">Create accounts at first sign-in</Text>
          <Text c="dimmed" size="xs">Just-in-time (JIT) provisioning creates a local account when someone first signs in with this provider.</Text>
        </div>
        <Switch
          aria-label="Create accounts at first sign-in"
          checked={provider.jitProvisioningEnabled}
          disabled={!canWrite || isPending}
          onChange={(event) => onChange(event.currentTarget.checked)}
        />
      </Group>
    </SectionCard>
  );
}

function ProviderDangerZone({ onDelete }: { onDelete: () => void }) {
  return (
    <SectionCard title="Delete provider" description="Deleting a provider prevents its users from signing in with it." danger>
      <Button color="red" variant="light" leftSection={<Icon name="trash-2" size={16} />} onClick={onDelete}>Delete provider</Button>
    </SectionCard>
  );
}

function ProviderConfirmationModals({
  providerName,
  trustWithdrawalOpened,
  deleteOpened,
  trustPending,
  deletePending,
  onWithdrawTrust,
  onCloseTrustWithdrawal,
  onDelete,
  onCloseDelete,
}: {
  providerName: string;
  trustWithdrawalOpened: boolean;
  deleteOpened: boolean;
  trustPending: boolean;
  deletePending: boolean;
  onWithdrawTrust: () => void;
  onCloseTrustWithdrawal: () => void;
  onDelete: () => void;
  onCloseDelete: () => void;
}) {
  return (
    <>
      <ConfirmModal
        opened={trustWithdrawalOpened}
        title="Withdraw email verification trust"
        message="Users who lose email verification must sign in again. This action revokes affected credentials and sessions. Restoring trust won’t restore old proofs. The provider must verify the email again at sign-in. Offline APIs may still accept issued JWTs until expiry. Check revocation or introspection policies before continuing."
        confirmLabel="Withdraw trust"
        loading={trustPending}
        onConfirm={onWithdrawTrust}
        onClose={onCloseTrustWithdrawal}
      />
      <ConfirmModal
        opened={deleteOpened}
        title="Delete provider"
        message={`Permanently delete ${providerName}? Users linked to this provider will no longer be able to sign in with it.`}
        confirmLabel="Delete provider"
        loading={deletePending}
        onConfirm={onDelete}
        onClose={onCloseDelete}
      />
    </>
  );
}

function ProviderConfigForm({ provider, canWrite, onSaved }: { provider: Provider; canWrite: boolean; onSaved: () => void }) {
  const form = useForm({
    initialValues: {
      displayName: provider.displayName ?? '',
      clientId: provider.clientId ?? '',
      clientSecret: '',
      scopes: provider.scopes.join(', '),
    },
    validate: { clientId: (value) => (value.trim() ? null : 'Required') },
  });

  const conflict = useSyncedForm(
    form,
    {
      displayName: provider.displayName ?? '',
      clientId: provider.clientId ?? '',
      clientSecret: '',
      scopes: provider.scopes.join(', '),
    },
    provider.id
  );

  const save = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.providers.updateProvider(provider.id, {
        displayName: values.displayName,
        clientId: values.clientId,
        // Only send a secret when the operator typed one — leaving it blank keeps the stored value.
        clientSecret: values.clientSecret ? values.clientSecret : undefined,
        scopes: values.scopes.split(',').map((scope) => scope.trim()).filter(Boolean),
      }),
    onSuccess: (_, values) => {
      notifications.show({ message: 'Provider updated', color: 'green' });
      if (form.getValues().clientSecret === values.clientSecret) form.setFieldValue('clientSecret', '');
      form.resetDirty({ ...values, clientSecret: '' });
      onSaved();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <SectionCard title="Configuration">
      {canWrite && form.isDirty() && <UnsavedChanges subject="provider" />}
      <form onSubmit={form.onSubmit((values) => { if (canWrite && !conflict) save.mutate(values); })}>
        <Stack gap="md">
          <FormConflict conflict={conflict} />
          <TextInput label="Display name" disabled={!canWrite} {...form.getInputProps('displayName')} />
          <TextInput label="Client ID" disabled={!canWrite} {...form.getInputProps('clientId')} />
          <PasswordInput
            label="Client secret"
            description="Leave blank to keep the current secret."
            placeholder="••••••••"
            disabled={!canWrite}
            {...form.getInputProps('clientSecret')}
          />
          <TextInput label="Scopes" description="Comma-separated" disabled={!canWrite} {...form.getInputProps('scopes')} />
          {canWrite && (
            <Group justify="flex-end">
              <Button type="submit" loading={save.isPending} disabled={!form.isDirty() || !!conflict}>
                Save changes
              </Button>
            </Group>
          )}
        </Stack>
      </form>
    </SectionCard>
  );
}
