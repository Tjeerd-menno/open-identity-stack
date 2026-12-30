import { Box, Group, Text } from '@mantine/core';
import { copyIdentifier } from '@/lib/copy-identifier';
import { notifications } from '@mantine/notifications';
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useDirectory } from '@/lib/useDirectory';
import type { Session, SessionStatus } from '@openidentitystack/admin-api-client';
import { Icon } from '@/components/Icon';
import { deriveDevice, revokeMessage, useSessionOwner } from './session-device';
import { IdentityPlaceholder, type Column } from '@/components/DataTable';
import { FilterToolbar } from '@/components/FilterToolbar';
import { PagedTable } from '@/components/ListControls';
import { RowMenu } from '@/components/RowMenu';
import { ConfirmModal } from '@/components/ConfirmModal';
import { PageHeader, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { sessionsRevoke, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatRelativeTime } from '@/lib/format';

export function SessionsPage() {
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canRevoke = hasPermission(auth.permissions, sessionsRevoke);
  const canReadUsers = hasPermission(auth.permissions, usersRead);
  const { search, setSearch, status, setStatus, page, setPage, pageSize,
    changePageSize, focusRowKey, rowLink } = useDirectory();
  const [pendingRevoke, setPendingRevoke] = useState<Session | null>(null);
  const identity = (session: Session) => canReadUsers ? [session.userDisplayName, session.userEmail].filter(Boolean).join(' · ') : '';
  const ownerLabel = pendingRevoke && identity(pendingRevoke);
  const fallbackOwner = useSessionOwner(ownerLabel ? undefined : pendingRevoke?.userId);
  const owner = ownerLabel ? `${ownerLabel} · ${pendingRevoke?.userId}` : fallbackOwner;
  const sessionLabel = (session: Session) =>
    `${identity(session) || `user ${session.userId}`} · ${deriveDevice(session.userAgent).label} at ${session.ipAddress} · session ${session.id.slice(-8)}`;

  const query = useQuery({
    queryKey: ['sessions', { page, pageSize, search, status }],
    queryFn: () =>
      api.sessions.getSessions({
        page,
        pageSize,
        search: search || undefined,
        status: status === 'All' ? undefined : (status as SessionStatus),
      }),
    placeholderData: keepPreviousData,
  });

  const revoke = useMutation({
    mutationFn: (sessionId: string) => api.sessions.revokeSession(sessionId),
    onSuccess: () => {
      notifications.show({ message: 'Session revoked', color: 'green' });
      void queryClient.invalidateQueries({ queryKey: ['sessions'] });
      setPendingRevoke(null);
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const columns: Column<Session>[] = [
    { key: 'user', header: 'User', render: (session) =>
      <Box style={{ overflowWrap: 'anywhere' }}>
        {identity(session) ? <>
          <Text size="sm" fw={600}>{session.userDisplayName || session.userEmail}</Text>
          {session.userDisplayName && <Text size="xs" c="dimmed">{session.userEmail || session.userId}</Text>}
        </> : <Text className="mw-mono" size="sm">{session.userId}</Text>}
      </Box> },
    {
      key: 'device',
      header: 'Device',
      placeholder: <IdentityPlaceholder size={18} />,
      render: (session) => {
        const device = deriveDevice(session.userAgent);
        return (
          <Group gap="sm" wrap="nowrap">
            <Icon name={device.icon} size={18} color="var(--mw-text-muted)" />
            <Box style={{ minWidth: 0 }}>
              <Text fw={600} size="sm">{device.label}</Text>
              <Text c="dimmed" className="mw-mono" size="xs" style={{ overflowWrap: 'anywhere' }}>{session.ipAddress}</Text>
            </Box>
          </Group>
        );
      },
    },
    { key: 'status', header: 'Status', render: (session) => <StatusBadge status={session.status} /> },
    { key: 'last', header: 'Last active', render: (session) => <Text c="dimmed" size="sm">{formatRelativeTime(session.lastActivityAt)}</Text> },
    { key: 'expires', header: 'Expires', render: (session) => <Text c="dimmed" size="sm">{formatRelativeTime(session.expiresAt)}</Text> },
    {
      key: 'actions',
      header: '',
      align: 'right',
      width: 48,
      render: (session) => (
        <RowMenu
          label={`Row actions for ${sessionLabel(session)}`}
          items={[
            { label: 'Copy session ID', icon: 'copy', onClick: () => void copyIdentifier('Session ID', session.id) },
            { separator: 'revoke' },
            {
              label: 'Revoke session',
              icon: 'ban',
              danger: true,
              disabled: !canRevoke || session.status !== 'Active',
              onClick: () => setPendingRevoke(session),
            },
          ]}
        />
      ),
    },
  ];

  return (
    <div>
      <PageHeader
        title="Sessions"
      />

      <FilterToolbar
        noun="sessions"
        search={search}
        onSearch={(value) => { setSearch(value); setPage(1); }}
        filters={[
          {
            key: 'status',
            label: 'Status',
            value: status,
            options: ['All', 'Active', 'LoggedOut', 'Expired', 'Revoked'],
            labels: { LoggedOut: 'Logged out' },
            onChange: (value) => { setStatus(value); setPage(1); },
          },
        ]}
        rows={pageSize}
        onRows={changePageSize}
        count={query.data?.totalCount}
      />

      <PagedTable
        query={query}
        page={page}
        pageSize={pageSize}
        onPageChange={setPage}
        columns={columns}
        rowLabel={(session) => `Open ${sessionLabel(session)}`}
        focusRowKey={focusRowKey}
        rowLink={rowLink}
        emptyIcon="activity"
        emptyTitle="No sessions"
      />

      <ConfirmModal
        opened={pendingRevoke !== null}
        title="Revoke session"
        message={pendingRevoke ? revokeMessage(pendingRevoke, owner) : ''}
        confirmLabel="Revoke"
        loading={revoke.isPending}
        onConfirm={() => pendingRevoke && revoke.mutate(pendingRevoke.id)}
        onClose={() => setPendingRevoke(null)}
      />
    </div>
  );
}
