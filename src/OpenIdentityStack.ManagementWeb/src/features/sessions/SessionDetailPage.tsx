import { DetailPlaceholder } from '@/components/Loading';
import { Button, Group, Stack } from '@mantine/core';
import { notifications } from '@mantine/notifications';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useParams } from 'react-router';
import { Icon } from '@/components/Icon';
import { ConfirmModal } from '@/components/ConfirmModal';
import { BackLink, DetailError, DetailHeader, FieldRow, MetaStrip, SectionCard, StatusBadge } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { applicationsRead, sessionsRevoke } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';
import { formatDateTime, formatRelativeTime } from '@/lib/format';
import { deriveDevice, revokeMessage, useSessionOwner } from './session-device';

/**
 * Detail view for a single session. Beyond inspecting metadata, it exposes both per-session
 * revocation and revoke-all-for-this-user from the supported Management Web workflow.
 */
export function SessionDetailPage() {
  const { sessionId = '' } = useParams();
  const auth = useAuth();
  const queryClient = useQueryClient();
  const canRevoke = hasPermission(auth.permissions, sessionsRevoke);
  const [pendingRevoke, setPendingRevoke] = useState(false);
  const [pendingRevokeAll, setPendingRevokeAll] = useState(false);

  const sessionQuery = useQuery({ queryKey: ['session', sessionId], queryFn: () => api.sessions.getSession(sessionId) });
  const owner = useSessionOwner(sessionQuery.data?.userId);

  const invalidate = () => {
    void queryClient.invalidateQueries({ queryKey: ['session', sessionId] });
    void queryClient.invalidateQueries({ queryKey: ['sessions'] });
  };

  const revoke = useMutation({
    mutationFn: () => api.sessions.revokeSession(sessionId),
    onSuccess: () => {
      notifications.show({ message: 'Session revoked', color: 'green' });
      setPendingRevoke(false);
      invalidate();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  const revokeAll = useMutation({
    mutationFn: (userId: string) => api.sessions.revokeAllUserSessions(userId),
    onSuccess: (result) => {
      notifications.show({ message: `Revoked ${result.revokedCount} session(s) for this user`, color: 'green' });
      setPendingRevokeAll(false);
      invalidate();
    },
    onError: (error) => notifications.show({ message: getApiErrorMessage(error), color: 'red' }),
  });

  if (sessionQuery.isLoading) {
    return <DetailPlaceholder title="Session" meta={4} tabs={0} rows={6} />;
  }
  if (sessionQuery.isError || !sessionQuery.data) {
    return <DetailError title="Session details" back="Back to sessions" to="/sessions"
      message={getApiErrorMessage(sessionQuery.error)} onRetry={() => void sessionQuery.refetch()} />;
  }

  const session = sessionQuery.data;
  const applications = hasPermission(auth.permissions, applicationsRead)
    ? Object.entries(session.applications ?? {}).map(([id, name]) => name && name !== id ? `${name} (${id})` : id).join(', ')
    : '';

  return (
    <div>
      <BackLink label="Back to sessions" to="/sessions" />
      <DetailHeader
        icon="activity"
        title={`${deriveDevice(session.userAgent).label} session`}
        description={owner}
        badge={<StatusBadge status={session.status} />}
        actions={
          canRevoke ? (
            <>
              <Button
                variant="default"
                mih={44}
                leftSection={<Icon name="ban" size={16} />}
                disabled={session.status !== 'Active'}
                onClick={() => setPendingRevoke(true)}
              >
                Revoke session
              </Button>
              <Button
                variant="outline"
                color="red"
                ml={{ base: 0, sm: 'sm' }}
                mih={44}
                leftSection={<Icon name="users-round" size={16} />}
                onClick={() => setPendingRevokeAll(true)}
              >
                Revoke all user sessions
              </Button>
            </>
          ) : undefined
        }
      />

      <MetaStrip
        items={[
          { label: 'Applications', value: session.clientCount },
          { label: 'Last active', value: formatRelativeTime(session.lastActivityAt) },
          { label: 'Expires', value: formatRelativeTime(session.expiresAt) },
        ]}
      />

      <Stack gap="lg">
        <SectionCard title="Session">
          <FieldRow label="Applications used in this session" value={applications || (session.clientCount ? 'Names unavailable' : 'None')} />
          <FieldRow label="Session ID" value={session.id} mono />
          <FieldRow label="User ID" value={session.userId} mono />
          <FieldRow label="IP address" value={session.ipAddress} mono />
          <FieldRow label="User agent" value={session.userAgent} />
          <FieldRow label="Created" value={formatDateTime(session.createdAt)} />
          <FieldRow label="Expires" value={formatDateTime(session.expiresAt)} last />
        </SectionCard>
      </Stack>

      <Group mt="lg" />

      <ConfirmModal
        opened={pendingRevoke}
        title="Revoke session"
        message={revokeMessage(session, owner) + (applications ? ` Applications used in this session include ${applications}.` : '')}
        confirmLabel="Revoke"
        loading={revoke.isPending}
        onConfirm={() => revoke.mutate()}
        onClose={() => setPendingRevoke(false)}
      />
      <ConfirmModal
        opened={pendingRevokeAll}
        title="Revoke all sessions for this user"
        message={`Sign out ${owner} from every active session on all devices? They must sign in again on each device.`}
        confirmLabel="Revoke all"
        loading={revokeAll.isPending}
        onConfirm={() => revokeAll.mutate(session.userId)}
        onClose={() => setPendingRevokeAll(false)}
      />
    </div>
  );
}


