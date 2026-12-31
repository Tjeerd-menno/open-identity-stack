import { Box, Button, Group, Text, ThemeIcon } from '@mantine/core';
import { useDisclosure } from '@mantine/hooks';
import { notifications } from '@mantine/notifications';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useDirectory } from '@/lib/useDirectory';
import type {
  ApplicationListItem,
  ApplicationProfile,
  ApplicationStatus,
} from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { RowMenu } from '@/components/RowMenu';
import { ConfirmModal } from '@/components/ConfirmModal';
import { PageHeader, StatusBadge } from '@/components/primitives';
import { CreateApplicationModal } from './CreateApplicationModal';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { getOidcAuthority } from '@/lib/runtime-config';
import { applicationsDelete, applicationsWrite } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatRelativeTime } from '@/lib/format';
import { PROFILE_LABELS } from './profile-labels';
import { useApplicationStatus } from './use-application-status';

const PROFILE_COLORS: Record<string, string> = {
  Web: 'blue',
  SinglePage: 'teal',
  Native: 'cyan',
  MachineToMachine: 'orange',
  Device: 'grape',
  Custom: 'gray',
};

export function ApplicationsPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canWrite = hasPermission(auth.permissions, applicationsWrite);
  // Deletion is authorized with applications:delete, independent of applications:write.
  const canDelete = hasPermission(auth.permissions, applicationsDelete);
  const { search, setSearch, status, setStatus, profile, setProfile, page, setPage, pageSize,
    changePageSize, focusRowKey, rowLink } = useDirectory();
  const [pendingDelete, setPendingDelete] = useState<ApplicationListItem | null>(null);
  const [createOpened, createControls] = useDisclosure(false);

  const query = useQuery({
    queryKey: ['applications', { page, pageSize, search, profile, status }],
    queryFn: () =>
      api.applications.getApplications({
        page,
        pageSize,
        search: search || undefined,
        profile: profile === 'All' ? undefined : (profile as ApplicationProfile),
        status: status === 'All' ? undefined : (status as ApplicationStatus),
      }),
    placeholderData: keepPreviousData,
  });

  const toggle = useApplicationStatus();

  const remove = useMutation({
    mutationFn: (app: ApplicationListItem) => api.applications.deleteApplication(app.id),
    onSuccess: () => {
      notifications.show({ message: 'Application deleted', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['applications'] });
      setPendingDelete(null);
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const resetPage = () => setPage(1);

  const columns: Column<ApplicationListItem>[] = [
    {
      key: 'app',
      header: 'Application',
      placeholder: <IdentityPlaceholder size={36} />,
      render: (app) => (
        <Group gap="sm" wrap="nowrap">
          <ThemeIcon color={PROFILE_COLORS[app.profile] ?? 'blue'} radius="md" size={36} variant="light">
            <Icon name={app.allowedGrantTypes.includes('client_credentials') ? 'server' : 'app-window'} size={18} />
          </ThemeIcon>
          <Box style={{ minWidth: 0 }}>
            <Text fw={600} size="sm">
              {app.displayName}
            </Text>
            <Text c="dimmed" className="mw-mono" size="xs">
              {app.clientId}
            </Text>
          </Box>
        </Group>
      ),
    },
    {
      key: 'profile',
      header: 'Profile',
      render: (app) => (
        <Text size="sm">{PROFILE_LABELS[app.profile] ?? app.profile}</Text>
      ),
    },
    { key: 'type', header: 'Client type', render: (app) => <Text c="dimmed" size="sm">{app.clientType}</Text> },
    { key: 'status', header: 'Status', render: (app) => <StatusBadge status={app.status} /> },
    {
      key: 'created',
      header: 'Created',
      render: (app) => <Text c="dimmed" size="sm">{formatRelativeTime(app.createdAt)}</Text>,
    },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (app) => (
        <RowMenu
          label={`Row actions for ${app.clientId}`}
          subject={app.clientId}
          items={[
            {
              label: app.status === 'Disabled' ? 'Enable' : 'Disable',
              icon: 'ban',
              disabled: !canWrite || toggle.isPending,
              onClick: () => toggle.request(app),
            },
            { separator: 'delete' },
            { label: 'Delete application', icon: 'trash-2', danger: true, disabled: !canDelete, onClick: () => setPendingDelete(app) },
          ]}
        />
      ),
    },
  ];

  return (
    <div>
      <PageHeader title="Applications" />

      <FilterToolbar
        noun="applications"
        search={search}
        onSearch={(value) => { setSearch(value); resetPage(); }}
        filters={[
          {
            key: 'profile',
            label: 'Profile',
            value: profile,
            options: ['All', ...Object.keys(PROFILE_LABELS)],
            labels: PROFILE_LABELS,
            onChange: (value) => { setProfile(value); resetPage(); },
          },
          {
            key: 'status',
            label: 'Status',
            value: status,
            options: ['All', 'Active', 'Disabled'],
            onChange: (value) => { setStatus(value); resetPage(); },
          },
        ]}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />
      <Group gap="xs" mb="md">
        {canWrite && <Button leftSection={<Icon name="plus" size={16} />} onClick={createControls.open}>
          Create application
        </Button>}
        <Button component="a" variant="default" href={`${getOidcAuthority().replace(/\/$/, '')}/playground`}
          target="_blank" rel="noopener noreferrer">OIDC Playground</Button>
      </Group>

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        columns={columns}
        rowLabel={(app) => `Open ${app.displayName}`}
        focusRowKey={focusRowKey}
        rowLink={rowLink}
        emptyIcon="app-window"
        emptyTitle="No applications"
      />

      {createOpened && <CreateApplicationModal onClose={createControls.close} />}
      {canWrite && <ConfirmModal {...toggle.confirmDisable} />}
      <ConfirmModal
        opened={pendingDelete !== null}
        title="Delete application"
        message={`Permanently delete ${pendingDelete?.displayName ?? 'this application'}? Tokens issued to it will stop working.`}
        confirmLabel="Delete application"
        loading={remove.isPending}
        onConfirm={() => pendingDelete && remove.mutate(pendingDelete)}
        onClose={() => setPendingDelete(null)}
      />
    </div>
  );
}
