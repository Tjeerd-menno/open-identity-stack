import { ApprovalFreshness } from '@/components/ApprovalFreshness';
import { DetailPlaceholder, RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { useDraftDismissal } from '@/components/useDraftDismissal';
import {
  Alert,
  Box,
  Button,
  Checkbox,
  Code,
  CopyButton,
  Group,
  NativeSelect,
  Stack,
  Tabs,
  Text,
  TextInput,
  Textarea,
} from '@mantine/core';
import { useForm } from '@mantine/form';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient, type UseQueryResult } from '@tanstack/react-query';
import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import { Navigate, useLocation, useParams, useSearchParams } from 'react-router';
import type { Application, ApplicationCredential, AddApplicationCertificateRequest } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { DataTable, type Column } from '@/components/DataTable';
import { ConfirmModal } from '@/components/ConfirmModal';
import { BackLink, DetailError, DetailHeader, ErrorState, FieldRow, SectionCard, StatusBadge } from '@/components/primitives';

// Non-default tabs and modals are split into separate chunks so initial detail loads stay lean.
const EditOAuthModal = lazy(() => import('./EditOAuthModal').then((m) => ({ default: m.EditOAuthModal })));
const AccessExplorer = lazy(() => import('./AccessExplorer').then((m) => ({ default: m.AccessExplorer })));
const EffectiveAccess = lazy(() => import('./EffectiveAccess'));
const ResourceAccessPanel = lazy(() => import('./ResourceAccessPanel').then((m) => ({ default: m.ResourceAccessPanel })));
const AdministrativeAccessPanel = lazy(() =>
  import('./AdministrativeAccessPanel').then((m) => ({ default: m.AdministrativeAccessPanel }))
);
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import {
  applicationsDelete,
  applicationsManageCertificates,
  applicationsManageCredentials,
  applicationsWrite,
  applicationsRead,
  applicationPermissionsRead,
  usersRead,
  groupsRead,
  rolesRead,
  systemViewMetrics,
} from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatDateTime } from '@/lib/format';
import { useSyncedForm } from '@/lib/use-synced-form';
import { FormConflict } from '@/components/FormConflict';
import { useApplicationStatus } from './use-application-status';
import { PROFILE_LABELS } from './profile-labels';
import { UnsavedChanges, UnsavedChangesGroup } from '@/components/UnsavedChanges';

function useApplicationOrigin() {
  const { permissions } = useAuth();
  const { state, search } = useLocation();
  const canViewAlert = hasPermission(permissions, systemViewMetrics) && hasPermission(permissions, applicationsRead);
  const credentialId = canViewAlert ? new URLSearchParams(search).get('credentialId') || undefined : undefined;
  const fromHealth = canViewAlert && (state?.directory?.fromHealth || credentialId);
  const back = fromHealth ? { label: 'Back to health report', to: '/identity-health' } : { label: 'Back to applications', to: '/applications' };
  return { back, credentialId };
}

