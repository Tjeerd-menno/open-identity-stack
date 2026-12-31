import { RowPlaceholders } from '@/components/Loading';
import { Modal } from '@/components/Modal';
import { ActionRow } from '@/components/DataTable';
import { Alert, Button, Group, Select, Stack, Table, Text, TextInput } from '@mantine/core';
import { useAccessPicker } from './use-access-picker';
import { useQuery } from '@tanstack/react-query';
import { useMemo, useState } from 'react';
import type { AccessExplanation } from '@openidentitystack/admin-api-client';
import { SectionCard } from '@/components/primitives';
import { api, getApiErrorMessage } from '@/lib/api';
import styles from './AccessExplorer.module.css';
import { WhatIfPanel } from './WhatIfPanel';

function useExplorerUsers(enabled: boolean) {
  const { term, searching, id, input } = useAccessPicker();
  const users = useQuery({
    queryKey: ['explorer-users', term],
    queryFn: () => api.users.getUsers({ page: 1, pageSize: 25, search: term || undefined }),
    enabled,
  });
  return {
    selectedUser: users.data?.items.find(user => user.id === id),
    error: users.error,
    input: {
      ...input,
      nothingFoundMessage: users.isPending || searching ? 'Searching…' : 'No users found',
      data: searching ? [] : (users.data?.items ?? []).map(user => ({ value: user.id, label: `${user.displayName} — ${user.email}` })),
      description: (users.data?.totalCount ?? 0) > 25 ? 'Showing 25 results. Narrow your search to see others.' : undefined,
    },
  };
}

export function AccessExplorer({ applicationId, canWrite, onOpenResources }: {
  applicationId: string;
  canWrite: boolean;
  onOpenResources: () => void;
}) {
  const [resourceId, setResourceId] = useState<string | null>(null);
  const resources = useQuery({
    queryKey: ['protected-resources'],
    queryFn: () => api.applications.listProtectedResources(),
  });
  const { selectedUser, error, input } = useExplorerUsers(!!resources.data?.length);
  if (resources.isPending) return <RowPlaceholders rows={2} columns={1} />;
  if (resources.isError) return <Alert color="red">{getApiErrorMessage(resources.error)}</Alert>;
  if (!resources.data.length) return <SectionCard title="No protected resources yet">
    <Text size="sm" mb="md">Inspecting access requires a protected resource. {canWrite
      ? 'Add one in Resource access to check a user’s permissions.'
      : 'Ask an application administrator to add one in Resource access.'}</Text>
    <Button variant="light" onClick={onOpenResources}>Open Resource access</Button>
  </SectionCard>;
  return <SectionCard title="Access Explorer">
    <Stack>
      <Text size="sm">Check permissions for a new delegated token requesting only the selected resource. This does not issue a token or check an existing session.</Text>
      <Select label="User" placeholder="Search by name or email" {...input} />
      <Select label="Protected resource" searchable placeholder="Choose a resource" value={resourceId} onChange={setResourceId}
        nothingFoundMessage="No resources found"
        data={resources.data.map((resource) => ({ value: resource.id, label: `${resource.displayName} — ${resource.scope} — ${resource.audience}` }))} />
      {error && <Alert color="red">{getApiErrorMessage(error)}</Alert>}
      {!error && selectedUser && resourceId && <Explanation key={`${selectedUser.id}/${resourceId}`} applicationId={applicationId}
        userId={selectedUser.id} userName={selectedUser.displayName || selectedUser.email} resourceId={resourceId} />}
    </Stack>
  </SectionCard>;
}

function Explanation({ applicationId, resourceId, userId, userName }: { applicationId: string; resourceId: string; userId: string; userName: string }) {
  const result = useQuery({
    queryKey: ['application', applicationId, 'access-explanation', resourceId, userId],
    queryFn: () => api.applications.explainDelegatedAccess(applicationId, resourceId, userId),
    gcTime: 0,
    retry: false,
  });
  return <Stack aria-live="polite">
    <Group justify="space-between">
      <Text fw={600}>Delegated permissions</Text>
      <Button variant="light" loading={result.isFetching} onClick={() => void result.refetch()}>Check again</Button>
    </Group>
    {result.error ? <Alert color="red">{getApiErrorMessage(result.error)}</Alert>
      : result.data ? <>
        {result.data.permissions.length > 0 && <WhatIfPanel key={result.dataUpdatedAt} applicationId={applicationId} resourceId={resourceId} userId={userId} />}
        <Decisions explanation={result.data} userName={userName} />
      </> : <RowPlaceholders rows={4} columns={4} height={36} />}
  </Stack>;
}

