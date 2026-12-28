import { RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { Alert, Button, Group, Pagination, Stack, Table, Text } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { useState } from 'react';
import type { ImpactChange } from '@openidentitystack/admin-api-client';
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

export function ChangeImpactButton(props: Props) {
  const { permissions } = useAuth();
  const [opened, setOpened] = useState(false);
  if (![usersRead, groupsRead, rolesRead, applicationPermissionsRead].every((key) => hasPermission(permissions, key))) return null;
  return <>
    <Button size="compact-xs" variant="light" type="button" disabled={!props.target}
      aria-label={`${props.inline && opened ? 'Hide impact' : 'Preview impact'} · ${actions[props.change]} ${props.label}`} aria-expanded={props.inline ? opened : undefined} onClick={() => setOpened(!opened)}>
      {props.inline && opened ? 'Hide impact' : 'Preview impact'}
    </Button>
    {opened && (props.inline ? <ImpactResults {...props} /> : <Modal opened title="Change impact" size="xl" onClose={() => setOpened(false)}>
      <ImpactResults {...props} />
    </Modal>)}
  </>;
}

function ImpactResults({ subjectId, change, target, label }: Props) {
  const [page, setPage] = useState(1);
  const { data, error, isFetching, refetch } = useQuery({
    queryKey: ['change-impact', subjectId, change, target, page],
    queryFn: () => api.roles.previewImpact(subjectId, change, target, page),
    gcTime: 0,
    retry: false,
  });
  return <Stack>
    <Group justify="space-between">
      <Text fw={600}>{actions[change]} · {label}</Text>
      <Button type="button" variant="default" size="xs" loading={isFetching} onClick={() => void refetch()}>Refresh</Button>
    </Group>
    <Text size="sm">Only active users are included. Changing a role or mapping can suspend directory access until the mapping is approved again. Application token limits are evaluated separately.</Text>
    {error ? <Alert color="red">{getApiErrorMessage(error)}</Alert> : !data ? <RowPlaceholders rows={4} columns={2} height={36} />
      : data.notice ? <Alert>{data.notice}</Alert> : !data.totalCount ? <Alert>No active users would gain or lose permissions.</Alert> : <>
        <Text fw={600} size="sm">{data.totalCount} {data.totalCount === 1 ? 'user' : 'users'} would have different access</Text>
        <Table.ScrollContainer minWidth={440}>
          <Table>
            <Table.Thead><Table.Tr><Table.Th>User</Table.Th><Table.Th>Affected permissions</Table.Th></Table.Tr></Table.Thead>
            <Table.Tbody>{data.users.map((user) => <Table.Tr key={user.id}>
              <Table.Td><Text size="sm" fw={600}>{user.displayName}</Text><Text size="xs" c="dimmed">{user.email || user.id}</Text></Table.Td>
              <Table.Td><Text size="sm" ff="monospace" style={{ overflowWrap: 'anywhere' }}>{user.permissions.join(', ')}</Text></Table.Td>
            </Table.Tr>)}</Table.Tbody>
          </Table>
        </Table.ScrollContainer>
        {data.totalCount > 50 && <Pagination total={Math.ceil(data.totalCount / 50)} value={page} onChange={setPage} />}
      </>}
  </Stack>;
}
