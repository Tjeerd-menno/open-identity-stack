import { RowPlaceholders } from '@/components/Loading';
import { DataTable } from '@/components/DataTable';
import { Modal } from '@/components/Modal';
import { Alert, Button, Group, Pagination, Stack, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useState, type ReactNode } from 'react';
import type { ChangeImpact, ImpactChange } from '@openidentitystack/admin-api-client';
import { api, getApiErrorMessage } from '@/lib/api';
import { useAuth } from '@/lib/auth-context';
import { applicationPermissionsRead, groupsRead, rolesRead, usersRead } from '@/lib/generated-permissions';
import { hasPermission } from '@/lib/permissions';

type Props = { inline?: boolean; subjectId: string; change: ImpactChange; target: string; label: string };
const actions: Record<ImpactChange, string> = {
  'add-permission': 'Add permission',
  'remove-permission': 'Remove permission',
  'add-mapping': 'Map group to role',
  'remove-mapping': 'Remove role mapping',
};

function useCanPreview() {
  const { permissions } = useAuth();
  return [usersRead, groupsRead, rolesRead, applicationPermissionsRead].every((key) => hasPermission(permissions, key));
}

export function ChangeImpactButton(props: Props) {
  const [opened, setOpened] = useState(false);
  if (!useCanPreview()) return null;
  return <>
    <Button size="xs" mih={44} variant="light" type="button" disabled={!props.target}
      aria-label={`${props.inline && opened ? 'Hide impact' : 'Preview impact'} · ${actions[props.change]} ${props.label}`} aria-expanded={props.inline ? opened : undefined} onClick={() => setOpened(!opened)}>
      {props.inline && opened ? 'Hide impact' : 'Preview impact'}
    </Button>
    {opened && (props.inline ? <ImpactResults {...props} /> : <Modal opened title="Change impact" size="xl" onClose={() => setOpened(false)}>
      <ImpactResults {...props} />
    </Modal>)}
  </>;
}

export function RemovalReview({ message, loading, onConfirm, onClose, impact }: {
  message: string;
  loading: boolean;
  onConfirm: () => void;
  onClose: () => void;
  impact?: Props & { change: 'remove-permission' | 'remove-mapping' };
}) {
  const canPreview = useCanPreview();
  const title = impact?.change === 'remove-permission' ? 'Remove permission' : 'Remove mapping';
  const controls = (disabled: boolean) => (
    <Group justify="flex-end" gap="sm">
      <Button mih={44} variant="default" disabled={loading} onClick={onClose}>Cancel</Button>
      <Button mih={44} color="red" loading={loading} disabled={disabled} onClick={onConfirm}>{title}</Button>
    </Group>
  );
  return (
    <Modal opened title={title} size={impact && canPreview ? 'lg' : 'md'} onClose={() => !loading && onClose()}>
      <Stack style={{ overflowWrap: 'anywhere' }}>
        <Text size="sm">{message}</Text>
        {impact && canPreview ? <ImpactResults {...impact} controls={controls} /> : <>
          {impact && <Text size="sm">You don’t have permission to preview affected users.</Text>}
          {controls(false)}
        </>}
      </Stack>
    </Modal>
  );
}

function ImpactResults({ subjectId, change, target, label, controls }: Props & { controls?: (disabled: boolean) => ReactNode }) {
  const [page, setPage] = useState(1);
  const { data, error, isFetching, refetch } = useQuery({
    queryKey: ['change-impact', subjectId, change, target, page],
    queryFn: () => api.roles.previewImpact(subjectId, change, target, page),
    gcTime: 0,
    retry: false,
  });
  return <Stack style={{ overflowWrap: 'anywhere' }}>
    <Group justify="space-between">
      <Text fw={600}>{controls ? 'Access impact' : `${actions[change]} · ${label}`}</Text>
      <Button type="button" variant="default" size="xs" mih={44} loading={isFetching} onClick={() => void refetch()}>Refresh</Button>
    </Group>
    <Text size="sm">Only active users are included. Changing a role or mapping can suspend directory access until the mapping is approved again. Application token limits are evaluated separately.</Text>
    {error ? <Alert color="red">{getApiErrorMessage(error)}</Alert> : !data ? <RowPlaceholders rows={4} columns={2} height={36} />
      : <ImpactUsers data={data} page={page} setPage={setPage} />}
    {controls?.(isFetching || !!error || !data)}
  </Stack>;
}

function ImpactUsers({ data, page, setPage }: { data: ChangeImpact; page: number; setPage: (page: number) => void }) {
  if (data.notice) return <Alert>{data.notice}</Alert>;
  if (!data.totalCount) return <Alert>No active users would gain or lose permissions.</Alert>;
  return <>
    <Text fw={600} size="sm">{data.totalCount} {data.totalCount === 1 ? 'user' : 'users'} would have different access</Text>
    <DataTable rows={data.users} getRowKey={user => user.id} unframed minWidth={440}
      columns={[
        { key: 'user', header: 'User', render: user => <div>
          <Text size="sm" fw={600}>{user.displayName}</Text>
          <Text size="xs" c="dimmed">{user.email || user.id}</Text>
        </div> },
        { key: 'permissions', header: 'Affected permissions', render: user =>
          <Text size="sm" ff="monospace">{user.permissions.join(', ')}</Text> },
      ]} />
    {data.totalCount > 50 && <Pagination total={Math.ceil(data.totalCount / 50)} value={page} onChange={setPage} />}
  </>;
}