function Decisions({ explanation: { blocker, permissions, roleSources }, userName }: { explanation: AccessExplanation; userName: string }) {
  const [filter, setFilter] = useState('');
  const [selected, setSelected] = useState<string | null>(null);
  const decision = useMemo(
    () => (selected ? permissions.find((item) => item.permission === selected) : undefined),
    [permissions, selected]
  );
  const includedCount = useMemo(() => {
    let count = 0;
    for (let i = 0; i < permissions.length; i++) {
      if (permissions[i].included) count++;
    }
    return count;
  }, [permissions]);
  const rows = useMemo(() => {
    const needle = filter.trim().toLowerCase();
    if (!needle) return permissions;
    return permissions.filter((item) => item.permission.toLowerCase().includes(needle));
  }, [permissions, filter]);
  return <>
    {blocker ? <Alert color="orange" title="Request blocked">{blocker}</Alert>
      : <Text>{includedCount} of {permissions.length} permissions included</Text>}
    {!blocker && !permissions.length && <Text>No active permissions are registered for this resource.</Text>}
    {permissions.length > 0 && <>
      <TextInput label="Filter permissions" value={filter} onChange={(event) => setFilter(event.currentTarget.value)} />
      {rows.length === 0 ? <Text>No matching registered permission for this resource.</Text> :
        <Table.ScrollContainer minWidth={620}>
          <Table>
            <Table.Thead><Table.Tr><Table.Th>Permission</Table.Th><Table.Th>Matching active roles</Table.Th><Table.Th>Application ceiling</Table.Th><Table.Th>Result</Table.Th><Table.Th /></Table.Tr></Table.Thead>
            <Table.Tbody>{rows.map((row) => <ActionRow key={row.permission} label={`View paths for ${row.permission}`}
              onOpen={row.matchingRoles.length ? () => setSelected(row.permission) : undefined}>
              <Table.Td><Text ff="monospace" size="sm">{row.permission}</Text></Table.Td>
              <Table.Td>
                <Text size="sm">{row.matchingRoles.join(', ') || 'None'}</Text>
              </Table.Td>
              <Table.Td>{row.allowedByClient ? 'Allowed' : 'Blocked'}</Table.Td>
              <Table.Td>{row.included ? 'Included' : 'Excluded'}</Table.Td>
              {!row.matchingRoles.length && <Table.Td />}
            </ActionRow>)}</Table.Tbody>
          </Table>
        </Table.ScrollContainer>}
      <Modal opened={!!decision} onClose={() => setSelected(null)} title="Permission inheritance" size="xl">
        {decision && <Stack>
          <Text size="sm">{decision.included
            ? 'The application allows this permission in the delegated token.'
            : 'The user has this permission, but the application ceiling excludes it from the delegated token.'}</Text>
          <InheritancePaths userName={userName} decision={decision} sources={roleSources} />
        </Stack>}
      </Modal>
    </>}
  </>;
}

function InheritancePaths({ userName, decision, sources }: {
  userName: string;
  decision: AccessExplanation['permissions'][number];
  sources: AccessExplanation['roleSources'];
}) {
  const paths = useMemo(() => {
    const matchingRoles = new Set(decision.matchingRoles);
    return sources
      .filter(({ role }) => matchingRoles.has(role))
      .flatMap(({ role, direct, groups }) => [
        ...(direct ? [{ role, group: null }] : []),
        ...groups.map((group) => ({ role, group })),
      ]);
  }, [decision.matchingRoles, sources]);
  if (!paths.length) return <Text>Assignment details are unavailable.</Text>;
  return <Stack gap="sm">
    {paths.map(({ role, group }) => <ol className={styles.path} key={`${role}\0${group ?? ''}`}
      aria-label={group ? `Via ${group} and ${role}` : `Direct role ${role}`}>
      <li><Text size="xs" c="dimmed">User</Text>{userName}</li>
      {group && <li><Text size="xs" c="dimmed">Group</Text>{group}</li>}
      <li><Text size="xs" c="dimmed">{group ? 'Role' : 'Direct role'}</Text>{role}</li>
      <li><Text size="xs" c="dimmed">Permission</Text>{decision.permission}</li>
    </ol>)}
  </Stack>;
}