export function ApplicationDetailPage() {
  const { applicationId = '' } = useParams();
  const auth = useAuth();
  const { back, credentialId } = useApplicationOrigin();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, applicationsWrite);
  // Secret/certificate add/revoke requires specific permissions independent of applications:write.
  const canManageCredentials = hasPermission(auth.permissions, applicationsManageCredentials);
  const canManageCertificates = hasPermission(auth.permissions, applicationsManageCertificates);
  const canDelete = hasPermission(auth.permissions, applicationsDelete);

  const appQuery = useQuery({
    queryKey: ['application', applicationId],
    queryFn: () => api.applications.getApplication(applicationId),
  });
  const credentialsQuery = useQuery({
    queryKey: ['application', applicationId, 'credentials'],
    queryFn: () => api.applications.listApplicationCredentials(applicationId),
  });

  const [addSecretOpened, addSecretControls] = useDisclosure(false);
  const [secretLocked, setSecretLocked] = useState(false);
  const [addCertOpened, addCertControls] = useDisclosure(false);
  const [editOAuthOpened, editOAuthControls] = useDisclosure(false);
  const [pendingRevoke, setPendingRevoke] = useState<ApplicationCredential | null>(null);
  const [confirmDelete, deleteControls] = useDisclosure(false);

  const invalidateApp = () =>
    void queryClient.invalidateQueries({ queryKey: ['application', applicationId], exact: true });


  const revokeCredential = useMutation({
    mutationFn: (credential: ApplicationCredential) => api.applications.revokeApplicationCredential(applicationId, credential.id),
    onSuccess: () => {
      notifications.show({ message: 'Credential revoked', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['application', applicationId, 'credentials'] });
      setPendingRevoke(null);
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const deleteApp = useMutation({
    mutationFn: () => api.applications.deleteApplication(applicationId),
    onSuccess: () => {
      notifications.show({ message: 'Application deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['applications'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (deleteApp.isSuccess) return <Navigate to="/applications" replace />;
  if (appQuery.isLoading) {
    return <DetailPlaceholder title="Application overview" meta={0} tabs={8} rows={6} />;
  }
  if ((appQuery.isError && !secretLocked) || !appQuery.data) {
    return <DetailError title="Application details" back={back.label} to={back.to}
      message={getApiErrorMessage(appQuery.error)} onRetry={() => void appQuery.refetch()} />;
  }

  const app = appQuery.data;

  return (
    <UnsavedChangesGroup key={applicationId} locked={secretLocked}>
      <BackLink {...back} />
      <DetailHeader
        icon={app.allowedGrantTypes.includes('client_credentials') ? 'server' : 'app-window'}
        title={app.displayName}
        tabLabel={`${app.displayName} · Application`}
        description={app.clientId}
        badge={<StatusBadge status={app.status} />}
      />

      <ApplicationDetailTabs
        app={app}
        applicationId={applicationId}
        credentialsQuery={credentialsQuery}
        credentialId={credentialId}
        canWrite={canWrite}
        canManageCredentials={canManageCredentials}
        canManageCertificates={canManageCertificates}
        canDelete={canDelete}
        onRevokeCredential={setPendingRevoke}
        onAddSecret={addSecretControls.open}
        onAddCertificate={addCertControls.open}
        onEditOAuth={editOAuthControls.open}
        onEdited={invalidateApp}
        onDelete={deleteControls.open}
      />

      {addSecretOpened && (
        <AddSecretModal
          applicationId={applicationId}
          clientId={app.clientId}
          setLocked={setSecretLocked}
          onClose={() => {
            setSecretLocked(false);
            addSecretControls.close();
          }}
        />
      )}
      {addCertOpened && (
        <AddCertificateModal
          applicationId={applicationId}
          onClose={addCertControls.close}
        />
      )}
      {editOAuthOpened && (
        <Suspense fallback={null}>
          <EditOAuthModal app={app} onSaved={invalidateApp} onClose={editOAuthControls.close} />
        </Suspense>
      )}
      <ConfirmModal
        opened={pendingRevoke !== null}
        title="Revoke credential"
        message={pendingRevoke ? `Revoke ${credentialLabel(pendingRevoke)} for ${app.clientId}? This credential will stop working immediately. Clients using it must switch to a new one.` : ''}
        confirmLabel="Revoke"
        loading={revokeCredential.isPending}
        onConfirm={() => pendingRevoke && revokeCredential.mutate(pendingRevoke)}
        onClose={() => setPendingRevoke(null)}
      />
      <ConfirmModal
        opened={confirmDelete}
        title="Delete application"
        message={`Permanently delete ${app.displayName}? Tokens issued to it will stop working.`}
        confirmLabel="Delete application"
        loading={deleteApp.isPending}
        onConfirm={() => deleteApp.mutate()}
        onClose={deleteControls.close}
      />
    </UnsavedChangesGroup>
  );
}

type ApplicationDetailTabsProps = {
  app: Application;
  applicationId: string;
  credentialsQuery: UseQueryResult<ApplicationCredential[]>;
  credentialId?: string;
  canWrite: boolean;
  canManageCredentials: boolean;
  canManageCertificates: boolean;
  canDelete: boolean;
  onRevokeCredential: (credential: ApplicationCredential) => void;
  onAddSecret: () => void;
  onAddCertificate: () => void;
  onEditOAuth: () => void;
  onEdited: () => void;
  onDelete: () => void;
};

function ApplicationDetailTabs({
  app,
  applicationId,
  credentialsQuery,
  credentialId,
  canWrite,
  canManageCredentials,
  canManageCertificates,
  canDelete,
  onRevokeCredential,
  onAddSecret,
  onAddCertificate,
  onEditOAuth,
  onEdited,
  onDelete,
}: ApplicationDetailTabsProps) {
  const { permissions } = useAuth();
  const canExplore = [applicationsRead, usersRead, groupsRead, rolesRead, applicationPermissionsRead]
    .every((permission) => hasPermission(permissions, permission));
  const [params, setParams] = useSearchParams();
  const { state } = useLocation();
  const setup = [
    { value: 'config', label: 'Overview' },
    { value: 'oauth', label: 'OAuth setup' },
    { value: 'uris', label: 'Redirect URIs' },
    { value: 'credentials', label: credentialsQuery.isError ? 'Credentials' : `Credentials (${credentialsQuery.data?.length ?? '…'})` },
    { value: 'settings', label: 'Settings' },
  ];
  const access = [
    { value: 'resources', label: 'Resource access' },
    { value: 'administrative-access', label: 'Admin API permissions' },
    ...(canExplore ? [{ value: 'explorer', label: 'Inspect access' }, { value: 'effective', label: 'Effective access' }] : []),
  ];
  const sections = [{ group: 'Client setup', items: setup }, { group: 'Access', items: access }];
  const tabs = [...setup, ...access];
  const tab = tabs.find(({ value }) => value === params.get('tab'))?.value ?? 'config';
  const [visited, setVisited] = useState(() => new Set([tab]));
  const changeTab = (next: string | null) => {
    if (next && !visited.has(next)) setVisited(new Set(visited).add(next));
    const updated = new URLSearchParams(params);
    if (next !== 'effective') updated.delete('resource');
    if (next && next !== 'config') updated.set('tab', next);
    else updated.delete('tab');
    setParams(updated, { replace: true, state });
  };
  return (
    <Tabs value={tab} onChange={changeTab} color="blue" keepMounted={false} keepMountedMode="display-none">
      <NativeSelect hiddenFrom="md" label="Application section" mb="md" value={tab}
        data={sections}
        onChange={(event) => changeTab(event.currentTarget.value)} />
      <Tabs.List visibleFrom="md" mb="lg" aria-label="Application sections" style={{ gap: 'var(--mantine-spacing-lg)' }}>
        {sections.map(({ group, items }) => (
          <Box key={group} role="group" aria-label={group}>
            <Text size="sm" fw={600} c="dimmed" px="xs">{group}</Text>
            <Group gap={0}>
              {items.map(({ value, label }) => (
                <Tabs.Tab key={value} value={value} px="xs" mih={44}>{label}</Tabs.Tab>
              ))}
            </Group>
          </Box>
        ))}
      </Tabs.List>

      {['config', 'oauth', 'uris'].map(value => <Tabs.Panel key={value} value={value}>
        {canWrite && <Button mb="md" mih={44} variant="default" leftSection={<Icon name="pencil" size={16} />} onClick={onEditOAuth}>
          Edit OAuth configuration
        </Button>}
        {value === 'config' ? <ApplicationConfiguration app={app} />
          : value === 'oauth' ? <ApplicationOAuthSettings app={app} /> : <ApplicationRedirectUris app={app} />}
      </Tabs.Panel>)}
      <Tabs.Panel value="resources" keepMounted={visited.has('resources')}>
        <Suspense fallback={<RowPlaceholders rows={4} columns={2} height={36} />}>
          <ResourceAccessPanel applicationId={applicationId} clientId={app.clientId} canWrite={canWrite}
            onExplore={canExplore ? resource => setParams({ tab: 'effective', resource }, { state }) : undefined} />
        </Suspense>
      </Tabs.Panel>
      {canExplore && <Tabs.Panel value="effective">
        <Suspense fallback={<RowPlaceholders rows={3} columns={1} />}>
          <EffectiveAccess key={applicationId + params.get('resource')} applicationId={applicationId}
            clientId={app.clientId} initialResource={params.get('resource')} />
        </Suspense>
      </Tabs.Panel>}
      {canExplore && (
        <Tabs.Panel value="explorer">
          <Suspense fallback={<RowPlaceholders rows={4} columns={2} height={36} />}>
            <AccessExplorer key={applicationId} applicationId={applicationId} canWrite={canWrite} onOpenResources={() => changeTab('resources')} />
          </Suspense>
        </Tabs.Panel>
      )}
      <Tabs.Panel value="credentials">
        <ApplicationCredentials
          app={app}
          query={credentialsQuery}
          credentialId={credentialId}
          canManageCredentials={canManageCredentials}
          canManageCertificates={canManageCertificates}
          onRevoke={onRevokeCredential}
          onAddSecret={onAddSecret}
          onAddCertificate={onAddCertificate}
        />
      </Tabs.Panel>
      <Tabs.Panel value="settings" keepMounted>
        <AppSettings app={app} canWrite={canWrite} canDelete={canDelete} onEdited={onEdited} onDelete={onDelete} />
      </Tabs.Panel>
      <Tabs.Panel value="administrative-access" keepMounted={visited.has('administrative-access')}>
        <Suspense fallback={<RowPlaceholders rows={3} columns={2} height={36} />}>
          <AdministrativeAccessPanel applicationId={applicationId} clientId={app.clientId} canWrite={canWrite} canReadCatalog={hasPermission(permissions, rolesRead)} />
        </Suspense>
      </Tabs.Panel>
    </Tabs>
  );
}

function ApplicationConfiguration({ app }: { app: Application }) {
  return <SectionCard title="Application overview">
    <FieldRow label="Client ID" value={app.clientId} mono />
    <FieldRow label="Profile" value={PROFILE_LABELS[app.profile] ?? app.profile} />
    <FieldRow label="Client type" value={app.clientType} />
    <FieldRow label="PKCE" value={app.requirePkce ? 'Required' : 'Not required'} />
    <FieldRow label="Consent" value={app.requireConsent ? 'Required' : 'Not required'} />
    <FieldRow label="Created" value={formatDateTime(app.createdAt)} last />
  </SectionCard>;
}

function ApplicationOAuthSettings({ app }: { app: Application }) {
  return <Stack gap="lg">
    <SectionCard title="Grant types">
      <Group gap="xs">
        {app.allowedGrantTypes.length === 0 ? (
          <Text c="dimmed" size="sm">None configured.</Text>
        ) : (
          app.allowedGrantTypes.map((grant) => (
            <Text key={grant} className="mw-mono" size="sm">{grant}</Text>
          ))
        )}
      </Group>
    </SectionCard>
    <SectionCard title="Allowed scopes">
      <Group gap="xs">
        {app.allowedScopes.length === 0 ? (
          <Text c="dimmed" size="sm">No scopes.</Text>
        ) : (
          app.allowedScopes.map((scope) => (
            <Text key={scope} className="mw-mono" size="sm">{scope}</Text>
          ))
        )}
      </Group>
    </SectionCard>
  </Stack>;
}

function ApplicationRedirectUris({ app }: { app: Application }) {
  return <Stack gap="lg">
    <RedirectUriSection title="Redirect URIs" uris={app.redirectUris} emptyText="None — this client does not redirect a user." />
    <RedirectUriSection title="Post-logout redirect URIs" uris={app.postLogoutRedirectUris} emptyText="None configured." />
  </Stack>;
}

function RedirectUriSection({ title, uris, emptyText }: { title: string; uris: string[]; emptyText: string }) {
  return <SectionCard title={title}>
    {uris.length === 0 ? (
      <Text c="dimmed" size="sm">{emptyText}</Text>
    ) : (
      <Stack gap={0}>
        {uris.map((uri, index) => (
          <FieldRow key={uri} label={`URI ${index + 1}`} value={uri} mono last={index === uris.length - 1} />
        ))}
      </Stack>
    )}
  </SectionCard>;
}

function credentialName(credential: ApplicationCredential) {
  const type = credential.type === 'ClientSecret' ? 'Client secret' : 'Certificate';
  return [type, credential.description].filter(Boolean).join(' · ');
}

function credentialSuffix(credential: ApplicationCredential) {
  return `…${(credential.thumbprint || credential.id).slice(-8)}`;
}

function credentialLabel(credential: ApplicationCredential) {
  return `${credentialName(credential)} · ${credentialSuffix(credential)}`;
}

function ApplicationCredentials({
  app,
  query,
  credentialId,
  canManageCredentials,
  canManageCertificates,
  onRevoke,
  onAddSecret,
  onAddCertificate,
}: {
  app: Application;
  query: UseQueryResult<ApplicationCredential[]>;
  credentialId?: string;
  canManageCredentials: boolean;
  canManageCertificates: boolean;
  onRevoke: (credential: ApplicationCredential) => void;
  onAddSecret: () => void;
  onAddCertificate: () => void;
}) {
  const missing = credentialId && query.isSuccess && !query.isFetching && !query.data.some(item => item.id === credentialId);
  const notice = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (missing) notice.current?.focus();
  }, [missing]);
  const columns: Column<ApplicationCredential>[] = [
    {
      key: 'type',
      header: 'Credential',
      render: (credential) => (
        <Group gap="sm" wrap="nowrap">
          <Icon name="key-round" size={16} color="var(--mw-text-muted)" />
          <Text fw={600} size="sm">
            {credentialName(credential)} · <bdi style={{ whiteSpace: 'nowrap' }}>{credentialSuffix(credential)}</bdi>
            {credential.id === credentialId && <Text component="span" display="block" size="xs" fw={700}>Health alert</Text>}
          </Text>
        </Group>
      ),
    },
    {
      key: 'created',
      header: 'Created',
      render: (credential) => <Text c="dimmed" size="sm">{formatDateTime(credential.createdAt)}</Text>,
    },
    {
      key: 'expires',
      header: 'Expires',
      render: (credential) => (
        <Text c="dimmed" size="sm">
          {credential.expiresAt ? formatDateTime(credential.expiresAt) : 'Never'}
        </Text>
      ),
    },
    {
      key: 'status',
      header: 'Status',
      width: 128,
      render: (credential) => {
        const expired = credential.expiresAt && Date.parse(credential.expiresAt) <= Date.now();
        return <StatusBadge status={credential.revokedAt ? 'Revoked' : expired ? 'Expired' : 'Active'} />;
      },
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 110,
      render: (credential) =>
        canManageCredentials && !credential.revokedAt ? (
          <Button color="red" size="xs" mih={{ base: 44, sm: 30 }} variant="subtle" aria-label={`Revoke ${credentialLabel(credential)}`} onClick={() => onRevoke(credential)}>
            Revoke
          </Button>
        ) : null,
    },
  ];

  return <SectionCard
    title="Credentials"
    right={app.clientType === 'Confidential' && (canManageCredentials || canManageCertificates) ? (
      <Group gap="xs">
        {canManageCredentials && <Button size="xs" mih={{ base: 44, sm: 30 }} leftSection={<Icon name="plus" size={14} />} onClick={onAddSecret}>Add secret</Button>}
        {canManageCertificates && <Button size="xs" mih={{ base: 44, sm: 30 }} variant="default" leftSection={<Icon name="plus" size={14} />} onClick={onAddCertificate}>Add certificate</Button>}
      </Group>
    ) : undefined}
  >
    {missing && <Alert ref={notice} tabIndex={-1} mb="sm" color="orange" title="Credential no longer listed">
      Return to the health report and refresh it before choosing another credential.
    </Alert>}
    {query.isError ? (
      <ErrorState message={getApiErrorMessage(query.error)} onRetry={() => void query.refetch()} />
    ) : app.clientType !== 'Confidential' ? (
      <Text c="dimmed" size="sm">Public clients have no client secret — they authenticate with PKCE.</Text>
    ) : (
      <DataTable
        unframed
        columns={columns}
        rows={query.data ?? []}
        getRowKey={(credential) => credential.id}
        focusRowKey={credentialId}
        isLoading={query.isPending}
        emptyIcon="key-round"
        emptyTitle="No credentials"
        minWidth={560}
      />
    )}
  </SectionCard>;
}

function AppSettings({
  app,
  canWrite,
  canDelete,
  onEdited,
  onDelete,
}: {
  app: Application;
  canWrite: boolean;
  canDelete: boolean;
  onEdited: () => void;
  onDelete: () => void;
}) {
  const queryClient = useQueryClient();
  const toggleStatus = useApplicationStatus();
  const form = useForm({
    initialValues: { displayName: app.displayName, description: app.description ?? '' },
    validate: { displayName: (value) => (value.trim() ? null : 'Required') },
  });

  const conflict = useSyncedForm(form, { displayName: app.displayName, description: app.description ?? '' }, app.id);

  const save = useMutation({
    mutationFn: (values: typeof form.values) =>
      api.applications.updateApplicationMetadata(app.id, {
        displayName: values.displayName,
        description: values.description || null,
      }),
    onSuccess: (_, values) => {
      form.resetDirty(values);
      notifications.show({ message: 'Application updated', color: 'green' });
      onEdited();
      void queryClient.invalidateQueries({ queryKey: ['applications'] });
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  return (
    <Stack gap="lg">
      {canWrite && form.isDirty() && <UnsavedChanges subject="application settings" />}
      <SectionCard title="General">
        <form onSubmit={form.onSubmit((values) => { if (canWrite && !conflict) save.mutate(values); })}>
          <Stack gap="md">
            <FormConflict conflict={conflict} />
            <TextInput label="Display name" readOnly={!canWrite} {...form.getInputProps('displayName')} />
            <Textarea label="Description" autosize minRows={2} readOnly={!canWrite} {...form.getInputProps('description')} />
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

      {canWrite && <SectionCard title="Application status" description={app.status === 'Disabled'
        ? 'Enable this application to allow sign-ins and token requests again.'
        : 'Disabling this application blocks new sign-ins and token requests.'}>
        <Button
          variant={app.status === 'Disabled' ? 'default' : 'outline'}
          color={app.status === 'Disabled' ? undefined : 'red'}
          w="fit-content"
          loading={toggleStatus.isPending}
          leftSection={<Icon name={app.status === 'Disabled' ? 'power' : 'ban'} size={16} />}
          onClick={() => toggleStatus.request(app)}
        >
          {app.status === 'Disabled' ? 'Enable' : 'Disable'}
        </Button>
        <ConfirmModal {...toggleStatus.confirmDisable} />
      </SectionCard>}

      {canDelete && (
        <SectionCard title="Delete application" description="Deleting an application invalidates its credentials and any tokens it has issued." danger>
          <Button color="red" variant="light" leftSection={<Icon name="trash-2" size={16} />} onClick={onDelete}>
            Delete application
          </Button>
        </SectionCard>
      )}
    </Stack>
  );
}

function AddSecretModal({ applicationId, clientId, onClose, setLocked }: {
  applicationId: string; clientId: string; onClose: () => void; setLocked: (locked: boolean) => void;
}) {
  const queryClient = useQueryClient();
  const [secret, setSecret] = useState<string | null>(null);
  const [stored, setStored] = useState(false);
  const notice = useRef<HTMLParagraphElement>(null);
  const form = useForm({ initialValues: { description: '', revokeExisting: false } });
  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard client secret draft?');

  const mutation = useMutation({
    mutationFn: async (values: typeof form.values) => {
      const response = await api.applications.addApplicationSecret(applicationId, {
        description: values.description || null,
        revokeExisting: values.revokeExisting,
      });
      // Only this dialog holds the one-time value. Keep it out of the mutation cache.
      setSecret(response.clientSecret);
    },
    onSuccess: () => void queryClient.invalidateQueries({ queryKey: ['application', applicationId, 'credentials'] }),
    onError: (error) => {
      setLocked(false);
      notifications.show({ message: getApiErrorMessage(error), color: 'red' });
    },
  });

  // The submit button becomes disabled, then disappears when the single-use result arrives.
  useEffect(() => {
    notice.current?.focus();
  }, [mutation.isPending, secret]);

  if (secret) {
    return (
      <Modal opened onClose={onClose} title="Client secret created" centered
        withCloseButton={false} closeOnEscape={stored} closeOnClickOutside={stored}>
        <Stack gap="md">
          <Box>
            <Text ref={notice} tabIndex={-1} size="sm" mb={6} style={{ overflowWrap: 'anywhere' }}>
              Store the secret for <bdi>{clientId}</bdi> securely now. You can’t view it again after closing.
            </Text>
            <Group gap="xs" wrap="nowrap">
              <Code style={{ flex: 1, wordBreak: 'break-all', padding: 8 }}>{secret}</Code>
              <CopyButton value={secret}>
                {({ copied, copy }) => (
                  <Button
                    variant="light"
                    color={copied ? 'green' : 'blue'}
                    leftSection={<Icon name={copied ? 'check' : 'copy'} size={15} />}
                    onClick={copy}
                  >
                    {copied ? 'Copied' : 'Copy'}
                  </Button>
                )}
              </CopyButton>
            </Group>
          </Box>
          <Checkbox checked={stored} onChange={event => setStored(event.currentTarget.checked)}
            label="I’ve stored this secret securely" />
          <Group justify="flex-end">
            <Button disabled={!stored} onClick={onClose}>Done</Button>
          </Group>
        </Stack>
      </Modal>
    );
  }

  return (
    <Modal opened onClose={draft.modal.onClose} title="Add client secret" centered withCloseButton={!mutation.isPending}
      closeOnEscape={!mutation.isPending && draft.modal.closeOnEscape} closeOnClickOutside={!mutation.isPending}>
      <form onSubmit={form.onSubmit((values) => {
        if (mutation.isPending) return;
        setLocked(true);
        mutation.mutate(values);
      })}>
        <Stack gap="md">
          <ApprovalFreshness />
          <TextInput label="Description" placeholder="CI deploy key" disabled={mutation.isPending} {...form.getInputProps('description')} />
          <Checkbox label="Revoke existing secrets" disabled={mutation.isPending}
            description={`All previous secrets for ${clientId} will stop working immediately if selected.`}
            {...form.getInputProps('revokeExisting', { type: 'checkbox' })} />
          {mutation.isPending && <Text ref={notice} tabIndex={-1} role="status" size="sm">Keep this window open until the secret is ready.</Text>}
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose} disabled={mutation.isPending}>
              Cancel
            </Button>
            <Button type="submit" loading={mutation.isPending} styles={{ root: { height: 'auto', minHeight: 36 }, label: { whiteSpace: 'normal' } }}>
              {form.values.revokeExisting ? 'Generate and revoke existing secrets' : 'Generate secret'}
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}

function AddCertificateModal({ applicationId, onClose }: { applicationId: string; onClose: () => void }) {
  const queryClient = useQueryClient();
  const form = useForm<AddApplicationCertificateRequest>({
    initialValues: { thumbprint: '', subject: '', description: '', expiresAt: '' },
    validate: { thumbprint: (value) => (value.trim() ? null : 'Required') },
  });

  const mutation = useMutation({
    mutationFn: (values: AddApplicationCertificateRequest) =>
      api.applications.addApplicationCertificate(applicationId, {
        thumbprint: values.thumbprint.trim(),
        subject: values.subject?.trim() || null,
        description: values.description?.trim() || null,
        expiresAt: values.expiresAt?.trim() || null,
      }),
    onSuccess: () => {
      notifications.show({ message: 'Certificate registered', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['application', applicationId, 'credentials'] });
      onClose();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const draft = useDraftDismissal(form.isDirty(), onClose, 'Discard certificate draft?');
  return (
    <Modal opened onClose={draft.modal.onClose} title="Add certificate" centered withCloseButton={!mutation.isPending}
      closeOnEscape={!mutation.isPending && draft.modal.closeOnEscape} closeOnClickOutside={!mutation.isPending}>
      <form onSubmit={form.onSubmit((values) => mutation.mutate(values))}>
        <Stack gap="md">
          <ApprovalFreshness />
          <TextInput
            label="Thumbprint"
            description="SHA-1 or SHA-256 hex thumbprint of the certificate."
            placeholder="a1b2c3d4…"
            styles={{ input: { fontFamily: 'var(--mw-mono)' } }}
            required
            {...form.getInputProps('thumbprint')}
          />
          <TextInput label="Subject" placeholder="CN=my-service" {...form.getInputProps('subject')} />
          <TextInput label="Description" placeholder="Production signing cert" {...form.getInputProps('description')} />
          <TextInput label="Expires at" type="date" {...form.getInputProps('expiresAt')} />
          <Group justify="flex-end" gap="sm" mt="xs">
            <Button variant="default" onClick={draft.modal.onClose} disabled={mutation.isPending}>
              Cancel
            </Button>
            <Button type="submit" loading={mutation.isPending}>
              Register certificate
            </Button>
          </Group>
        </Stack>
      </form>
      {draft.confirmation}
    </Modal>
  );
}
