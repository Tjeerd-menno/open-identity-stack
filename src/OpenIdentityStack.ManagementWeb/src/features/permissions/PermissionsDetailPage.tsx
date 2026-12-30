import { DetailPlaceholder, RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import { SectionTabs } from '@/components/SectionTabs';
import { Anchor, Badge, Box, Button, Checkbox, Code, Flex, Group, Select, SimpleGrid, Stack, Tabs, Text, TextInput, Textarea } from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useRef, useState } from 'react';
import { Link, useParams } from 'react-router';
import type {
  DelegatedMaintainer,
  PrincipalType,
  RegisteredApplication,
  RegisteredApplicationPermission,
} from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { DataTable, type Column } from '@/components/DataTable';
import { BackLink, DetailError, DetailHeader, ErrorState, MetaStrip, SectionCard, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { applicationPermissionsAdmin, applicationPermissionsRead, applicationPermissionsWrite, auditLogsRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { useSyncedForm } from '@/lib/use-synced-form';
import { FormConflict } from '@/components/FormConflict';
import { UnsavedChanges, UnsavedChangesGroup } from '@/components/UnsavedChanges';

import { PrincipalSearch } from './PrincipalSearch';
import { useCanReadOwner, useOwner, validOwnerId } from './useOwner';

function CurrentOwner({ app }: { app: RegisteredApplication }) {
  const { canRead, lookup } = useOwner(app.ownerType, app.ownerId);
  return <span style={{ overflowWrap: 'anywhere' }}>
    {canRead && lookup.isSuccess && <><bdi>{lookup.data}</bdi> · </>}{app.ownerType}
    <Text component="span" display="block" fw={400} c="dimmed" size="xs" className="mw-mono"
      style={{ userSelect: 'all' }}>{app.ownerId}</Text>
    {canRead && lookup.isError && <Text component="span" display="block" size="sm">
      <span role="alert">Could not load the owner’s name.</span>{' '}
      <Button variant="subtle" size="xs" loading={lookup.isFetching} onClick={() => void lookup.refetch()}>
        Retry owner lookup
      </Button>
    </Text>}
  </span>;
}

export function PermissionsDetailPage() {
  const { registrationId = '' } = useParams();
  const auth = useAuth();
  const queryClient = useQueryClient();
  // Registry maintenance (edit, add permission) needs application-permissions:write; ownership
  // transfer and maintainer management are guarded by application-permissions:admin.
  const canWrite = hasPermission(auth.permissions, applicationPermissionsWrite);
  const canReview = hasPermission(auth.permissions, applicationPermissionsRead);
  const canAdmin = hasPermission(auth.permissions, applicationPermissionsAdmin);

  const [addPermissionOpened, addPermissionControls] = useDisclosure(false);
  const [reviewOpened, reviewControls] = useDisclosure(false);

  const query = useQuery({
    queryKey: ['application-permission', registrationId],
    queryFn: () => api.applicationPermissions.getRegisteredApplication(registrationId),
  });

  const invalidate = () => {
    void queryClient.invalidateQueries({ queryKey: ['application-permission', registrationId] });
    void queryClient.invalidateQueries({ queryKey: ['application-permissions'] });
  };

  const lifecycle = useMutation({
    mutationFn: ({ app, acknowledgeDependencies }: { app: RegisteredApplication; acknowledgeDependencies: boolean }) =>
      api.applicationPermissions.changeApplicationLifecycle(app.id, {
        status: app.status === 'Disabled' ? 'Active' : 'Disabled',
        acknowledgeDependencies,
        concurrencyToken: app.concurrencyToken,
      }),
    onSuccess: () => {
      notifications.show({ message: 'Application updated', color: 'green' });
      reviewControls.close();
      invalidate();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (query.isLoading) {
    return <DetailPlaceholder title="Declared permissions" meta={2} tabs={canAdmin ? 5 : 3} rows={5} columns={3} />;
  }
  if (query.isError || !query.data) {
    return <DetailError title="Permission registration" back="Back to application permissions" to="/application-permissions"
      message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />;
  }

  const app = query.data;

  return (
    <div>
      <BackLink label="Back to application permissions" to="/application-permissions" />
      <DetailHeader
        icon="list-checks"
        title={app.displayName}
        tabLabel={`${app.displayName} · Application permissions`}
        description={app.applicationIdentifier}
        badge={<StatusBadge status={app.status} />}
        actions={<LifecycleAction app={app} canWrite={canWrite && canReview} isPending={lifecycle.isPending}
          onToggle={() => app.status === 'Disabled' ? lifecycle.mutate({ app, acknowledgeDependencies: false }) : reviewControls.open()} />}
      />
      {canWrite && canReview && reviewOpened && app.status !== 'Disabled' && (
        <DisableReview key={`${app.id}/${app.concurrencyToken}`} app={app} pending={lifecycle.isPending}
          onConfirm={(acknowledgeDependencies) => lifecycle.mutate({ app, acknowledgeDependencies })} onClose={reviewControls.close} />
      )}

      <MetaStrip
        items={[
          { label: 'Owner', value: <CurrentOwner app={app} /> },
          { label: 'Manifest', value: app.manifestVersion ?? '—' },
        ]}
      />

      <PermissionsDetailTabs
        app={app}
        registrationId={registrationId}
        canWrite={canWrite}
        canAdmin={canAdmin}
        addPermissionOpened={addPermissionOpened}
        onOpenAddPermission={addPermissionControls.open}
        onCloseAddPermission={addPermissionControls.close}
        onChanged={invalidate}
      />
    </div>
  );
}

function LifecycleAction({ app, canWrite, isPending, onToggle }: { app: RegisteredApplication; canWrite: boolean; isPending: boolean; onToggle: () => void }) {
  if (!canWrite) return undefined;

  const isDisabled = app.status === 'Disabled';
  return (
    <Button
      variant="default"
      loading={isPending}
      leftSection={<Icon name={isDisabled ? 'power' : 'ban'} size={16} />}
      onClick={onToggle}
    >
      {isDisabled ? 'Enable' : 'Disable'}
    </Button>
  );
}

function DisableReview({ app, pending, onConfirm, onClose }: {
  app: RegisteredApplication;
  pending: boolean;
  onConfirm: (acknowledged: boolean) => void;
  onClose: () => void;
}) {
  const dependencies = useQuery({
    queryKey: ['application-permission', app.id, 'dependencies', app.concurrencyToken],
    queryFn: async ({ signal }) => {
      const results = [];
      const batchSize = 4;
      for (let start = 0; start < app.permissions.length; start += batchSize) {
        signal.throwIfAborted();
        const batch = app.permissions.slice(start, start + batchSize);
        results.push(...await Promise.all(batch.map(async (permission) => ({
          key: permission.fullPermissionKey,
          roles: await api.applicationPermissions.getPermissionDependencies(permission.id),
        }))));
      }
      return results;
    },
    retry: false,
    gcTime: 0,
  });
  const [reviewed, setReviewed] = useState<typeof dependencies.data>();
  const acknowledged = !!reviewed && reviewed === dependencies.data;
  return (
    <Modal opened title={`Disable ${app.displayName}?`} onClose={onClose} centered>
      <Stack>
        <Text>Review which roles depend on permissions from {app.applicationIdentifier}.</Text>
        {dependencies.isError ? (
          <ErrorState message={getApiErrorMessage(dependencies.error)} onRetry={() => void dependencies.refetch()} />
        ) : dependencies.isFetching || !dependencies.data ? (
          <Text role="status">Checking role dependencies…</Text>
        ) : (
          <>
            {dependencies.data.length === 0 && <Text>No permissions declared.</Text>}
            {dependencies.data.map(({ key, roles }) => (
              <Box key={key}>
                <Text fw={600} size="sm" className="mw-mono">{key}</Text>
                <Text size="sm">{roles.map((role) =>
                  `${role.dependentName || role.dependentId}${role.isActive === false ? ' (inactive)' : ''}`
                ).join(', ') || 'No dependent roles'}</Text>
              </Box>
            ))}
            <Checkbox label="I reviewed the impact on these permissions and roles." checked={acknowledged}
              onChange={(event) => setReviewed(event.currentTarget.checked ? dependencies.data : undefined)} />
          </>
        )}
        <Group justify="flex-end">
          <Button variant="default" disabled={pending} onClick={onClose}>Cancel</Button>
          <Button color="red" loading={pending} disabled={!acknowledged || !dependencies.isSuccess || dependencies.isFetching}
            onClick={() => onConfirm(acknowledged)}>Disable registration</Button>
        </Group>
      </Stack>
    </Modal>
  );
}

function PermissionsDetailTabs({
  app,
  registrationId,
  canWrite,
  canAdmin,
  addPermissionOpened,
  onOpenAddPermission,
  onCloseAddPermission,
  onChanged,
}: {
  app: RegisteredApplication;
  registrationId: string;
  canWrite: boolean;
  canAdmin: boolean;
  addPermissionOpened: boolean;
  onOpenAddPermission: () => void;
  onCloseAddPermission: () => void;
  onChanged: () => void;
}) {
  return (
    <UnsavedChangesGroup key={app.id}>
      <SectionTabs label="Permission section" sections={[
        { value: 'permissions', label: `Permissions (${app.permissions.length})` },
        { value: 'maintainers', label: `Maintainers (${app.maintainers.length})` },
        { value: 'settings', label: 'Settings' },
        ...(canAdmin ? [{ value: 'history', label: 'Removed permissions' }, { value: 'diagnostics', label: 'Diagnostics' }] : []),
      ]}>
        <Tabs.Panel value="permissions"><DeclaredPermissionsPanel app={app} canWrite={canWrite} onAdd={onOpenAddPermission} /></Tabs.Panel>
        <Tabs.Panel value="maintainers" keepMounted>
          <MaintainersPanel
            app={app}
            canAdmin={canAdmin}
            onChanged={onChanged}
          />
        </Tabs.Panel>
        <Tabs.Panel value="settings" keepMounted><PermissionSettingsPanel app={app} canWrite={canWrite} canAdmin={canAdmin} onChanged={onChanged} /></Tabs.Panel>
        {canAdmin && (
          <Tabs.Panel value="history">
            <PermissionHistoryPanel registrationId={registrationId} applicationIdentifier={app.applicationIdentifier} />
          </Tabs.Panel>
        )}
        {canAdmin && <Tabs.Panel value="diagnostics"><PermissionDiagnosticsPanel /></Tabs.Panel>}
      </SectionTabs>
      {addPermissionOpened && <AddPermissionModal app={app} onChanged={onChanged} onClose={onCloseAddPermission} />}
    </UnsavedChangesGroup>
  );
}

function RegistrationSettings({ app, canWrite, onSaved }: { app: RegisteredApplication; canWrite: boolean; onSaved: () => void }) {
  const form = useForm({
    initialValues: {
      displayName: app.displayName,
      description: app.description ?? '',
      manifestBaseUrl: app.manifestBaseUrl ?? '',
    },
    validate: { displayName: (value) => (value.trim() ? null : 'Required') },
  });

  const conflict = useSyncedForm(
    form,
    {
      displayName: app.displayName,
      description: app.description ?? '',
      manifestBaseUrl: app.manifestBaseUrl ?? '',
    },
    app.id
  );

  const save = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.applicationPermissions.updateRegisteredApplication(app.id, {
        displayName: values.displayName,
        description: values.description || null,
        manifestBaseUrl: values.manifestBaseUrl || null,
        concurrencyToken: app.concurrencyToken,
      }),
    onSuccess: (_, values) => {
      form.resetDirty(values);
      notifications.show({ message: 'Application updated', color: 'green' });
      onSaved();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <SectionCard title="General">
      {canWrite && form.isDirty() && <UnsavedChanges subject="registration" />}
      <form onSubmit={form.onSubmit((values) => { if (canWrite && !conflict) save.mutate(values); })}>
        <Stack gap="md">
          <FormConflict conflict={conflict} />
          <TextInput label="Display name" disabled={!canWrite} {...form.getInputProps('displayName')} />
          <Textarea label="Description" autosize minRows={2} disabled={!canWrite} {...form.getInputProps('description')} />
          <TextInput
            label="Manifest base URL"
            placeholder="https://api.example.com"
            disabled={!canWrite}
            {...form.getInputProps('manifestBaseUrl')}
          />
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

function DeclaredPermissionsPanel({ app, canWrite, onAdd }: { app: RegisteredApplication; canWrite: boolean; onAdd: () => void }) {
  const columns: Column<RegisteredApplicationPermission>[] = [
    {
      key: 'key',
      header: 'Permission',
      render: (permission) => <Text className="mw-mono" fw={600} size="sm">{permission.fullPermissionKey}</Text>,
    },
    {
      key: 'name',
      header: 'Display name',
      render: (permission) => <Text size="sm">{permission.displayName ?? '—'}</Text>,
    },
    {
      key: 'category',
      header: 'Category',
      render: (permission) => permission.category
        ? <Text size="sm">{permission.category}</Text>
        : <Text c="dimmed" size="sm">—</Text>,
    },
  ];

  return (
    <SectionCard
      title="Declared permissions"
      right={canWrite ? <Button size="xs" leftSection={<Icon name="plus" size={14} />} onClick={onAdd}>Add permission</Button> : undefined}
    >
      {app.description && <Text c="dimmed" mb="md" size="sm">{app.description}</Text>}
      <DataTable
        unframed
        columns={columns}
        rows={app.permissions}
        getRowKey={(permission) => permission.id}
        emptyIcon="list-checks"
        emptyTitle="No permissions declared"
        minWidth={560}
      />
    </SectionCard>
  );
}

function MaintainersPanel({
  app,
  canAdmin,
  onChanged,
}: {
  app: RegisteredApplication;
  canAdmin: boolean;
  onChanged: () => void;
}) {
  const [removing, setRemoving] = useState<DelegatedMaintainer>();
  const columns: Column<DelegatedMaintainer>[] = [
    {
      key: 'principal',
      header: 'Principal',
      render: (maintainer) => <Text className="mw-mono" size="sm">{maintainer.principalId}</Text>,
    },
    {
      key: 'type',
      header: 'Type',
      render: (maintainer) => <Text size="sm">{maintainer.principalType}</Text>,
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 110,
      render: (maintainer) => canAdmin ? (
        <Button
          color="red"
          size="xs"
          variant="subtle"
          aria-label={`Remove maintainer ${maintainer.principalType} ${maintainer.principalId}`}
          onClick={() => setRemoving(maintainer)}
        >
          Remove
        </Button>
      ) : null,
    },
  ];

  return (
    <Stack gap="lg">
      <SectionCard title="Delegated maintainers" description="Principals allowed to manage this application's permission manifest.">
        <Box mb={app.maintainers.length === 0 ? 0 : 'md'}>
          <Text c="dimmed" size="xs">
            Owner: <CurrentOwner app={app} />
          </Text>
        </Box>
        {app.maintainers.length === 0 ? (
          <Text c="dimmed" size="sm">No delegated maintainers. The owner manages this application.</Text>
        ) : (
          <DataTable columns={columns} rows={app.maintainers} getRowKey={(maintainer) => maintainer.id} minWidth={400} />
        )}
      </SectionCard>
      {canAdmin && <AddMaintainerCard app={app} onChanged={onChanged} />}
      {canAdmin && removing && <MaintainerReview app={app} target={removing} remove
        onClose={() => setRemoving(undefined)} onChanged={onChanged} />}
    </Stack>
  );
}

function PermissionSettingsPanel({
  app,
  canWrite,
  canAdmin,
  onChanged,
}: {
  app: RegisteredApplication;
  canWrite: boolean;
  canAdmin: boolean;
  onChanged: () => void;
}) {
  return (
    <Stack gap="lg">
      <RegistrationSettings app={app} canWrite={canWrite} onSaved={onChanged} />
      {canAdmin && <TransferOwnershipCard key={`${app.id}/${app.concurrencyToken}`} app={app} onChanged={onChanged} />}
    </Stack>
  );
}

type MaintainerTarget = Pick<DelegatedMaintainer, 'principalType' | 'principalId'>;

function MaintainerIdentity({ target, owner }: { target: MaintainerTarget; owner: ReturnType<typeof useOwner> }) {
  const { principalType, principalId } = target;
  const { canRead, lookup } = owner;
  return <>
    <Box>
      {canRead && lookup.isSuccess && <Text fw={600}><bdi>{lookup.data}</bdi></Text>}
      <Text>{principalType} · {principalId}</Text>
    </Box>
    {!canRead ? <Text role="alert">You can’t look up this {principalType.toLowerCase()}. Verify the ID independently before continuing.</Text>
      : lookup.isError ? <ErrorState title="Could not verify the maintainer" message={getApiErrorMessage(lookup.error)} onRetry={() => void lookup.refetch()} />
      : lookup.isPending && <Text role="status">Verifying the maintainer…</Text>}
  </>;
}

function MaintainerReview({ app, target, remove = false, onClose, onChanged }: {
  app: RegisteredApplication;
  target: MaintainerTarget;
  remove?: boolean;
  onClose: () => void;
  onChanged: () => void;
}) {
  const { principalType, principalId } = target;
  const owner = useOwner(principalType, principalId);
  const { canRead, lookup } = owner;
  const change = useMutation({
    mutationFn: async () => {
      if (remove) await api.applicationPermissions.removeDelegatedMaintainer(app.id, principalId, app.concurrencyToken);
      else await api.applicationPermissions.addDelegatedMaintainer(app.id, { principalType, principalId, concurrencyToken: app.concurrencyToken });
    },
    onSuccess: () => {
      notifications.show({ message: remove ? 'Maintainer removed' : 'Maintainer added', color: 'green' });
      onClose();
      onChanged();
    },
  });
  const action = remove ? 'Remove maintainer' : 'Add maintainer';
  return <Modal opened title={`${action} ${remove ? 'from' : 'to'} ${app.displayName}?`} centered
    onClose={() => { if (!change.isPending) onClose(); }}>
    <Stack style={{ overflowWrap: 'anywhere' }}>
      <MaintainerIdentity target={target} owner={owner} />
      <Text>{remove ? 'This removes delegated access to manage' : 'This grants access to manage'} the permission manifest for <bdi>{app.applicationIdentifier}</bdi>.</Text>
      {change.isError && <Text role="alert" c="red">{getApiErrorMessage(change.error)}</Text>}
      <Group justify="flex-end">
        <Button variant="default" disabled={change.isPending} onClick={onClose}>Cancel</Button>
        <Button color={remove ? 'red' : undefined} disabled={canRead && !lookup.isSuccess && !(remove && lookup.isError)}
          loading={change.isPending} onClick={() => change.mutate()}>
          {canRead && lookup.isSuccess ? action : remove ? 'Remove by ID' : 'Add by ID'}
        </Button>
      </Group>
    </Stack>
  </Modal>;
}

function AddMaintainerCard({ app, onChanged }: { app: RegisteredApplication; onChanged: () => void }) {
  const [review, controls] = useDisclosure(false);
  const form = useForm({
    initialValues: { principalId: '', principalType: 'User' as PrincipalType },
    validate: { principalId: (value) => validOwnerId(value.trim()) ? null : 'Enter a maintainer ID in UUID format.' },
  });
  const canRead = useCanReadOwner(form.values.principalType);

  return (
    <SectionCard title="Add maintainer" description={canRead ? 'Choose a result or paste the maintainer’s ID.'
      : 'You can’t search this directory. Verify the maintainer’s ID independently.'}>
      <form onSubmit={form.onSubmit(controls.open)}>
        <SimpleGrid cols={{ base: 1, xs: 2 }} mb="sm" spacing="sm">
          <Select
            label="Maintainer type"
            data={['User', 'Group']}
            allowDeselect={false}
            value={form.values.principalType}
            onChange={(value) => {
              if (value && value !== form.values.principalType) form.setValues({ principalType: value as PrincipalType, principalId: '' });
            }}
          />
          {canRead && <PrincipalSearch key={form.values.principalType} type={form.values.principalType} selectedId={form.values.principalId}
            onSelect={id => form.setFieldValue('principalId', id)} />}
        </SimpleGrid>
        <Flex direction={{ base: 'column', sm: 'row' }} align={{ base: 'stretch', sm: 'flex-end' }} gap="sm">
          <TextInput label="Maintainer ID" placeholder="User or group ID" style={{ flex: 1 }} {...form.getInputProps('principalId')} />
          <Button type="submit" leftSection={<Icon name="plus" size={14} />}>
            Review maintainer
          </Button>
        </Flex>
      </form>
      {review && <MaintainerReview app={app} target={{ ...form.values, principalId: form.values.principalId.trim() }}
        onClose={controls.close} onChanged={() => { form.reset(); onChanged(); }} />}
    </SectionCard>
  );
}

function TransferOwnershipCard({ app, onChanged }: { app: RegisteredApplication; onChanged: () => void }) {
  const [reviewOpened, reviewControls] = useDisclosure(false);
  const form = useForm({
    initialValues: { ownerId: '', ownerType: 'User' as PrincipalType },
    validate: {
      ownerId: (value, values) => {
        if (!validOwnerId(value.trim())) return 'Enter a user or group ID in UUID format.';
        return app.ownerType === values.ownerType && app.ownerId.toLowerCase() === value.trim().toLowerCase()
          ? 'Choose a different owner.' : null;
      },
    },
  });
  const destination = form.values.ownerId.trim();
  const { canRead, lookup } = useOwner(form.values.ownerType, destination, reviewOpened);
  const ready = !canRead || (lookup.isSuccess && !lookup.isFetching);

  const transfer = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.applicationPermissions.transferApplicationOwnership(app.id, {
        ownerId: values.ownerId.trim(),
        ownerType: values.ownerType,
        concurrencyToken: app.concurrencyToken,
      }),
    onSuccess: () => {
      notifications.show({ message: 'Ownership transferred', color: 'green' });
      reviewControls.close();
      form.reset();
      onChanged();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <SectionCard
      title="Transfer ownership"
      description={canRead ? 'Choose a result or paste the new owner’s ID.'
        : 'You can’t search this directory. Verify the new owner’s ID independently.'}
      danger
    >
      <form onSubmit={form.onSubmit(() => { transfer.reset(); reviewControls.open(); })}>
        <SimpleGrid cols={{ base: 1, xs: 2 }} mb="sm" spacing="sm">
          <Select
            label="New owner type"
            data={['User', 'Group']}
            allowDeselect={false}
            value={form.values.ownerType}
            onChange={(value) => {
              if (value && value !== form.values.ownerType) form.setValues({ ownerType: value as PrincipalType, ownerId: '' });
            }}
          />
          {canRead && <PrincipalSearch key={form.values.ownerType} type={form.values.ownerType} selectedId={form.values.ownerId}
            onSelect={id => form.setFieldValue('ownerId', id)} />}
        </SimpleGrid>
        <Flex direction={{ base: 'column', sm: 'row' }} align={{ base: 'stretch', sm: 'flex-end' }} gap="sm">
          <TextInput label="New owner ID" placeholder="User or group UUID" style={{ flex: 1 }} {...form.getInputProps('ownerId')} />
          <Button type="submit" color="red" variant="light" loading={transfer.isPending}>
            Review transfer
          </Button>
        </Flex>
      </form>
      <Modal opened={reviewOpened} title={`Transfer ownership of ${app.displayName}?`} onClose={reviewControls.close} centered>
        <Stack>
          <SimpleGrid cols={{ base: 1, sm: 2 }} style={{ overflowWrap: 'anywhere' }}>
            <Box><Text fw={600}>Current owner</Text><Text><CurrentOwner app={app} /></Text></Box>
            <Box><Text fw={600}>New owner</Text>
              {canRead && lookup.data && <Text><bdi>{lookup.data}</bdi></Text>}
              <Text>{form.values.ownerType} · {destination}</Text>
            </Box>
          </SimpleGrid>
          {!canRead ? (
            <Text role="alert"><strong>Unverified destination.</strong> You cannot look up this {form.values.ownerType.toLowerCase()}. Verify the ID independently before transferring.</Text>
          ) : lookup.isError ? (
            <ErrorState title="Could not verify the new owner" message={getApiErrorMessage(lookup.error)} onRetry={() => void lookup.refetch()} />
          ) : !ready && <Text role="status">Verifying the new owner…</Text>}
          <Text>The current owner will lose their owner rights for {app.applicationIdentifier}.</Text>
          <Group justify="flex-end">
            <Button variant="default" disabled={transfer.isPending} onClick={reviewControls.close}>Cancel</Button>
            <Button color="red" loading={transfer.isPending} disabled={!ready} onClick={() => transfer.mutate(form.values)}>
              {canRead ? 'Transfer ownership' : 'Transfer to unverified ID'}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </SectionCard>
  );
}

function AddPermissionModal({ app, onChanged, onClose }: { app: RegisteredApplication; onChanged: () => void; onClose: () => void }) {
  const form = useForm({
    initialValues: { permissionKey: '', displayName: '', description: '', category: '' },
    validate: {
      permissionKey: (value) => /^[a-z][a-z0-9-]{1,62}:[a-z][a-z0-9-]{1,62}$/.test(value.trim())
        ? null : 'Enter a resource and action separated by a colon, for example reports:read.',
      displayName: (value) => (value.trim() ? null : 'Required'),
    },
  });

  const add = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.applicationPermissions.addApplicationPermission(app.id, {
        permissionKey: values.permissionKey.trim(),
        displayName: values.displayName.trim(),
        description: values.description || null,
        category: values.category || null,
        concurrencyToken: app.concurrencyToken,
      }),
    onSuccess: () => {
      notifications.show({ message: 'Permission added', color: 'green' });
      onChanged();
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard permission draft?');
  const lastField = useRef<HTMLInputElement | HTMLTextAreaElement>(null);
  const dismiss = () => {
    // The confirmation restores its opener, which can be the backdrop after a pointer click.
    if (form.isDirty()) lastField.current?.focus({ preventScroll: true });
    draft.modal.onClose();
  };
  return (
    <Modal opened onClose={dismiss} title="Add permission" centered withCloseButton={!add.isPending}
      closeOnEscape={!add.isPending && draft.modal.closeOnEscape} closeOnClickOutside={!add.isPending}>
      <form onSubmit={form.onSubmit((values) => add.mutate(values))} onFocusCapture={({ target }) => {
        if (target instanceof HTMLInputElement || target instanceof HTMLTextAreaElement) lastField.current = target;
      }}>
        <Stack gap="md">
          <TextInput label="Permission key" placeholder="reports:read" required
            description="Use resource:action. Each part starts with a lowercase letter and contains 2–63 lowercase letters, digits or hyphens."
            {...form.getInputProps('permissionKey')} />
          <TextInput label="Display name" placeholder="Read reports" required {...form.getInputProps('displayName')} />
          <Textarea label="Description" autosize minRows={2} {...form.getInputProps('description')} />
          <TextInput label="Category" placeholder="Reporting" {...form.getInputProps('category')} />
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={dismiss} disabled={add.isPending}>
              Cancel
            </Button>
            <Button type="submit" loading={add.isPending}>
              Add permission
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}

function PermissionHistoryPanel({
  registrationId,
  applicationIdentifier,
}: {
  registrationId: string;
  applicationIdentifier: string;
}) {
  const canAudit = hasPermission(useAuth().permissions, auditLogsRead);
  // applicationIdentifier is the slug (e.g. "patient-api"), not the GUID; the endpoint
  // filters by RegisteredApplication.ApplicationIdentifier.
  const query = useQuery({
    queryKey: ['application-permission', registrationId, 'history'],
    queryFn: () => api.applicationPermissions.getApplicationPermissionHistory({ applicationIdentifier }),
  });
  if (query.isError) {
    return <ErrorState message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />;
  }
  const removed = query.data?.removedPermissions ?? [];

  return (
    <SectionCard title="Removed permissions" right={canAudit &&
      <Anchor component={Link} to={`/audit-entries?entityId=${encodeURIComponent(registrationId)}`}>View registration audit</Anchor>}>
      {query.isPending ? <RowPlaceholders rows={3} columns={2} /> : removed.length === 0 ? (
        <Text c="dimmed" size="sm">No removed permissions on record.</Text>
      ) : (
        <Stack gap="xs">
          {removed.map((entry) => (
            <Group key={entry.id ?? entry.fullPermissionKey} justify="space-between" wrap="nowrap" gap="md">
              <Text className="mw-mono" size="sm">{entry.fullPermissionKey}</Text>
              {entry.removedAt && (
                <Text c="dimmed" size="xs" style={{ whiteSpace: 'nowrap' }}>
                  Removed {new Date(entry.removedAt).toLocaleDateString()}
                </Text>
              )}
            </Group>
          ))}
        </Stack>
      )}
    </SectionCard>
  );
}

function PermissionDiagnosticsPanel() {
  const query = useQuery({
    queryKey: ['application-permission', 'diagnostics'],
    queryFn: () => api.applicationPermissions.getApplicationPermissionDiagnostics(),
  });
  if (query.isError) {
    return <ErrorState message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />;
  }
  const issues = query.data?.issues ?? [];

  return (
    <SectionCard
      title="Diagnostics"
      description="Role assignments that reference permissions no longer declared by any registered application."
    >
      {query.isPending ? <RowPlaceholders rows={3} columns={3} /> : issues.length === 0 ? (
        <Text c="dimmed" size="sm">No diagnostic issues found.</Text>
      ) : (
        <Stack gap="xs">
          {issues.map((issue) => (
            <Group key={JSON.stringify([issue.fullPermissionKey, issue.roleName, issue.issueType])} gap="sm" wrap="nowrap">
              <Badge color="red" variant="light">{issue.issueType ?? 'Unknown'}</Badge>
              <Code>{issue.fullPermissionKey}</Code>
              {issue.roleName && <Text c="dimmed" size="sm">in {issue.roleName}</Text>}
            </Group>
          ))}
        </Stack>
      )}
    </SectionCard>
  );
}
